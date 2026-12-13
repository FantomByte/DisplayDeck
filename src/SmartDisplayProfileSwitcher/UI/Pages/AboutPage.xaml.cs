using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using SmartDisplayProfileSwitcher.Updates;

namespace SmartDisplayProfileSwitcher.UI.Pages;

public partial class AboutPage : Page
{
    static AppController App => AppController.Instance!;

    public AboutPage()
    {
        InitializeComponent();
        VersionText.Text = "Version " + Updater.CurrentText;
        Loaded += (_, _) => { App.UpdateStatusChanged += Show; Show(); };
        Unloaded += (_, _) => App.UpdateStatusChanged -= Show;
    }

    void Show()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(Show); return; }
        AutoCheckSwitch.IsChecked = App.Config.CheckForUpdates;
        UpdateStatus.Text = string.IsNullOrEmpty(App.UpdateStatus) ? "Look for a newer version on GitHub." : App.UpdateStatus;
        CheckButton.IsEnabled = !App.CheckingForUpdates;
        var u = App.AvailableUpdate;
        UpdateCard.Visibility = u is null ? Visibility.Collapsed : Visibility.Visible;
        if (u is null) return;
        UpdateTitle.Text = $"Version {u.Version.ToString(3)} is available";
        var firstLine = u.Notes.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith('#')) ?? "";
        UpdateNotes.Text = $"You have {Updater.CurrentText}. {firstLine}";
        InstallButton.IsEnabled = u.ZipUrl is not null && !App.UpdateStatus.EndsWith('…');
    }

    async void Check_Click(object sender, RoutedEventArgs e) => await App.CheckForUpdatesAsync(manual: true);

    async void Install_Click(object sender, RoutedEventArgs e)
    {
        InstallButton.IsEnabled = false;
        await App.InstallUpdateAsync();
    }

    void Notes_Click(object sender, RoutedEventArgs e) => Open(App.AvailableUpdate?.PageUrl ?? Updater.ReleasesPage);
    void Skip_Click(object sender, RoutedEventArgs e) => App.SkipUpdate();
    void AutoCheck_Click(object sender, RoutedEventArgs e) => App.Update(c => c.CheckForUpdates = AutoCheckSwitch.IsChecked == true);

    void Repo_Click(object sender, RoutedEventArgs e) => Open("https://github.com/FantomByte/Smart-Display-Profile-Switcher");

    static void Open(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
}
