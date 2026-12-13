using System.Runtime.InteropServices;
using SmartDisplayProfileSwitcher.Hotkeys;

namespace SmartDisplayProfileSwitcher.UI;

internal static class InputDialog
{
    public static string? Show(IWin32Window? owner, string title, string prompt, string value)
    {
        using var f = new Form
        {
            Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen,
            MinimizeBox = false, MaximizeBox = false, ClientSize = new Size(380, 120), Font = SystemFonts.MessageBoxFont, TopMost = owner is null,
        };
        var lbl = new Label { Text = prompt, Left = 12, Top = 12, AutoSize = true };
        var box = new TextBox { Left = 12, Top = 36, Width = 356, Text = value };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = 212, Top = 80, Width = 75 };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 293, Top = 80, Width = 75 };
        f.Controls.AddRange([lbl, box, ok, cancel]);
        f.AcceptButton = ok; f.CancelButton = cancel;
        return (owner is null ? f.ShowDialog() : f.ShowDialog(owner)) == DialogResult.OK ? box.Text.Trim() : null;
    }
}

/// <summary>Press the combination you want; Backspace clears it.</summary>
internal sealed class HotkeyDialog : Form
{
    [DllImport("user32.dll")] static extern short GetKeyState(int vk);
    static bool WinDown => (GetKeyState(0x5B) & 0x8000) != 0 || (GetKeyState(0x5C) & 0x8000) != 0;

    readonly TextBox _box;
    public string? Hotkey { get; private set; }

    public HotkeyDialog(string? current)
    {
        Text = "Set hotkey"; FormBorderStyle = FormBorderStyle.FixedDialog; StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false; MaximizeBox = false; ClientSize = new Size(380, 140); Font = SystemFonts.MessageBoxFont; KeyPreview = true;
        Hotkey = current;
        var lbl = new Label { Text = "Press the key combination (e.g. Ctrl+Alt+Win+1).\nBackspace clears it.", Left = 12, Top = 12, AutoSize = true };
        _box = new TextBox { Left = 12, Top = 54, Width = 356, ReadOnly = true, Text = current ?? "(none)", TabStop = false };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = 212, Top = 100, Width = 75 };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 293, Top = 100, Width = 75 };
        Controls.AddRange([lbl, _box, ok, cancel]);
        CancelButton = cancel;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        var key = keyData & Keys.KeyCode;
        if (key == Keys.Escape && (keyData & Keys.Modifiers) == 0) return base.ProcessCmdKey(ref msg, keyData);
        if (key == Keys.Back && (keyData & Keys.Modifiers) == 0) { Hotkey = null; _box.Text = "(none)"; return true; }
        if (key == Keys.Enter && (keyData & Keys.Modifiers) == 0) { DialogResult = DialogResult.OK; return true; }
        var text = HotkeyManager.Format(keyData, WinDown);
        if (text is not null && HotkeyManager.TryParse(text, out _, out _, out _)) { Hotkey = text; _box.Text = text; }
        return true;
    }
}
