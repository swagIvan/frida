using System.Diagnostics;
using System.IO;
using System.Text;
using NAudio.Wave;

namespace FridayAssistant;

internal static class PiperVoice
{
    private static string DirectoryPath => Path.Combine(AppContext.BaseDirectory, "voice");
    private static string Executable => Path.Combine(DirectoryPath, "piper.exe");
    private static string Model => Path.Combine(DirectoryPath, "ru_RU-irina-medium.onnx");

    public static bool IsAvailable => File.Exists(Executable) && File.Exists(Model) && File.Exists(Model + ".json");

    public static async Task SpeakAsync(string text, CancellationToken cancellation, Action<double>? playbackLevel = null,
        string? outputId = null)
    {
        string output = Path.Combine(Path.GetTempPath(), $"frida-{Guid.NewGuid():N}.wav");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var start = new ProcessStartInfo(Executable)
            {
                WorkingDirectory = DirectoryPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                StandardInputEncoding = new UTF8Encoding(false)
            };
            start.ArgumentList.Add("--model");
            start.ArgumentList.Add(Model);
            start.ArgumentList.Add("--output_file");
            start.ArgumentList.Add(output);

            using Process process = Process.Start(start) ?? throw new InvalidOperationException("Piper не запустился.");
            try
            {
                await process.StandardInput.WriteLineAsync(text.Replace('\r', ' ').Replace('\n', ' ').AsMemory(), timeout.Token);
                process.StandardInput.Close();
                await process.WaitForExitAsync(timeout.Token);
                if (process.ExitCode != 0)
                    throw new InvalidOperationException($"Piper завершился с кодом {process.ExitCode}.");
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
            }

            cancellation.ThrowIfCancellationRequested();
            using var reader = new WaveFileReader(output);
            await VoiceOutput.PlayAsync(reader, outputId, cancellation, playbackLevel);
        }
        finally
        {
            File.Delete(output);
        }
    }
}
