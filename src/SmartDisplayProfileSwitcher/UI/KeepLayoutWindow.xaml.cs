using System.Windows;
using System.Windows.Threading;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace SmartDisplayProfileSwitcher.UI;

/// <summary>Like Windows' own "Keep these display settings?": goes back to the previous layout unless the user confirms in time.</summary>
public partial class KeepLayoutWindow : FluentWindow
{
    readonly TaskCompletionSource<bool> _result = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    readonly DateTime _deadline;
    readonly int _seconds;
    readonly string _profile;

    KeepLayoutWindow(string profileName, int seconds)
    {
        InitializeComponent();
        SystemThemeWatcher.Watch(this, WindowBackdropType.Mica, true);
        _profile = profileName;
        _seconds = Math.Clamp(seconds, 5, 120);
        _deadline = DateTime.UtcNow.AddSeconds(_seconds);
        Countdown.Maximum = _seconds;
        _timer.Tick += (_, _) => Tick();
        Tick();
        Loaded += (_, _) =>
        {
            // Centre on the main display, which is the one the new layout just made primary.
            var wa = SystemParameters.WorkArea;
            Left = wa.Left + (wa.Width - ActualWidth) / 2;
            Top = wa.Top + (wa.Height - ActualHeight) / 2;
            Activate();

            _timer.Start();
        };
        Closed += (_, _) => { _timer.Stop(); if (_result.TrySetResult(false)) Log.Info("Keep-layout prompt: revert (window closed)."); };
    }

    void Tick()
    {
        var left = Math.Max(0, (_deadline - DateTime.UtcNow).TotalSeconds);
        int secs = (int)Math.Ceiling(left);
        Message.Text = $"Switched to {_profile}. If you can't see this, it goes back to your previous layout in {secs} second{(secs == 1 ? "" : "s")}.";
        RevertButton.Content = $"Revert ({secs})";
        Countdown.Value = left;
        if (left <= 0) Finish(false, "time ran out");
    }

    void Finish(bool keep, string why)
    {
        if (!_result.Task.IsCompleted) Log.Info($"Keep-layout prompt: {(keep ? "kept" : "revert")} ({why}).");
        _timer.Stop();
        _result.TrySetResult(keep);
        if (IsLoaded) Close();
    }

    void Keep_Click(object sender, RoutedEventArgs e) => Finish(true, "button");
    void Revert_Click(object sender, RoutedEventArgs e) => Finish(false, "button");

    /// <summary>True to keep the new layout, false to revert (button, Esc, closing the window or the timer running out).</summary>
    public static KeepLayoutWindow? Open { get; private set; }

    /// <summary>Answers an open prompt (used by the test pipe command).</summary>
    public static void Answer(bool keep) => Open?.Finish(keep, "command");

    public static Task<bool> AskAsync(string profileName, int seconds)
    {
        var w = new KeepLayoutWindow(profileName, seconds);
        Open = w;
        w.Closed += (_, _) => { if (Open == w) Open = null; };
        w.Show();
        return w._result.Task;
    }
}
