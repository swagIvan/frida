using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace FridayAssistant;

internal enum MusicService { Local, VK, Yandex, Spotify, SoundCloud }
internal enum MusicVersion { Web, Desktop }

internal sealed record MusicSettings
{
    public MusicService Service { get; init; }
    public MusicVersion Version { get; init; }
    public Dictionary<MusicService, string> Launchers { get; init; } = new();
}

internal static partial class MusicRouting
{
    private const int MaxQuery = 170;

    [GeneratedRegex(@"^(?:найди и включи|найди|включи|открой|поставь|проиграй)\s+(?:мне\s+)?(?:песню|трек|композицию)\s+(.+)$")]
    private static partial Regex RequestPattern();

    public static bool TryGetTrack(string command, out string title)
    {
        var match = RequestPattern().Match(command);
        title = match.Success ? match.Groups[1].Value.Trim() : "";
        if (title.Length > MaxQuery) title = title[..MaxQuery].TrimEnd();
        return title.Length > 0 && title is not ("эту песню" or "эту" or "этот трек" or "этот");
    }

    public static string Label(MusicService service) => service switch
    {
        MusicService.VK => "VK Музыка",
        MusicService.Yandex => "Яндекс Музыка",
        MusicService.Spotify => "Spotify",
        MusicService.SoundCloud => "SoundCloud",
        _ => "Папка с музыкой"
    };

    public static Uri WebSearch(MusicService service, string title)
    {
        string query = Uri.EscapeDataString(title);
        return new Uri(service switch
        {
            MusicService.VK => "https://vk.com/audio?q=" + query,
            MusicService.Yandex => "https://music.yandex.ru/search?text=" + query + "&type=tracks",
            MusicService.Spotify => "https://open.spotify.com/search/" + query + "/tracks",
            MusicService.SoundCloud => "https://soundcloud.com/search/sounds?q=" + query,
            _ => throw new ArgumentOutOfRangeException(nameof(service))
        });
    }

    public static bool IsSearchAddress(MusicService service, string address, string title)
    {
        if (!address.Contains("://", StringComparison.Ordinal)) address = "https://" + address;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var current) || current.Scheme != "https" ||
            !current.IsDefaultPort || current.UserInfo.Length != 0) return false;
        var expected = WebSearch(service, title);
        if (!string.Equals(expected.Host, current.Host, StringComparison.OrdinalIgnoreCase)) return false;
        string wanted = CommandLanguage.Normalize(title);
        if (service == MusicService.Spotify)
        {
            string[] segments = current.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            int search = segments.Length > 0 && segments[0].StartsWith("intl-", StringComparison.Ordinal) ? 1 : 0;
            return segments.Length >= search + 2 && segments[search] == "search" &&
                CommandLanguage.Normalize(Uri.UnescapeDataString(segments[search + 1])) == wanted;
        }
        string path = Uri.UnescapeDataString(current.AbsolutePath);
        if (service == MusicService.VK ? path is not ("/audio" or "/music") && !path.StartsWith("/audios", StringComparison.Ordinal) :
            path.TrimEnd('/') != expected.AbsolutePath) return false;
        string key = service == MusicService.Yandex ? "text=" : "q=";
        return current.Query.TrimStart('?').Split('&').Any(pair => pair.StartsWith(key, StringComparison.Ordinal) &&
            CommandLanguage.Normalize(Uri.UnescapeDataString(pair[key.Length..].Replace('+', ' '))) == wanted);
    }

    public static bool IsDesktopTarget(string path) => Path.IsPathFullyQualified(path) && File.Exists(path) &&
        (Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
         Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase));

    public static string? FindDesktopLauncher(MusicService service)
    {
        string[] names = service switch
        {
            MusicService.VK => ["VK Музыка", "VK Music", "VKMusic", "ВКонтакте Музыка"],
            MusicService.Yandex => ["Яндекс Музыка", "Yandex Music", "YandexMusic"],
            MusicService.Spotify => ["Spotify"],
            MusicService.SoundCloud => ["SoundCloud", "SoundCloud Desktop", "soundcloud-desktop"],
            _ => []
        };
        string[] paths = [Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)];
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 3,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
        foreach (string root in paths.Where(Directory.Exists))
        {
            try
            {
                string? link = Directory.EnumerateFiles(root, "*.lnk", options)
                    .FirstOrDefault(file => names.Contains(Path.GetFileNameWithoutExtension(file), StringComparer.OrdinalIgnoreCase) &&
                        ResolveExecutable(file) is not null);
                if (link is not null) return link;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return null;
    }

    public static string? FindLocalTrack(string folder, string title)
    {
        if (!Directory.Exists(folder)) return null;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };
        string wanted = CommandLanguage.Normalize(title);
        string? partial = null;
        foreach (string path in Directory.EnumerateFiles(folder, "*", options).Take(20000))
        {
            if (Path.GetExtension(path).ToLowerInvariant() is not (".mp3" or ".wav" or ".flac" or ".m4a" or ".ogg" or ".wma")) continue;
            string name = CommandLanguage.Normalize(Path.GetFileNameWithoutExtension(path));
            if (name == wanted) return path;
            if (partial is null && name.Contains(wanted, StringComparison.Ordinal)) partial = path;
        }
        return partial;
    }

    public static string? ResolveExecutable(string launcher)
    {
        if (!IsDesktopTarget(launcher)) return null;
        if (Path.GetExtension(launcher).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            return IsBrowser(Path.GetFileNameWithoutExtension(launcher)) ? null : launcher;
        object? shell = null;
        object? shortcut = null;
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type is null) return null;
            shell = Activator.CreateInstance(type);
            if (shell is null) return null;
            shortcut = ((dynamic)shell).CreateShortcut(launcher);
            string? target = ((dynamic)shortcut).TargetPath;
            if (string.IsNullOrWhiteSpace(target) || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(target)) return null;
            return IsBrowser(Path.GetFileNameWithoutExtension(target)) ? null : target;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { return null; }
        finally
        {
            if (shortcut is not null) System.Runtime.InteropServices.Marshal.ReleaseComObject(shortcut);
            if (shell is not null) System.Runtime.InteropServices.Marshal.ReleaseComObject(shell);
        }
    }

    public static bool IsBrowser(string process) => process.ToLowerInvariant() is "chrome" or "chromium" or "msedge" or "msedge_proxy" or
        "msedgewebview2" or "firefox" or "librewolf" or "waterfox" or "browser" or "brave" or "opera" or "opera_gx" or "vivaldi" or "zen";

    public static bool IsExactTrackLabel(string label, string title)
    {
        string normalized = CommandLanguage.Normalize(label);
        string wanted = CommandLanguage.Normalize(title);
        return wanted.Length > 0 && (normalized == wanted || normalized == "play " + wanted ||
            normalized == "воспроизвести " + wanted || normalized == "слушать " + wanted);
    }
}
