using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace FridayAssistant;

internal static class DesktopCommands
{
    private static readonly Regex OpenPhrase = new(
        @"^(?:пожалуйста\s+)?(?:открой|открыть|открои|откройте|запусти|запустить)\s+(.+?)(?:\s+пожалуйста)?$",
        RegexOptions.CultureInvariant);

    internal const string VpnTarget = "VPN";

    internal static readonly string[] VpnSpokenNames =
    [
        "впн", "в п н", "ви пи эн", "ви пи ен", "ви п эн", "вэ пэ эн", "ве пе эн", "в п эн",
        "фл клэш", "фл клэш икс", "фла клэш", "фла клэш икс", "фла клаш", "фла клаш икс",
        "флэш клэш", "флэш клэш икс", "флаклаш икс", "vpn", "flclashx"
    ];

    private static readonly HashSet<string> VpnNames = new(VpnSpokenNames.Select(CompactTarget));

    // These are observed Vosk transcriptions, usable only when its command decoder
    // independently heard a high-confidence VPN name after a launch verb.
    private static readonly HashSet<string> VpnTranscriptFragments =
        new[] { "вып", "вы по", "в по", "вы пэн", "вы плен", "ви пен", "ви пин", "в", "вы" }
            .Select(CompactTarget).ToHashSet();

    internal static bool HasLaunchTarget(string command) => GetOpenTarget(command) is not null;

    internal static bool IsVpnRecognitionFragment(string command) =>
        GetOpenTarget(command) is { } spokenTarget && VpnTranscriptFragments.Contains(spokenTarget);

    public static string? GetTarget(string command)
    {
        string? target = GetOpenTarget(command);
        if (target is not null && VpnNames.Contains(target)) return VpnTarget;

        return target switch
        {
            "дискорд" or "дискор" or "дискорта" or "дискорда" or "дескорд" or "дискорт" or "дискомфорт" or "дискомфорта" or "скотт" or "discord" => "Discord",
            "стим" or "стима" or "стем" or "steam" => "Steam",
            "телеграм" or "телеграмм" or "телеграма" or "телеграмма" or "телеграмдесктоп" or "telegram" or "telegramdesktop" => "Telegram Desktop",
            "ютуб" or "ютюб" or "ютюба" or "ютуба" or "youtube" => "YouTube",
            "загрузки" or "папкузагрузок" => "Загрузки",
            "настройки" or "параметры" or "настройкивиндовс" or "параметрыwindows" => "Параметры Windows",
            _ => null
        };
    }

    private static string? GetOpenTarget(string command)
    {
        Match match = OpenPhrase.Match(CommandLanguage.Canonicalize(command));
        return match.Success ? CompactTarget(match.Groups[1].Value) : null;
    }

    private static string CompactTarget(string target) => Regex.Replace(target, @"[\s-]+", "");

    public static string? ResolveLaunchTarget(string name)
    {
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string programFiles32 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string shortcuts = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        string commonShortcuts = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);

        string? preferred = name switch
        {
            "Discord" => Existing(Path.Combine(shortcuts, "Discord Inc", "Discord.lnk"),
                                  Path.Combine(shortcuts, "Discord.lnk")) ?? FindDiscordExecutable(local),
            "Steam" => Existing(Path.Combine(programFiles32, "Steam", "steam.exe"),
                                Path.Combine(programFiles, "Steam", "steam.exe"),
                                ReadRegistryPath(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamExe"),
                                Path.Combine(commonShortcuts, "Steam", "Steam.lnk")),
            "Telegram Desktop" => Existing(Path.Combine(roaming, "Telegram Desktop", "Telegram.exe"),
                                           Path.Combine(programFiles, "Telegram Desktop", "Telegram.exe"),
                                           Path.Combine(programFiles32, "Telegram Desktop", "Telegram.exe")),
            VpnTarget => Existing(Path.Combine(programFiles, "FlClashX", "FlClashX.exe"),
                                   Path.Combine(programFiles32, "FlClashX", "FlClashX.exe"),
                                   Path.Combine(local, "Programs", "FlClashX", "FlClashX.exe")),
            "YouTube" => "https://www.youtube.com/",
            "Загрузки" => GetDownloadsDirectory(),
            "Параметры Windows" => "ms-settings:",
            _ => null
        };
        return preferred ?? FindInstalledShortcut(name);
    }

    private static string? FindInstalledShortcut(string name)
    {
        string[] labels = name switch
        {
            VpnTarget => ["flclashx","flclash","amneziavpn","protonvpn","wireguard","outline","hiddify","happ","v2rayn","nekoray","openvpn connect","nordvpn","surfshark","clash verge"],
            "Telegram Desktop" => ["telegram", "telegram desktop"],
            _ => [name]
        };
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 5 };
        foreach (var folder in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory })
        {
            string root = Environment.GetFolderPath(folder);
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (string link in Directory.EnumerateFiles(root, "*.lnk", options))
                    if (labels.Contains(Path.GetFileNameWithoutExtension(link), StringComparer.OrdinalIgnoreCase)) return link;
            }
            catch (IOException) { }
        }
        return null;
    }

    private static string? Existing(params string?[] paths) => paths.FirstOrDefault(File.Exists);

    private static string? GetDownloadsDirectory()
    {
        const string folders = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";
        const string downloads = "{374DE290-123F-4565-9164-39C4925E467B}";
        string path = ReadRegistryPath(folders, downloads)
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        return Directory.Exists(path) ? path : null;
    }

    private static string? ReadRegistryPath(string key, string name)
    {
        try
        {
            return Registry.GetValue(key, name, null) as string;
        }
        catch (System.Security.SecurityException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? FindDiscordExecutable(string local)
    {
        string directory = Path.Combine(local, "Discord");
        if (!Directory.Exists(directory))
            return null;

        return Directory.EnumerateDirectories(directory, "app-*")
            .OrderByDescending(path => Version.TryParse(Path.GetFileName(path)[4..], out Version? version) ? version : null)
            .Select(path => Path.Combine(path, "Discord.exe"))
            .FirstOrDefault(File.Exists);
    }
}


