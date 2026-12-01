using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace FlexHotspot;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private bool _supported;

    public MainWindow()
    {
        InitializeComponent();
        _refreshTimer.Tick += (_, _) => RefreshStatus();
        Loaded += (_, _) => { CheckSupport(); RefreshStatus(); _refreshTimer.Start(); };
        Closed += (_, _) => _refreshTimer.Stop();
    }

    private static (int ExitCode, string Output) RunNetsh(string arguments)
    {
        try
        {
            var start = new ProcessStartInfo { FileName = "netsh.exe", Arguments = arguments, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            using var process = Process.Start(start);
            if (process is null) return (-1, "Could not start netsh.");
            string output = process.StandardOutput.ReadToEnd();
            string error = process.StandardError.ReadToEnd();
            process.WaitForExit(10000);
            if (!process.HasExited) { process.Kill(true); return (-1, "The Windows network command timed out."); }
            return (process.ExitCode, output + Environment.NewLine + error);
        }
        catch (Exception ex) { return (-1, ex.Message); }
    }

    private void CheckSupport()
    {
        var result = RunNetsh("wlan show drivers");
        _supported = result.ExitCode == 0 && Regex.IsMatch(result.Output, @"Hosted network supported\s*:\s*Yes", RegexOptions.IgnoreCase);
        AdapterState.Text = _supported ? "This Wi-Fi adapter reports support for Windows hosted networks." : "This Wi-Fi adapter does not report legacy hosted-network support. Try Windows' built-in Mobile Hotspot instead.";
        if (!_supported) { StatusText.Text = "Compatibility mode"; StatusDot.Fill = new SolidColorBrush(Color.FromRgb(220, 170, 75)); }
    }

    private void RefreshStatus()
    {
        var result = RunNetsh("wlan show hostednetwork");
        string output = result.Output;
        bool started = Regex.IsMatch(output, @"Status\s*:\s*Started", RegexOptions.IgnoreCase);
        HotspotState.Text = started ? "ON" : "OFF";
        StartButton.IsEnabled = !started && _supported;
        StopButton.IsEnabled = started;
        StatusText.Text = started ? "Hotspot active" : (_supported ? "Ready" : "Driver support unavailable");
        StatusDot.Fill = started ? new SolidColorBrush(Color.FromRgb(85, 201, 138)) : new SolidColorBrush(Color.FromRgb(122, 133, 141));
        var clients = output.Split('\n').Select(line => line.Trim()).Where(line => Regex.IsMatch(line, @"^(?:[0-9A-F]{2}[:-]){5}[0-9A-F]{2}\s+", RegexOptions.IgnoreCase)).ToArray();
        DeviceCount.Text = clients.Length.ToString();
        ClientsBox.Text = clients.Length > 0 ? string.Join(Environment.NewLine, clients) : "No connected clients detected.";
    }

    private void StartButton_Click(object sender, RoutedEventArgs e)
    {
        string ssid = SsidBox.Text.Trim();
        string password = PasswordBox.Password;
        if (ssid.Length is < 1 or > 32) { MessageBox.Show("The network name must be between 1 and 32 characters.", "FlexHotspot", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        if (password.Length is < 8 or > 63) { MessageBox.Show("The password must be between 8 and 63 characters.", "FlexHotspot", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        if (ssid.Contains('"') || password.Contains('"')) { MessageBox.Show("Please remove quotation marks from the network name and password.", "FlexHotspot", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        var configure = RunNetsh($"wlan set hostednetwork mode=allow ssid=\"{ssid}\" key=\"{password}\" keyUsage=persistent");
        if (configure.ExitCode != 0 || configure.Output.Contains("The hosted network couldn't be started", StringComparison.OrdinalIgnoreCase))
        { MessageBox.Show("Windows could not configure the hosted network.\n\n" + configure.Output, "FlexHotspot", MessageBoxButton.OK, MessageBoxImage.Error); return; }
        var start = RunNetsh("wlan start hostednetwork");
        if (start.ExitCode != 0 || start.Output.Contains("couldn't be started", StringComparison.OrdinalIgnoreCase))
            MessageBox.Show("Windows could not start this hotspot. Your Wi-Fi driver may not support the legacy hosted-network feature. Try the Windows hotspot settings button.\n\n" + start.Output, "FlexHotspot", MessageBoxButton.OK, MessageBoxImage.Warning);
        RefreshStatus();
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        var result = RunNetsh("wlan stop hostednetwork");
        if (result.ExitCode != 0) MessageBox.Show(result.Output, "FlexHotspot", MessageBoxButton.OK, MessageBoxImage.Warning);
        RefreshStatus();
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => RefreshStatus();
    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:network-mobilehotspot") { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "FlexHotspot"); }
    }
}