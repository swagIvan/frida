using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace FridayAssistant;

internal sealed class OnDemandRecognition : IDisposable
{
    internal sealed record Request(string WakeWord, byte[] Audio, bool Dictation, bool UseAi,
        string[] Corrections, string[] Commands, string[] Phrases, bool RequireWakeWord = false);
    private sealed record Result(string? Text, string? Error);
    private const string Argument = "--recognize-once";
    private readonly Process _process;
    private readonly Task<string> _output;
    private bool _disposed;

    public OnDemandRecognition(string modelPath)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            WorkingDirectory = AppContext.BaseDirectory
        };
        start.ArgumentList.Add(Argument);
        start.ArgumentList.Add(modelPath);
        _process = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить распознавание.");
        _output = _process.StandardOutput.ReadToEndAsync();
    }

    public async Task<string> RecognizeAsync(Request request)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        try
        {
            using (Stream input = _process.StandardInput.BaseStream)
                await JsonSerializer.SerializeAsync(input, request, cancellationToken: deadline.Token).ConfigureAwait(false);
            var result = JsonSerializer.Deserialize<Result>(await _output.WaitAsync(deadline.Token).ConfigureAwait(false));
            await _process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            return result?.Text ?? throw new InvalidOperationException(result?.Error ?? "Распознавание завершилось без результата.");
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            throw new TimeoutException("Распознавание заняло слишком много времени.");
        }
    }

    public static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args is not [Argument, var modelPath]) return false;
        using Stream output = Console.OpenStandardOutput();
        Result result;
        try
        {
            Vosk.Vosk.SetLogLevel(-1);
            using var model = new SpeechModel(modelPath);
            using Stream input = Console.OpenStandardInput();
            var request = JsonSerializer.Deserialize<Request>(input);
            if (request is null) return true;
            if (request.Audio.Length is < 3200 or > 40 * 32000 || request.Audio.Length % 2 != 0)
                throw new InvalidDataException("Неверная длина записи.");
            result = new Result(Decode(model, request), null);
        }
        catch (Exception ex)
        {
            result = new Result(null, ex.Message);
            exitCode = 1;
        }
        JsonSerializer.Serialize(output, result);
        return true;
    }

    public static string Decode(SpeechModel model, Request request)
    {
        bool requireWake = request.RequireWakeWord;
        if (requireWake && !WakeWordDetector.MightStartWithName(model, request.WakeWord, request.Audio)) return "";
        using var session = new SpeechRecognitionSession(model, request.WakeWord, request.Phrases, includeCommands: !request.Dictation);
        var pieces = new List<string>();
        var corrections = new HashSet<string>(request.Corrections, StringComparer.OrdinalIgnoreCase);
        var recipes = new HashSet<string>(request.Commands, StringComparer.OrdinalIgnoreCase);
        var buffer = new byte[3200];
        void Append(IReadOnlyList<SpeechCandidate> choices)
        {
            if (requireWake && !choices.Any(c => !c.Guided && WakePhrase.GetPrefixLength(c.Text, request.WakeWord) > 0)) return;
            string? phrase = request.Dictation ? choices.FirstOrDefault(c => !c.Guided)?.Text :
                SpeechRecognitionSession.Select(choices, request.WakeWord, !requireWake, request.UseAi, corrections.Contains, recipes.Contains);
            if (string.IsNullOrWhiteSpace(phrase)) return;
            pieces.Add(phrase);
            requireWake = false;
        }
        for (int offset = 0; offset < request.Audio.Length; offset += buffer.Length)
        {
            int count = Math.Min(request.Audio.Length - offset, buffer.Length);
            Buffer.BlockCopy(request.Audio, offset, buffer, 0, count);
            if (session.Accept(buffer, count).Candidates is { } choices) Append(choices);
        }
        Append(session.Finish());
        return string.Join(' ', pieces);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { if (!_process.HasExited) _process.Kill(); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        finally { _process.Dispose(); }
    }
}
