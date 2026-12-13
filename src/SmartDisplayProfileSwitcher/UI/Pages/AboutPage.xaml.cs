using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;

namespace SmartDisplayProfileSwitcher.UI.Pages;

public partial class AboutPage : Page
{
    public AboutPage()
    {
        InitializeComponent();
        var v = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        VersionText.Text = "Version " + v.Split('+')[0];
    }

    void Repo_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://github.com/FantomByte/Smart-Display-Profile-Switcher") { UseShellExecute = true });
}
