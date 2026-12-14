using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;

namespace DisplayDeck.UI.Pages;

public partial class HomeAssistantPage : Page
{
    static AppController App => AppController.Instance!;

    public HomeAssistantPage()
    {
        InitializeComponent();
        Loaded += (_, _) => { App.BridgeStatusChanged += ShowStatus; LoadValues(); };
        Unloaded += (_, _) => App.BridgeStatusChanged -= ShowStatus;
    }

    void LoadValues()
    {
        var m = App.Config.Mqtt;
        EnabledSwitch.IsChecked = m.Enabled;
        HostBox.Text = m.Host;
        PortBox.Value = m.Port;
        UserBox.Text = m.Username;
        PasswordBox.Password = "";
        PasswordBox.PlaceholderText = string.IsNullOrEmpty(m.ProtectedPassword) ? "" : "Saved";
        NodeBox.Text = m.NodeId;
        NodeBox.PlaceholderText = Environment.MachineName.ToLowerInvariant();
        PrefixBox.Text = m.DiscoveryPrefix == "homeassistant" ? "" : m.DiscoveryPrefix;

        var node = m.EffectiveNodeId;
        DeviceTitle.Text = $"{Environment.MachineName} Displays";
        DeviceDescription.Text = $"select.{node}_displays_display_profile picks a profile and shows the active one. " +
                                 $"Each profile also gets a button, such as button.{node}_displays_<profile name>.\n" +
                                 "Matching the Stream Deck keys, there's also a Rescue button, a Sound follows the window switch, a button for each workspace, " +
                                 "a power switch for your TV (once it's set up), volume sliders and mute switches for each sound output and app, " +
                                 "microphone mute, and HDR, brightness and input for each screen.";
        DeviceDescription.TextWrapping = TextWrapping.Wrap;

        SoundSwitch.IsChecked = m.SoundEntities;
        _loadingRemoveAfter = true;
        RemoveAfterBox.ItemsSource = RemoveAfterChoices.Select(c => c.Label).ToList();
        int i = Array.FindIndex(RemoveAfterChoices, c => c.Days == m.RemoveAfterDays);
        RemoveAfterBox.SelectedIndex = i >= 0 ? i : Array.FindIndex(RemoveAfterChoices, c => c.Days == 30);
        _loadingRemoveAfter = false;
        ShowStatus();
    }

    static readonly (int Days, string Label)[] RemoveAfterChoices = [(7, "After a week"), (30, "After 30 days"), (90, "After 90 days"), (0, "Never")];
    bool _loadingRemoveAfter;

    void Sound_Click(object sender, RoutedEventArgs e) => App.SetSoundEntities(SoundSwitch.IsChecked == true);

    void RemoveAfter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingRemoveAfter || RemoveAfterBox.SelectedIndex < 0) return;
        int days = RemoveAfterChoices[RemoveAfterBox.SelectedIndex].Days;
        if (days != App.Config.Mqtt.RemoveAfterDays) App.Update(c => c.Mqtt.RemoveAfterDays = days);
    }

    async void RemoveNow_Click(object sender, RoutedEventArgs e)
    {
        RemoveNowButton.IsEnabled = false;
        try
        {
            var n = await App.RemoveGoneDevicesAsync();
            RemoveNowText.Text = n switch
            {
                null => "Connect to Home Assistant first.",
                0 => "Nothing to remove: every device Home Assistant has from this PC is connected.",
                1 => "Removed 1 device.",
                _ => $"Removed {n} devices.",
            };
        }
        catch (Exception ex) { RemoveNowText.Text = "Couldn't remove them: " + ex.Message; }
        finally { RemoveNowButton.IsEnabled = true; }
    }

    void ShowStatus()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(ShowStatus); return; }
        var m = App.Config.Mqtt;
        if (!m.Enabled) { Status.IsOpen = false; return; }
        var s = App.BridgeStatus;
        Status.IsOpen = true;
        Status.Title = App.BridgeConnected ? "Connected" : s.StartsWith("Login", StringComparison.Ordinal) || s.StartsWith("Can't", StringComparison.Ordinal) ? "Not connected" : "Connecting";
        Status.Message = App.BridgeConnected ? $"Home Assistant can see and control this PC through {m.Host}." : s;
        Status.Severity = App.BridgeConnected ? InfoBarSeverity.Success
            : Status.Title == "Not connected" ? InfoBarSeverity.Error : InfoBarSeverity.Informational;
    }

    void Enabled_Click(object sender, RoutedEventArgs e)
    {
        bool on = EnabledSwitch.IsChecked == true;
        if (on && string.IsNullOrWhiteSpace(HostBox.Text))
        {
            EnabledSwitch.IsChecked = false;
            _ = Dialogs.AlertAsync("Broker address needed", "Enter your MQTT broker address below, then select Save and connect.");
            return;
        }
        App.Update(c => c.Mqtt.Enabled = on);
        ShowStatus();
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(HostBox.Text)) { _ = Dialogs.AlertAsync("Broker address needed", "Enter the address of your MQTT broker, usually your Home Assistant's IP address."); return; }
        var pw = PasswordBox.Password;
        App.Update(c =>
        {
            c.Mqtt.Enabled = true;
            c.Mqtt.Host = HostBox.Text.Trim();
            c.Mqtt.Port = (int)(PortBox.Value ?? 1883);
            c.Mqtt.Username = UserBox.Text.Trim();
            if (!string.IsNullOrEmpty(pw)) c.Mqtt.Password = pw;
            c.Mqtt.NodeId = NodeBox.Text.Trim();
            c.Mqtt.DiscoveryPrefix = string.IsNullOrWhiteSpace(PrefixBox.Text) ? "homeassistant" : PrefixBox.Text.Trim();
        });
        LoadValues();
    }
}
