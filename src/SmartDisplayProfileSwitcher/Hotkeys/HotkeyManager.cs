using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace SmartDisplayProfileSwitcher.Hotkeys;

/// <summary>Global hotkeys via RegisterHotKey on a message-only window.</summary>
public sealed class HotkeyManager : IDisposable
{
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    const int WM_HOTKEY = 0x0312;
    const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_WIN = 8, MOD_NOREPEAT = 0x4000;

    readonly HwndSource _source;
    readonly Dictionary<int, Action> _actions = new();
    int _nextId = 1;

    public HotkeyManager()
    {
        var p = new HwndSourceParameters("SmartDisplayProfileSwitcher.Hotkeys") { ParentWindow = new IntPtr(-3), WindowStyle = 0 }; // HWND_MESSAGE
        _source = new HwndSource(p);
        _source.AddHook(WndProc);
    }

    /// <summary>Registers a hotkey like "Ctrl+Alt+Win+1". Returns an error message, or null on success.</summary>
    public string? Register(string text, Action action)
    {
        if (!TryParse(text, out var mods, out var vk, out var err)) return err;
        int id = _nextId++;
        if (!RegisterHotKey(_source.Handle, id, mods | MOD_NOREPEAT, vk))
            return $"{text} is already used by another program.";
        _actions[id] = action;
        return null;
    }

    public void UnregisterAll()
    {
        foreach (var id in _actions.Keys) UnregisterHotKey(_source.Handle, id);
        _actions.Clear();
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && _actions.TryGetValue(wParam.ToInt32(), out var a)) { a(); handled = true; }
        return IntPtr.Zero;
    }

    public static bool TryParse(string text, out uint mods, out uint vk, out string? error)
    {
        mods = 0; vk = 0; error = null;
        Key key = Key.None;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= MOD_CONTROL; break;
                case "alt": mods |= MOD_ALT; break;
                case "shift": mods |= MOD_SHIFT; break;
                case "win": case "windows": mods |= MOD_WIN; break;
                default:
                    if (key != Key.None) { error = $"'{text}' has more than one key."; return false; }
                    var name = raw.Length == 1 && char.IsDigit(raw[0]) ? "D" + raw : raw;
                    if (!Enum.TryParse(name, true, out key) || key == Key.None) { error = $"Unknown key '{raw}'."; return false; }
                    break;
            }
        }
        if (key == Key.None) { error = $"'{text}' has no key."; return false; }
        if (mods == 0) { error = $"'{text}' needs at least one of Ctrl, Alt, Shift, Win."; return false; }
        vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        return true;
    }

    /// <summary>Turns a key press into "Ctrl+Alt+Win+1" form, or null while only modifiers are held.</summary>
    public static string? Format(Key key, ModifierKeys mods, bool win)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin or Key.System or Key.None) return null;
        var parts = new List<string>();
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (win || mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        var k = key.ToString();
        parts.Add(k.Length == 2 && k[0] == 'D' && char.IsDigit(k[1]) ? k[1..] : k);
        return string.Join('+', parts);
    }

    public void Dispose() { UnregisterAll(); _source.Dispose(); }
}
