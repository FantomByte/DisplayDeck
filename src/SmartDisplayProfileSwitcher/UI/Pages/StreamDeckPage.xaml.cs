using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SmartDisplayProfileSwitcher.Config;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;

namespace SmartDisplayProfileSwitcher.UI.Pages;

public partial class StreamDeckPage : Page
{
    static AppController App => AppController.Instance!;
    static string ExePath => Environment.ProcessPath ?? "SmartDisplayProfileSwitcher.exe";
    static string ShortcutFolder => Path.Combine(AppConfig.Folder, "Stream Deck shortcuts");

    public StreamDeckPage()
    {
        InitializeComponent();
        Loaded += (_, _) => { App.Changed += Rebuild; Rebuild(); };
        Unloaded += (_, _) => App.Changed -= Rebuild;
    }

    void UpdatePluginStatus()
    {
        bool sd = Integrations.StreamDeckPlugin.StreamDeckInstalled;
        bool installed = Integrations.StreamDeckPlugin.Installed;
        InstallPluginButton.Content = installed ? "Reinstall plugin" : "Install plugin";
        InstallPluginButton.IsEnabled = sd;
        PluginStatus.Text = !sd ? "The Stream Deck app isn't installed on this PC."
            : !App.StreamDeckConnectionReady ? $"The plugin can't reach this app: port {App.Config.StreamDeckPort} is in use by another program. Change streamDeckPort in config.json, restart the app and reinstall the plugin."
            : installed ? "Installed. Reinstall after updating this app, or if the keys say App not running while it is."
            : "";
        PluginStatus.Visibility = PluginStatus.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void InstallPlugin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Integrations.StreamDeckPlugin.Install(App.Config);
            CopiedBar.Title = "Plugin sent to Stream Deck";
            CopiedBar.Message = "Confirm in the Stream Deck app if it asks. Then find Display Profiles in its list of actions.";
            CopiedBar.IsOpen = true;
        }
        catch (Exception ex) { _ = Dialogs.AlertAsync("Couldn't install the plugin", ex.Message); }
    }

    static string Command(Profile p) => $"\"{ExePath}\" {p.Id}";

    void Rebuild()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(Rebuild); return; }
        UpdatePluginStatus();
        CommandList.Children.Clear();
        foreach (var p in App.Config.Profiles)
        {
            var grid = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(Ui.Text(p.Name, "CardTitle"));
            var cmd = Ui.Text(Command(p), "CardDescription");
            cmd.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            cmd.TextWrapping = TextWrapping.NoWrap;
            cmd.TextTrimming = TextTrimming.CharacterEllipsis;
            cmd.ToolTip = Command(p);
            text.Children.Add(cmd);
            grid.Children.Add(text);

            var copy = new Button { Content = "Copy", Icon = new SymbolIcon { Symbol = SymbolRegular.Copy24 }, Margin = new Thickness(16, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            copy.Click += (_, _) => Copy(Command(p), $"Command for {p.Name} copied. Paste it into the Open action's App / File box.");
            Grid.SetColumn(copy, 1);
            grid.Children.Add(copy);
            CommandList.Children.Add(grid);
        }
    }

    void Copy(string text, string message)
    {
        try { Clipboard.SetText(text); ShowMessage(message, InfoBarSeverity.Success); }
        catch (Exception ex) { ShowMessage("Couldn't copy: " + ex.Message, InfoBarSeverity.Error); }
    }

    void ShowMessage(string message, InfoBarSeverity severity)
    {
        CopiedBar.Severity = severity;
        CopiedBar.Title = "";
        CopiedBar.Message = message;
        CopiedBar.IsOpen = true;
    }

    void CreateShortcuts_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(ShortcutFolder);
            foreach (var old in Directory.GetFiles(ShortcutFolder, "*.lnk")) File.Delete(old);
            var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows Script Host isn't available.");
            dynamic shell = Activator.CreateInstance(shellType)!;
            foreach (var p in App.Config.Profiles)
            {
                var name = string.Concat(p.Name.Split(Path.GetInvalidFileNameChars())).Trim();
                if (name.Length == 0) name = p.Id;
                dynamic lnk = shell.CreateShortcut(Path.Combine(ShortcutFolder, name + ".lnk"));
                lnk.TargetPath = ExePath;
                lnk.Arguments = p.Id;
                lnk.WorkingDirectory = Path.GetDirectoryName(ExePath);
                lnk.IconLocation = ExePath + ",0";
                lnk.Description = "Switch displays to " + p.Name;
                lnk.Save();
            }
            ShowMessage($"Created {App.Config.Profiles.Count} shortcuts. Drag them onto Stream Deck keys.", InfoBarSeverity.Success);
            Process.Start(new ProcessStartInfo(ShortcutFolder) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("Stream Deck shortcuts: " + ex);
            ShowMessage("Couldn't create shortcuts: " + ex.Message, InfoBarSeverity.Error);
        }
    }
}
