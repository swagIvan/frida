using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace FridayAssistant;

public partial class MainWindow
{
    private long _intentTurn;

    private static async Task<string> RunLocalWorkerAsync(string script, string? action, string? text)
    {
        string root = AppContext.BaseDirectory;
        var info = new ProcessStartInfo(Path.Combine(root, "voice-natural", "runtime", "python.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            RedirectStandardInput = true, WorkingDirectory = root
        };
        info.ArgumentList.Add("-B");
        info.ArgumentList.Add(Path.Combine(root, script == "media.py" ? "media-control" : "semantic", script));
        if (action != null) info.ArgumentList.Add(action);
        using var child = new Process { StartInfo = info };
        try
        {
            child.Start();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var result = child.StandardOutput.ReadToEndAsync(timeout.Token);
            if (text != null) await child.StandardInput.WriteLineAsync(JsonSerializer.Serialize(text));
            child.StandardInput.Close();
            await child.WaitForExitAsync(timeout.Token);
            return child.ExitCode == 0 ? (await result).Trim() : "";
        }
        catch (OperationCanceledException) { if (!child.HasExited) child.Kill(true); return ""; }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException) { return ""; }
    }

    private async Task SetPlaybackAsync(string action)
    {
        string result = await RunLocalWorkerAsync("media.py", action, null);
        if (_closing) return;
        Speak(result switch {
            "already" => action == "pause" ? "Уже на паузе." : "Музыка уже играет.",
            "ok" => "Хорошо.",
            "absent" => "Открой проигрыватель.",
            _ => "Не удалось управлять этим проигрывателем."
        }, brief: true);
    }

    private async Task<bool> TrySemanticMediaAsync(string phrase, long turn)
    {
        if (MediaCommandLanguage.IsAmbiguous(phrase))
        {
            Speak("Уточни, что сделать с музыкой или громкостью.");
            return true;
        }

        string? candidate = MediaCommandLanguage.Candidate(phrase, SemanticCommandsCheck.IsChecked == true);
        if (candidate == null) return false;

        string result = await RunLocalWorkerAsync("worker.py", candidate, phrase);
        if (_closing || turn != _intentTurn || SemanticCommandsCheck.IsChecked != true) return true;
        switch (result)
        {
            case "pause": case "play": await SetPlaybackAsync(result); return true;
            case "up": ChangeVolume(.10f); return true;
            case "down": ChangeVolume(-.10f); return true;
            case "clarify":
                Speak("Уточни, что сделать с музыкой или громкостью.");
                return true;
            default: return false;
        }
    }
}
