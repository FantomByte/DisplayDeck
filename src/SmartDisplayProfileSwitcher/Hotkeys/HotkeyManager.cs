using System.Runtime.InteropServices;

namespace SmartDisplayProfileSwitcher.Hotkeys;

/// <summary>Global hotkeys via RegisterHotKey on a hidden message window.</summary>
public sealed class HotkeyManager : NativeWindow, IDisposable
{
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    const int WM_HOTKEY = 0x0312;
    const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_WIN = 8, MOD_NOREPEAT = 0x4000;

    readonly Dictionary<int, Action> _actions = new();
    int _nextId = 1;

    public HotkeyManager() => CreateHandle(new CreateParams());

    /// <summary>Registers a hotkey like "Ctrl+Alt+Win+1". Returns an error message, or null on success.</summary>
    public string? Register(string text, Action action)
    {
        if (!TryParse(text, out var mods, out var key, out var err)) return err;
        int id = _nextId++;
        if (!RegisterHotKey(Handle, id, mods | MOD_NOREPEAT, (uint)key))
            return $"{text} is already used by another program.";
        _actions[id] = action;
        return null;
    }

    public void UnregisterAll()
    {
        foreach (var id in _actions.Keys) UnregisterHotKey(Handle, id);
        _actions.Clear();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY && _actions.TryGetValue((int)m.WParam, out var a)) a();
        base.WndProc(ref m);
    }

    public static bool TryParse(string text, out uint mods, out Keys key, out string? error)
    {
        mods = 0; key = Keys.None; error = null;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= MOD_CONTROL; break;
                case "alt": mods |= MOD_ALT; break;
                case "shift": mods |= MOD_SHIFT; break;
                case "win": case "windows": mods |= MOD_WIN; break;
                default:
                    if (key != Keys.None) { error = $"'{text}' has more than one key."; return false; }
                    var name = raw.Length == 1 && char.IsDigit(raw[0]) ? "D" + raw : raw;
                    if (!Enum.TryParse(name, true, out key) || key == Keys.None) { error = $"Unknown key '{raw}'."; return false; }
                    break;
            }
        }
        if (key == Keys.None) { error = $"'{text}' has no key."; return false; }
        if (mods == 0) { error = $"'{text}' needs at least one of Ctrl, Alt, Shift, Win."; return false; }
        return true;
    }

    /// <summary>Turns a key event from a capture box into "Ctrl+Alt+1" form, or null if only modifiers are held.</summary>
    public static string? Format(Keys keyData, bool win)
    {
        var key = keyData & Keys.KeyCode;
        if (key is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin or Keys.None) return null;
        var parts = new List<string>();
        if (keyData.HasFlag(Keys.Control)) parts.Add("Ctrl");
        if (keyData.HasFlag(Keys.Alt)) parts.Add("Alt");
        if (keyData.HasFlag(Keys.Shift)) parts.Add("Shift");
        if (win) parts.Add("Win");
        var k = key.ToString();
        parts.Add(k.Length == 2 && k[0] == 'D' && char.IsDigit(k[1]) ? k[1..] : k);
        return string.Join('+', parts);
    }

    public void Dispose() { UnregisterAll(); DestroyHandle(); }
}
