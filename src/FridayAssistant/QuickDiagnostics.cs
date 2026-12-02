using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace FridayAssistant;

internal static class QuickDiagnostics
{
    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    public static async Task<string> ReadAsync()
    {
        var report = new List<string>();
        if (GetSystemTimes(out long idle, out long kernel, out long user))
        {
            await Task.Delay(800);
            if (GetSystemTimes(out long i, out long k, out long u) && k + u > kernel + user)
            {
                int usage = (int)Math.Clamp(100 - 100 * (i - idle) / (k + u - kernel - user), 0, 100);
                report.Add((usage >= 90 ? "Сейчас высокая загрузка процессора, " : "Загрузка процессора ") + usage + " процентов.");
            }
        }
        var memory = new Microsoft.VisualBasic.Devices.ComputerInfo();
        if (memory.AvailablePhysicalMemory < memory.TotalPhysicalMemory / 10)
            report.Add("Осталось меньше десяти процентов оперативной памяти.");
        var disk = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
        if (disk.AvailableFreeSpace < disk.TotalSize / 20) report.Add("На системном диске осталось меньше пяти процентов места.");
        report.Add("Температуру не измеряла.");
        return string.Join(" ", report);
    }
}
