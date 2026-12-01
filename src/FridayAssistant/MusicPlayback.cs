using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace FridayAssistant;

internal enum MusicPlaybackResult { Activated, SearchShown, AppOpened }

internal static class MusicPlayback
{
    private static readonly SemaphoreSlim OnePlayback = new(1, 1);
    private static readonly Condition Edits = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit);
    private static readonly Condition NamedTrackElements = new OrCondition(
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
    private static readonly Condition Buttons = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
    private static readonly Condition Documents = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document);

    public static async Task<MusicPlaybackResult> PlayAsync(MusicSettings settings, string title, string? launcher, CancellationToken cancellation)
    {
        await OnePlayback.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => PlayCoreAsync(settings, title, launcher, cancellation), cancellation).ConfigureAwait(false);
        }
        finally { OnePlayback.Release(); }
    }

    private static async Task<MusicPlaybackResult> PlayCoreAsync(MusicSettings settings, string title, string? launcher,
        CancellationToken cancellation)
    {
        bool web = settings.Version == MusicVersion.Web;
        string? executable = web ? null : MusicRouting.ResolveExecutable(launcher!);
        if (!web && executable is null)
            throw new InvalidOperationException("Выбери EXE музыкального приложения или его ярлык.");
        string target = web ? MusicRouting.WebSearch(settings.Service, title).AbsoluteUri : launcher!;
        cancellation.ThrowIfCancellationRequested();
        using var launched = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        MusicPlaybackResult result = web ? MusicPlaybackResult.SearchShown : MusicPlaybackResult.AppOpened;
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(9);
        IntPtr matchedWindow = IntPtr.Zero;
        bool searchSent = web;
        bool openedSearch = false;
        bool filledVkSearch = false;
        string searchTitle = CommandLanguage.Normalize(title);

        while (DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(450, cancellation).ConfigureAwait(false);
            IntPtr window = GetForegroundWindow();
            if (window == IntPtr.Zero) continue;
            if (matchedWindow != IntPtr.Zero && matchedWindow != window) return result;

            try
            {
                if (!TryGetWindow(window, web, executable, out var root)) continue;
                if (web && !IsBrowserSearchPage(root, settings.Service, title)) continue;
                matchedWindow = window;

                AutomationElement content = root.FindFirst(TreeScope.Descendants, Documents) ?? root;
                bool MayInteract() => CurrentWindow(window, cancellation) &&
                    (!web || IsBrowserSearchPage(root, settings.Service, title));

                if (web && settings.Service == MusicService.VK && !filledVkSearch &&
                    FindSearchField(content, musicOnly: true) is { } vkSearch &&
                    vkSearch.TryGetCurrentPattern(ValuePattern.Pattern, out object vkValue) &&
                    string.IsNullOrWhiteSpace(((ValuePattern)vkValue).Current.Value) &&
                    FillSearch(vkSearch, title, window, MayInteract))
                {
                    filledVkSearch = true;
                    continue;
                }
                if (!searchSent)
                {
                    var search = FindSearchField(content) ?? (ReferenceEquals(root, content) ? null : FindSearchField(root));
                    if (search is not null && FillSearch(search, title, window, MayInteract))
                    {
                        searchSent = true;
                        result = MusicPlaybackResult.SearchShown;
                    }
                    else if (!openedSearch && TryFindSearchButton(content) is { } button && MayInteract())
                    {
                        openedSearch = Invoke(button);
                    }
                    continue;
                }

                if (TryPlayExactTrack(content, searchTitle, MayInteract)) return MusicPlaybackResult.Activated;
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or ElementNotEnabledException or InvalidOperationException or
                UnauthorizedAccessException or COMException or System.ComponentModel.Win32Exception or ArgumentException)
            {
                // The selected player can reload or change its accessibility tree while opening.
            }
        }
        return result;
    }

    private static bool TryGetWindow(IntPtr window, bool web, string? executable, out AutomationElement root)
    {
        root = AutomationElement.FromHandle(window);
        uint id = GetWindowProcessId(window, out uint processId);
        if (id == 0 || processId == 0) return false;
        using var process = Process.GetProcessById((int)processId);
        if (web) return MusicRouting.IsBrowser(process.ProcessName);
        return string.Equals(process.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsBrowserSearchPage(AutomationElement root, MusicService service, string title)
    {
        foreach (var address in BrowserAddressBars(root))
        {
            if (address.TryGetCurrentPattern(ValuePattern.Pattern, out object pattern) &&
                ((ValuePattern)pattern).Current.Value is { Length: > 0 } value && MusicRouting.IsSearchAddress(service, value, title))
                return true;
        }
        return false;
    }

    private static IEnumerable<AutomationElement> BrowserAddressBars(AutomationElement root)
    {
        foreach (var edit in Descendants(root, Edits, 70))
        {
            string name = CommandLanguage.Normalize(edit.Current.Name ?? "");
            string id = edit.Current.AutomationId ?? "";
            if (name.Contains("address and search") || name.Contains("address bar") || name.Contains("адресная строка") ||
                name.Contains("адрес и поиск") || id == "urlbar-input" || id.Equals("addressEditBox", StringComparison.OrdinalIgnoreCase))
                yield return edit;
        }
    }

    private static AutomationElement? FindSearchField(AutomationElement content, bool musicOnly = false) => Descendants(content, Edits, 90)
        .FirstOrDefault(edit => !edit.Current.IsPassword && edit.Current.IsEnabled && !edit.Current.IsOffscreen &&
            (IsSearchName(edit.Current.Name, musicOnly) || IsSearchName(edit.Current.HelpText, musicOnly) ||
             IsSearchName(edit.Current.AutomationId, musicOnly)) &&
            edit.TryGetCurrentPattern(ValuePattern.Pattern, out object value) && !((ValuePattern)value).Current.IsReadOnly);

    private static AutomationElement? TryFindSearchButton(AutomationElement content) => Descendants(content, Buttons, 100)
        .FirstOrDefault(button => CommandLanguage.Normalize(button.Current.Name ?? "") is "поиск" or "search" or "искать" &&
            button.Current.IsEnabled && !button.Current.IsOffscreen);

    private static bool IsSearchName(string? name, bool musicOnly)
    {
        string text = CommandLanguage.Normalize(name ?? "");
        if (musicOnly && !(text.Contains("музы") || text.Contains("аудио") || text.Contains("трек") ||
            text.Contains("music") || text.Contains("audio") || text.Contains("track"))) return false;
        return !text.Contains("адрес") && !text.Contains("address") &&
            (text.Contains("поиск") || text.Contains("search") || text.Contains("искать") ||
             text.Contains("что хотите послушать") || text.Contains("what do you want to listen to"));
    }

    private static bool FillSearch(AutomationElement search, string title, IntPtr window, Func<bool> mayInteract)
    {
        if (!mayInteract() || !search.TryGetCurrentPattern(ValuePattern.Pattern, out object value)) return false;
        search.SetFocus();
        if (!mayInteract() || !search.Equals(AutomationElement.FocusedElement)) return false;
        ((ValuePattern)value).SetValue(title);

        // Some players run the search on Enter. Send Enter to the window of the verified search field.
        uint thread = GetWindowProcessId(window, out _);
        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        if (thread != 0 && GetGUIThreadInfo(thread, ref info) && info.Focus != IntPtr.Zero &&
            GetAncestor(info.Focus, 2) == window && mayInteract() && search.Equals(AutomationElement.FocusedElement))
        {
            const int returnKey = 0x0D;
            if (PostMessage(info.Focus, 0x100, (IntPtr)returnKey, (IntPtr)0x001C0001))
                PostMessage(info.Focus, 0x101, (IntPtr)returnKey, (IntPtr)unchecked((int)0xC01C0001));
        }
        return true;
    }

    private static bool TryPlayExactTrack(AutomationElement content, string title, Func<bool> mayPlay)
    {
        foreach (var element in Descendants(content, NamedTrackElements, 300))
        {
            if (element.Current.IsOffscreen || !MusicRouting.IsExactTrackLabel(element.Current.Name ?? "", title)) continue;
            if (IsPlayButton(element, title) && mayPlay() && Invoke(element)) return true;

            var row = TreeWalker.ControlViewWalker.GetParent(element);
            for (int depth = 0; row is not null && depth < 3 && !row.Equals(content); depth++)
            {
                // Keep the play button within the smallest result row, away from the global transport controls.
                if (row.Current.ControlType is var kind && (kind == ControlType.List || kind == ControlType.Table ||
                    kind == ControlType.Document || kind == ControlType.Pane)) break;
                var play = Descendants(row, Buttons, 12).Where(button => IsPlayButton(button, title)).Take(2).ToArray();
                if (play.Length == 1 && mayPlay() && Invoke(play[0])) return true;
                row = TreeWalker.ControlViewWalker.GetParent(row);
            }
        }
        return false;
    }

    private static bool IsPlayButton(AutomationElement element, string title)
    {
        if (element.Current.ControlType != ControlType.Button || !element.Current.IsEnabled) return false;
        string name = CommandLanguage.Normalize(element.Current.Name ?? "");
        return name is "play" or "воспроизвести" or "слушать" or "играть" || name == "play " + title ||
            name == "воспроизвести " + title || name == "слушать " + title;
    }

    private static bool Invoke(AutomationElement element)
    {
        if (!element.TryGetCurrentPattern(InvokePattern.Pattern, out object invoke)) return false;
        ((InvokePattern)invoke).Invoke();
        return true;
    }

    private static IEnumerable<AutomationElement> Descendants(AutomationElement root, Condition condition, int limit)
    {
        var all = root.FindAll(TreeScope.Descendants, condition);
        for (int index = 0; index < Math.Min(all.Count, limit); index++) yield return all[index];
    }

    private static bool CurrentWindow(IntPtr window, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        return GetForegroundWindow() == window;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")]
    private static extern uint GetWindowProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint kind);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size;
        public uint Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int CaretLeft, CaretTop, CaretRight, CaretBottom;
    }
}
