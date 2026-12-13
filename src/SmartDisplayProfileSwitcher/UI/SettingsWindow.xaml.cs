using System.Windows;
using SmartDisplayProfileSwitcher.UI.Pages;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace SmartDisplayProfileSwitcher.UI;

public partial class SettingsWindow : FluentWindow
{
    public static SettingsWindow? Current { get; private set; }

    bool _pendingNewProfile;

    public SettingsWindow()
    {
        InitializeComponent();
        Current = this;
        Closed += (_, _) => { if (Current == this) Current = null; };
        SystemThemeWatcher.Watch(this, WindowBackdropType.Mica, true);
        Loaded += (_, _) =>
        {
            try { RootNavigation.Navigate(typeof(ProfilesPage)); }
            catch (Exception ex) { Log.Error("UI: navigate failed: " + ex); }
            if (_pendingNewProfile) { _pendingNewProfile = false; Dispatcher.BeginInvoke(PromptNewProfile, System.Windows.Threading.DispatcherPriority.ApplicationIdle); }
        };
    }

    public void Navigate(Type page) { if (IsLoaded) RootNavigation.Navigate(page); }

    /// <summary>Opens the "save current layout" dialog on the Profiles page.</summary>
    public void PromptNewProfile()
    {
        if (!IsLoaded) { _pendingNewProfile = true; return; }
        RootNavigation.Navigate(typeof(ProfilesPage));
        Dispatcher.BeginInvoke(() => _ = ProfilesPage.Current?.NewFromCurrentAsync(), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    public ContentDialogHost Dialogs => DialogHost;
}
