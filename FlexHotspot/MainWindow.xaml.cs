using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace FlexHotspot;

public partial class MainWindow : Window
{
    private static readonly HttpClient InternetClient = new() { Timeout = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    private bool _supported;
    private bool _checkingUpdates;
    private bool _installingUpdate;
    private bool _connectionRefreshRunning;
    private AppRelease? _availableUpdate;

    private string? _lastWifiProfile;
    private string? _lastWifiInterface;
    private string? _lastAdapterId;
    private long _lastReceivedBytes;
    private long _lastSentBytes;
    private DateTime _lastRateSample = DateTime.MinValue;
    private DateTime _lastInternetProbe = DateTime.MinValue;
    private DateTime _lastReconnectAttempt = DateTime.MinValue;
    private bool _internetReachable;
    private long? _lastLatencyMs;

    public MainWindow()
    {
        InitializeComponent();

        _refreshTimer.Tick += async (_, _) => await RefreshConnectionStatusAsync(forceInternetProbe: false);
        Loaded += async (_, _) =>
        {
            CheckSupport();
            RefreshStatus();
            await RefreshConnectionStatusAsync(forceInternetProbe: true);
            _refreshTimer.Start();
            await CheckForUpdatesAsync();
        };
        Closed += (_, _) => _refreshTimer.Stop();
    }

    private static (int ExitCode, string Output) RunNetsh(string arguments)
    {
        try
        {
            var start = new ProcessStartInfo
            {
                FileName = "netsh.exe",
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var process = Process.Start(start);
            if (process is null)
                return (-1, "Could not start netsh.");

            Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
            Task<string> errorTask = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(10000))
            {
                process.Kill(entireProcessTree: true);
                return (-1, "The Windows network command timed out.");
            }

            return (process.ExitCode,
                outputTask.GetAwaiter().GetResult() + Environment.NewLine +
                errorTask.GetAwaiter().GetResult());
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    private static string ReadNetshField(string output, string field)
    {
        var match = Regex.Match(
            output,
            @"^\s*" + Regex.Escape(field) + @"\s*:\s*(.*?)\s*$",
            RegexOptions.Multiline | RegexOptions.IgnoreCase);

        return match.Success ? match.Groups[1].Value.Trim() : string.Empty;
    }

    private void CheckSupport()
    {
        var result = RunNetsh("wlan show drivers");
        _supported = result.ExitCode == 0 &&
            Regex.IsMatch(result.Output, @"Hosted network supported\s*:\s*Yes", RegexOptions.IgnoreCase);

        AdapterState.Text = _supported
            ? "This adapter reports support for the older Windows Hosted Network feature."
            : "This adapter does not report legacy Hosted Network support. Windows Mobile Hotspot may still work.";

        StartButton.IsEnabled = _supported;
    }

    private static bool HasDefaultGateway(NetworkInterface adapter)
    {
        try
        {
            return adapter.GetIPProperties().GatewayAddresses.Any(gateway =>
                gateway.Address.AddressFamily == AddressFamily.InterNetwork &&
                !IPAddress.IsLoopback(gateway.Address) &&
                !gateway.Address.Equals(IPAddress.Any));
        }
        catch
        {
            return false;
        }
    }

    private static string GetIpv4Address(NetworkInterface? adapter)
    {
        if (adapter is null)
            return "—";

        try
        {
            return adapter.GetIPProperties().UnicastAddresses
                .FirstOrDefault(address =>
                    address.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.IsLoopback(address.Address) &&
                    !address.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                ?.Address.ToString() ?? "Not assigned";
        }
        catch
        {
            return "Unavailable";
        }
    }

    private static string FormatLinkSpeed(long bitsPerSecond)
    {
        if (bitsPerSecond <= 0)
            return "Unavailable";

        double mbps = bitsPerSecond / 1_000_000d;
        return mbps >= 1000
            ? (mbps / 1000d).ToString("0.##") + " Gbps"
            : mbps.ToString("0") + " Mbps";
    }

    private static string FormatTrafficRate(double megabitsPerSecond) =>
        megabitsPerSecond < 0.01 ? "0.00 Mbps" : megabitsPerSecond.ToString("0.00") + " Mbps";

    private async Task ProbeInternetAsync(bool force)
    {
        if (!force && DateTime.Now - _lastInternetProbe < TimeSpan.FromSeconds(12))
            return;

        _lastInternetProbe = DateTime.Now;
        _internetReachable = false;
        _lastLatencyMs = null;

        try
        {
            using var ping = new Ping();
            PingReply reply = await ping.SendPingAsync(IPAddress.Parse("1.1.1.1"), 1200);
            if (reply.Status == IPStatus.Success)
            {
                _lastLatencyMs = reply.RoundtripTime;
                _internetReachable = true;
            }
        }
        catch
        {
            // Some networks block ICMP. The HTTPS check below is the other signal.
        }

        try
        {
            using var response = await InternetClient.GetAsync(
                "https://www.msftconnecttest.com/connecttest.txt",
                HttpCompletionOption.ResponseContentRead);
            string responseText = (await response.Content.ReadAsStringAsync()).Trim();

            if (response.IsSuccessStatusCode &&
                responseText.Equals("Microsoft Connect Test", StringComparison.OrdinalIgnoreCase))
            {
                _internetReachable = true;
            }
        }
        catch
        {
            // A failed probe can mean no internet, a captive portal, or a blocked test endpoint.
        }
    }

    private async Task RefreshConnectionStatusAsync(bool forceInternetProbe)
    {
        if (_connectionRefreshRunning)
            return;

        _connectionRefreshRunning = true;
        RefreshConnectionButton.IsEnabled = false;

        try
        {
            var wlanResult = await Task.Run(() => RunNetsh("wlan show interfaces"));
            string wlanOutput = wlanResult.Output;
            string wifiInterfaceName = ReadNetshField(wlanOutput, "Name");
            string wifiState = ReadNetshField(wlanOutput, "State");
            string ssid = ReadNetshField(wlanOutput, "SSID");
            string profile = ReadNetshField(wlanOutput, "Profile");
            string signalText = ReadNetshField(wlanOutput, "Signal");
            string receiveRate = ReadNetshField(wlanOutput, "Receive rate (Mbps)");
            string transmitRate = ReadNetshField(wlanOutput, "Transmit rate (Mbps)");
            string channel = ReadNetshField(wlanOutput, "Channel");

            bool wifiConnected = wifiState.Equals("connected", StringComparison.OrdinalIgnoreCase);
            int? signal = null;
            var signalMatch = Regex.Match(signalText, @"(\d{1,3})");
            if (signalMatch.Success && int.TryParse(signalMatch.Groups[1].Value, out int parsedSignal))
                signal = Math.Clamp(parsedSignal, 0, 100);

            NetworkInterface[] adapters = NetworkInterface.GetAllNetworkInterfaces();
            NetworkInterface? wifiAdapter = wifiConnected && !string.IsNullOrWhiteSpace(wifiInterfaceName)
                ? adapters.FirstOrDefault(adapter =>
                    adapter.Name.Equals(wifiInterfaceName, StringComparison.OrdinalIgnoreCase) &&
                    adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                : null;

            NetworkInterface? activeAdapter = wifiAdapter;
            if (activeAdapter is null)
            {
                var candidates = adapters
                    .Where(adapter =>
                        adapter.OperationalStatus == OperationalStatus.Up &&
                        (adapter.NetworkInterfaceType == NetworkInterfaceType.Ethernet ||
                         adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211))
                    .ToArray();

                activeAdapter = candidates.FirstOrDefault(HasDefaultGateway)
                    ?? candidates.FirstOrDefault(adapter =>
                        wifiConnected && adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                    ?? candidates.FirstOrDefault(adapter => adapter.NetworkInterfaceType == NetworkInterfaceType.Ethernet);
            }

            if (wifiConnected)
            {
                _lastWifiProfile = string.IsNullOrWhiteSpace(profile) ? ssid : profile;
                _lastWifiInterface = wifiInterfaceName;
            }

            if (!wifiConnected && AutoReconnectCheckBox.IsChecked == true)
                await TryReconnectWifiAsync();

            if (activeAdapter is not null)
            {
                try
                {
                    var statistics = activeAdapter.GetIPStatistics();
                    DateTime now = DateTime.Now;

                    if (_lastAdapterId == activeAdapter.Id && _lastRateSample != DateTime.MinValue)
                    {
                        double seconds = Math.Max(0.1, (now - _lastRateSample).TotalSeconds);
                        double downloadMbps = Math.Max(0, statistics.BytesReceived - _lastReceivedBytes) * 8d / seconds / 1_000_000d;
                        double uploadMbps = Math.Max(0, statistics.BytesSent - _lastSentBytes) * 8d / seconds / 1_000_000d;
                        DownloadValue.Text = FormatTrafficRate(downloadMbps);
                        UploadValue.Text = FormatTrafficRate(uploadMbps);
                    }
                    else
                    {
                        DownloadValue.Text = "Measuring…";
                        UploadValue.Text = "Measuring…";
                    }

                    _lastReceivedBytes = statistics.BytesReceived;
                    _lastSentBytes = statistics.BytesSent;
                    _lastRateSample = now;
                    _lastAdapterId = activeAdapter.Id;
                }
                catch
                {
                    DownloadValue.Text = "Unavailable";
                    UploadValue.Text = "Unavailable";
                }
            }
            else
            {
                DownloadValue.Text = "—";
                UploadValue.Text = "—";
                _lastAdapterId = null;
                _lastRateSample = DateTime.MinValue;
            }

            if (activeAdapter is not null)
                await ProbeInternetAsync(forceInternetProbe);
            else
            {
                _internetReachable = false;
                _lastLatencyMs = null;
            }

            bool hasConnection = activeAdapter is not null;
            bool isWifi = wifiConnected && activeAdapter?.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;

            ConnectionName.Text = isWifi
                ? ssid
                : activeAdapter?.NetworkInterfaceType == NetworkInterfaceType.Ethernet
                    ? "Ethernet connection"
                    : hasConnection ? activeAdapter!.Name : "No active connection";

            ConnectionSummary.Text = !hasConnection
                ? "Windows does not currently report an active Wi-Fi or Ethernet connection."
                : _internetReachable
                    ? (isWifi ? "Wi-Fi connected" : "Wired network connected") + " • Internet reachable"
                    : (isWifi ? "Wi-Fi connected" : "Network connected") + " • Internet test did not succeed";

            SignalValue.Text = isWifi
                ? signal.HasValue ? signal.Value + "%" : "Unavailable"
                : activeAdapter?.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? "Wired" : "—";
            SignalBar.Value = isWifi && signal.HasValue ? signal.Value : 0;
            LatencyValue.Text = _lastLatencyMs.HasValue ? _lastLatencyMs.Value + " ms" : "—";
            AdapterValue.Text = activeAdapter is null
                ? "No adapter"
                : activeAdapter.Name + Environment.NewLine + activeAdapter.Description;

            LinkValue.Text = isWifi && (!string.IsNullOrWhiteSpace(receiveRate) || !string.IsNullOrWhiteSpace(transmitRate))
                ? $"Receive {receiveRate} / Send {transmitRate} Mbps"
                : activeAdapter is null ? "—" : FormatLinkSpeed(activeAdapter.Speed);

            ChannelValue.Text = isWifi
                ? string.IsNullOrWhiteSpace(channel) ? "Unavailable" : channel
                : activeAdapter?.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? "Ethernet" : "—";
            Ipv4Value.Text = GetIpv4Address(activeAdapter);

            string health;
            Color healthColor;
            if (!hasConnection)
            {
                health = "No connection";
                healthColor = Color.FromRgb(225, 107, 101);
            }
            else if (!_internetReachable)
            {
                health = "Connected · internet not verified";
                healthColor = Color.FromRgb(220, 170, 75);
            }
            else if (isWifi && signal.HasValue && signal.Value < 35)
            {
                health = "Weak Wi-Fi signal";
                healthColor = Color.FromRgb(225, 107, 101);
            }
            else if (_lastLatencyMs.HasValue && _lastLatencyMs.Value > 180)
            {
                health = "High latency";
                healthColor = Color.FromRgb(220, 170, 75);
            }
            else if ((isWifi && signal.HasValue && signal.Value < 70) ||
                     (_lastLatencyMs.HasValue && _lastLatencyMs.Value > 100))
            {
                health = "Connected · could be steadier";
                healthColor = Color.FromRgb(220, 170, 75);
            }
            else
            {
                health = "Connection healthy";
                healthColor = Color.FromRgb(85, 201, 138);
            }

            HealthStatus.Text = health;
            StatusText.Text = health;
            var brush = new SolidColorBrush(healthColor);
            StatusDot.Fill = brush;
            HealthStatus.Foreground = brush;
            LastCheckedText.Text = "Updated " + DateTime.Now.ToString("h:mm:ss tt");
            RecoveryStatusText.Text = AutoReconnectCheckBox.IsChecked == true
                ? _lastReconnectAttempt == DateTime.MinValue
                    ? "Automatic recovery is enabled while this app is running."
                    : "Last reconnect attempt: " + _lastReconnectAttempt.ToString("h:mm:ss tt")
                : "Automatic reconnect is turned off.";
        }
        catch (Exception ex)
        {
            HealthStatus.Text = "Could not read connection";
            HealthStatus.Foreground = new SolidColorBrush(Color.FromRgb(220, 170, 75));
            ConnectionSummary.Text = ex.Message;
            StatusText.Text = "Connection check failed";
            StatusDot.Fill = new SolidColorBrush(Color.FromRgb(220, 170, 75));
        }
        finally
        {
            _connectionRefreshRunning = false;
            RefreshConnectionButton.IsEnabled = true;
        }
    }

    private async Task TryReconnectWifiAsync()
    {
        if (string.IsNullOrWhiteSpace(_lastWifiProfile) ||
            string.IsNullOrWhiteSpace(_lastWifiInterface) ||
            _lastWifiProfile.Contains('"') ||
            _lastWifiInterface.Contains('"') ||
            DateTime.Now - _lastReconnectAttempt < TimeSpan.FromSeconds(45))
        {
            return;
        }

        _lastReconnectAttempt = DateTime.Now;
        RecoveryStatusText.Text = "Wi-Fi is disconnected. Asking Windows to reconnect to " + _lastWifiProfile + "…";

        string arguments = $"wlan connect name=\"{_lastWifiProfile}\" interface=\"{_lastWifiInterface}\"";
        await Task.Run(() => RunNetsh(arguments));
    }

    private void RefreshStatus()
    {
        var result = RunNetsh("wlan show hostednetwork");
        string output = result.Output;
        bool started = Regex.IsMatch(output, @"Status\s*:\s*Started", RegexOptions.IgnoreCase);

        HotspotState.Text = started ? "ON" : "OFF";
        StartButton.IsEnabled = !started && _supported;
        StopButton.IsEnabled = started;

        var clients = output.Split('\n')
            .Select(line => line.Trim())
            .Where(line => Regex.IsMatch(line, @"^(?:[0-9A-F]{2}[:-]){5}[0-9A-F]{2}\s+", RegexOptions.IgnoreCase))
            .ToArray();

        DeviceCount.Text = clients.Length.ToString();
        ClientsBox.Text = clients.Length > 0
            ? string.Join(Environment.NewLine, clients)
            : "No connected client information reported.";
    }

    private async Task CheckForUpdatesAsync()
    {
        if (_checkingUpdates || _installingUpdate)
            return;

        _checkingUpdates = true;
        UpdateButton.IsEnabled = false;
        UpdateButton.Content = "Checking…";
        UpdateStatusText.Text = "Checking GitHub Releases…";

        try
        {
            Version current = UpdateService.GetCurrentVersion();
            AppRelease? latest = await UpdateService.CheckForLatestReleaseAsync();

            if (latest is null)
            {
                _availableUpdate = null;
                UpdateStatusText.Text = $"Version {current} · No published release yet.";
                UpdateButton.Content = "Check for updates";
                return;
            }

            if (latest.Version <= current)
            {
                _availableUpdate = null;
                UpdateStatusText.Text = $"You're up to date · version {current}.";
                UpdateButton.Content = "Check again";
                return;
            }

            _availableUpdate = latest;
            UpdateStatusText.Text = $"Update available · {current} → {latest.Version}.";
            UpdateButton.Content = "Download & update";
        }
        catch (Exception ex)
        {
            _availableUpdate = null;
            UpdateStatusText.Text = "Could not check for updates. Check your internet connection.";
            UpdateButton.Content = "Try again";
            Debug.WriteLine("FlexHotspot update check failed: " + ex);
        }
        finally
        {
            _checkingUpdates = false;
            if (!_installingUpdate)
                UpdateButton.IsEnabled = true;
        }
    }

    private async void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is null)
        {
            await CheckForUpdatesAsync();
            if (_availableUpdate is null)
                return;
        }

        AppRelease release = _availableUpdate;
        var answer = MessageBox.Show(
            $"Download FlexHotspot {release.Version} and restart the app to install it?",
            "FlexHotspot update",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes)
            return;

        _installingUpdate = true;
        UpdateButton.IsEnabled = false;
        UpdateButton.Content = "Downloading…";
        UpdateStatusText.Text = $"Downloading version {release.Version}…";

        try
        {
            await UpdateService.DownloadAndLaunchUpdaterAsync(release, Environment.ProcessId);
            UpdateStatusText.Text = "Update downloaded. Restarting FlexHotspot…";
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            _installingUpdate = false;
            UpdateButton.IsEnabled = true;
            UpdateButton.Content = "Try update again";
            UpdateStatusText.Text = "The update could not be installed. You can download it from GitHub Releases.";
            MessageBox.Show(
                "FlexHotspot could not install the update. Your current version has not been intentionally removed.\n\n" + ex.Message,
                "FlexHotspot updater",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void StartButton_Click(object sender, RoutedEventArgs e)
    {
        string ssid = SsidBox.Text.Trim();
        string password = PasswordBox.Password;

        if (ssid.Length is < 1 or > 32)
        {
            MessageBox.Show("The network name must be between 1 and 32 characters.", "FlexHotspot",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (password.Length is < 8 or > 63)
        {
            MessageBox.Show("The password must be between 8 and 63 characters.", "FlexHotspot",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (ssid.Contains('"') || password.Contains('"'))
        {
            MessageBox.Show("Please remove quotation marks from the network name and password.", "FlexHotspot",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var configure = RunNetsh($"wlan set hostednetwork mode=allow ssid=\"{ssid}\" key=\"{password}\" keyUsage=persistent");
        if (configure.ExitCode != 0 ||
            configure.Output.Contains("The hosted network couldn't be started", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show("Windows could not configure the hosted network.\n\n" + configure.Output,
                "FlexHotspot", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var start = RunNetsh("wlan start hostednetwork");
        if (start.ExitCode != 0 ||
            start.Output.Contains("couldn't be started", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(
                "Windows could not start this hotspot. Your Wi-Fi driver may not support the legacy hosted-network feature. Try the Windows hotspot settings button.\n\n" +
                start.Output,
                "FlexHotspot", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        RefreshStatus();
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        var result = RunNetsh("wlan stop hostednetwork");
        if (result.ExitCode != 0)
            MessageBox.Show(result.Output, "FlexHotspot", MessageBoxButton.OK, MessageBoxImage.Warning);

        RefreshStatus();
    }

    private async void RefreshConnectionButton_Click(object sender, RoutedEventArgs e) =>
        await RefreshConnectionStatusAsync(forceInternetProbe: true);

    private async void DiagnosticsButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshConnectionStatusAsync(forceInternetProbe: true);
        string report =
            $"FlexHotspot connection diagnostics\r\n" +
            $"Time: {DateTime.Now}\r\n" +
            $"Status: {HealthStatus.Text}\r\n" +
            $"Network: {ConnectionName.Text}\r\n" +
            $"Details: {ConnectionSummary.Text}\r\n" +
            $"Wi-Fi signal: {SignalValue.Text}\r\n" +
            $"Latency: {LatencyValue.Text}\r\n" +
            $"Download: {DownloadValue.Text}\r\n" +
            $"Upload: {UploadValue.Text}\r\n" +
            $"Adapter: {AdapterValue.Text}\r\n" +
            $"Link speed: {LinkValue.Text}\r\n" +
            $"Channel: {ChannelValue.Text}\r\n" +
            $"IPv4: {Ipv4Value.Text}\r\n" +
            $"Automatic reconnect: {AutoReconnectCheckBox.IsChecked == true}";
        Clipboard.SetText(report);
        MessageBox.Show("Connection diagnostics copied to your clipboard.", "FlexHotspot",
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void NetworkSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:network-status") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "FlexHotspot");
        }
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => RefreshStatus();

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:network-mobilehotspot") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "FlexHotspot");
        }
    }
}