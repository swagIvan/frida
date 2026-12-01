using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using System.Windows.Input;
using System.Windows.Interop;

namespace FridayAssistant;

internal readonly record struct HotkeyChord(uint Modifiers, int VirtualKey)
{
    public static HotkeyChord Default => new(3, 0x20); // Ctrl + Alt + Space
    public static HotkeyChord DefaultDictation => new(3, 0x44); // Ctrl + Alt + D

    public override string ToString()
    {
        if (VirtualKey == 0) return "Не назначена";
        var parts = new List<string>();
        if ((Modifiers & 2) != 0) parts.Add("Ctrl");
        if ((Modifiers & 1) != 0) parts.Add("Alt");
        if ((Modifiers & 4) != 0) parts.Add("Shift");
        if ((Modifiers & 8) != 0) parts.Add("Win");
        parts.Add(VirtualKey == 0x20 ? "Пробел" : KeyInterop.KeyFromVirtualKey(VirtualKey).ToString());
        return string.Join(" + ", parts);
    }

    public static HotkeyChord Capture(Key key, ModifierKeys mods)
    {
        uint modifiers = 0;
        if (mods.HasFlag(ModifierKeys.Alt)) modifiers |= 1;
        if (mods.HasFlag(ModifierKeys.Control)) modifiers |= 2;
        if (mods.HasFlag(ModifierKeys.Shift)) modifiers |= 4;
        if (mods.HasFlag(ModifierKeys.Windows)) modifiers |= 8;
        int virtualKey = KeyInterop.VirtualKeyFromKey(key);
        modifiers &= virtualKey switch
        {
            0x10 or 0xA0 or 0xA1 => ~4u,
            0x11 or 0xA2 or 0xA3 => ~2u,
            0x12 or 0xA4 or 0xA5 => ~1u,
            0x5B or 0x5C => ~8u,
            _ => uint.MaxValue
        };
        return new HotkeyChord(modifiers, virtualKey);
    }

    [JsonIgnore]
    public bool IsSupported => VirtualKey == 0 || Modifiers <= 15 &&
        VirtualKey is >= 0x08 and <= 0xFE and not (0xE5 or 0xE7);
}

internal sealed class DesktopHotkey(HwndSource source, int identifier, Action pressed) : IDisposable
{
    private const int Message = 0x0312;
    public HotkeyChord Active { get; private set; }

    public bool TryAssign(HotkeyChord chord)
    {
        if (!chord.IsSupported) return false;
        if (chord == Active) return true;
        HotkeyChord previous = Active;
        Remove();
        if (chord.VirtualKey == 0 || Register(chord)) return true;
        if (previous.VirtualKey != 0) Register(previous);
        return false;
    }

    private bool Register(HotkeyChord chord)
    {
        if (!RegisterHotKey(source.Handle, identifier, chord.Modifiers | 0x4000, (uint)chord.VirtualKey)) return false;
        Active = chord;
        source.AddHook(OnMessage);
        return true;
    }

    private IntPtr OnMessage(IntPtr window, int message, IntPtr key, IntPtr data, ref bool handled)
    {
        if (message == Message && key.ToInt32() == identifier)
        {
            handled = true;
            pressed();
        }
        return IntPtr.Zero;
    }

    private void Remove()
    {
        if (Active.VirtualKey == 0) return;
        source.RemoveHook(OnMessage);
        UnregisterHotKey(source.Handle, identifier);
        Active = default;
    }

    public void Dispose() => Remove();

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr process);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    internal static bool KeyDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    internal readonly record struct FocusTarget(IntPtr Window, IntPtr Control);

    internal static FocusTarget CurrentFocus()
    {
        IntPtr window = GetForegroundWindow();
        if (window == IntPtr.Zero) return default;
        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        uint thread = GetWindowThreadProcessId(window, IntPtr.Zero);
        return thread != 0 && GetGUIThreadInfo(thread, ref info) ? new(window, info.Focus) : default;
    }

    internal static bool TypeText(FocusTarget target, string text)
    {
        if (target.Control == IntPtr.Zero || CurrentFocus() != target || text.Length is 0 or > 3000 ||
            KeyDown(0x10) || KeyDown(0x11) || KeyDown(0x12) || KeyDown(0x5B) || KeyDown(0x5C)) return false;

        var inputs = new NativeInput[text.Length * 2];
        for (int index = 0; index < text.Length; index++)
        {
            inputs[index * 2] = new NativeInput { Type = 1, ScanCode = text[index], Flags = 4 };
            inputs[index * 2 + 1] = new NativeInput { Type = 1, ScanCode = text[index], Flags = 6 };
        }
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeInput>()) == inputs.Length;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size, Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct NativeInput
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(10)] public ushort ScanCode;
        [FieldOffset(12)] public uint Flags;
    }

    [DllImport("user32.dll")] private static extern uint SendInput(uint count, NativeInput[] inputs, int size);
}
