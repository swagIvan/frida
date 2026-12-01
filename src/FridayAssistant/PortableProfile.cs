using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace FridayAssistant;

internal static class PortableProfile
{
    public static bool Enabled { get; } = File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.mode"));

    public static string SettingsDirectory { get; } = Enabled
        ? Path.Combine(AppContext.BaseDirectory, "Data")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FridayAssistant");

    public static string InstanceName { get; } = Enabled
        ? @"Local\FridayAssistant.Portable." + FolderId()
        : @"Local\FridayAssistant.41D51858";

    private static string FolderId()
    {
        string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(folder.ToUpperInvariant())));
    }
}
