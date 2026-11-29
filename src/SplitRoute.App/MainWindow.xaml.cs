using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using SplitRoute.Core;
using Button = System.Windows.Controls.Button;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using MessageBox = System.Windows.MessageBox;
using WF = System.Windows.Forms;

namespace SplitRoute.App;

public partial class MainWindow : Window
{
    private readonly AppPaths _paths = new();
    private readonly IpcClient _ipc;
    private readonly DispatcherTimer _timer;
    private WF.NotifyIcon? _tray;
    private WF.ToolStripMenuItem? _trayStatus;
    private StatusResponse? _lastStatus;
    private bool _exiting;
    private bool _busy;
    private bool _settingsLoaded;
    private string _panel = "Overview";
    private string _networkMode = "auto";
    private string? _lastProfile;
    private string? _lastSsid;

    public MainWindow()
    {
        InitializeComponent();
        var work = SystemParameters.WorkArea;
        Width = Math.Min(1040, Math.Max(MinWidth, work.Width - 40));
        Height = Math.Min(760, Math.Max(MinHeight, work.Height - 40));

        _ipc = new IpcClient(_paths);
        VersionText.Text = "v1.1.0";
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += async (_, _) => await RefreshStatusAsync();
        StateChanged += (_, _) => MaxButton.Content = WindowState == WindowState.Maximized ? "[]" : "[ ]";
        Loaded += async (_, _) =>
        {
            CreateTray();
            await RefreshStatusAsync();
            _timer.Start();
            _ = CheckForUpdatesAsync(silent: true);
        };
        Closing += OnClosing;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmGetMinMaxInfo)
        {
            var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
            var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            if (monitor != IntPtr.Zero)
            {
                var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
                if (GetMonitorInfo(monitor, ref info))
                {
                    var work = info.rcWork;
                    var full = info.rcMonitor;
                    mmi.ptMaxPosition.x = work.Left - full.Left;
                    mmi.ptMaxPosition.y = work.Top - full.Top;
                    mmi.ptMaxSize.x = work.Right - work.Left;
                    mmi.ptMaxSize.y = work.Bottom - work.Top;
                    Marshal.StructureToPtr(mmi, lParam, true);
                    handled = true;
                }
            }
        }
        return IntPtr.Zero;
    }

    private Brush Res(string key) => (Brush)FindResource(key);

    private void CreateTray()
    {
        try
        {
            _tray = new WF.NotifyIcon
            {
                Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!),
                Text = "SplitRoute",
                Visible = true
            };
            var menu = new WF.ContextMenuStrip();
            _trayStatus = new WF.ToolStripMenuItem("Status: -") { Enabled = false };
            var show = new WF.ToolStripMenuItem("Show", null, (_, _) => ShowFromTray());
            var enable = new WF.ToolStripMenuItem("Enable", null, async (_, _) => await SetEnabledAsync(true));
            var disable = new WF.ToolStripMenuItem("Disable", null, async (_, _) => await SetEnabledAsync(false));
            var log = new WF.ToolStripMenuItem("Open Log", null, (_, _) => OpenLog());
            var data = new WF.ToolStripMenuItem("Open Data Folder", null, (_, _) => OpenData());
            var exit = new WF.ToolStripMenuItem("Exit", null, (_, _) => ExitApp());
            menu.Items.Add(_trayStatus);
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add(show);
            menu.Items.Add(enable);
            menu.Items.Add(disable);
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add(log);
            menu.Items.Add(data);
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add(exit);
            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += (_, _) => ShowFromTray();
        }
        catch { }
    }

    private void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
    }

    private async Task RefreshStatusAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var response = await _ipc.SendAsync("status");
            if (!response.Ok || response.Status == null) throw new InvalidOperationException(response.Error ?? "Service error");
            _lastStatus = response.Status;
            ApplyStatus(response.Status);
            if (_trayStatus != null) _trayStatus.Text = $"Status: {response.Status.State.Status.ToUpperInvariant()} | {response.Status.Routes.Count} route";
            if (_tray != null) _tray.Text = $"SplitRoute - {response.Status.State.Status.ToUpperInvariant()}";
        }
        catch (Exception ex)
        {
            SetOffline(ex.Message);
        }
        finally
        {
            _busy = false;
        }
    }

    private void ApplyStatus(StatusResponse s)
    {
        var status = (s.State.Status ?? "off").ToLowerInvariant();
        var colorKey = status switch
        {
            "active" => "Green",
            "applying" or "waiting" => "Amber",
            "error" => "Red",
            _ => "Muted"
        };
        StatusTitle.Text = status switch
        {
            "active" => "ON",
            "applying" => "SYNC",
            "waiting" => "WAIT",
            "error" => "ERROR",
            _ => "OFF"
        };
        StatusTitle.Foreground = Res(colorKey);
        StatusPill.Background = status == "active" ? Res("Green") : status == "error" ? Res("Red") : Res("Card2");
        StatusPillText.Text = StatusTitle.Text;
        StatusPillText.Foreground = status is "active" or "error" ? Brushes.White : Res("Muted");
        StatusMessage.Text = s.State.Message;
        StatusMessage.Foreground = status is "active" ? Res("Green") : status is "error" ? Res("Red") : Res("Muted");

        var updated = TryDate(s.State.UpdatedUtc)?.ToLocalTime().ToString("HH:mm:ss") ?? "-";
        var heartbeat = TryDate(s.State.HeartbeatUtc);
        var age = heartbeat == null ? "-" : Math.Max(0, (int)(DateTime.Now - heartbeat.Value.ToLocalTime()).TotalSeconds) + " s";
        StatusMeta.Text = $"Routes: {s.Routes.Count}   |   Update: {updated}   |   Watcher: {age}   |   PID: {s.State.WatcherPid?.ToString() ?? "-"}";

        PhysicalText.Text = s.State.Gateway == null
            ? "Physical: no physical gateway (Wi-Fi/LAN down)"
            : $"Physical: {s.State.Adapter}  |  gateway {s.State.Gateway}  |  ifIndex {s.State.IfIndex}";
        VpnText.Text = $"VPN: GlobalProtect {(s.GpUp ? "UP" : "DOWN")}  |  OpenVPN {(s.OvpnUp ? "UP" : "DOWN")}";
        TargetsText.Text = $"Targets: {s.Config.Hosts.Count} host  |  {s.Routes.Count} routes installed";
        var effectiveProfile = s.State.Profile == "campus" ? "Campus / Private LAN" : "Home / Hotspot";
        ProfileText.Text = $"Profile: {effectiveProfile}  ({s.Config.NetworkMode})";
        SsidText.Text = $"SSID: {s.State.Ssid ?? "unknown"}  |  VPN endpoints: {s.Config.VpnEndpointHosts.Count}";
        _networkMode = s.Config.NetworkMode;
        UpdateProfileButtons();

        if (_lastProfile != s.State.Profile || _lastSsid != s.State.Ssid)
        {
            _lastProfile = s.State.Profile;
            _lastSsid = s.State.Ssid;
            if (_tray != null)
            {
                var text = s.State.Profile == "campus"
                    ? $"Campus profile active. SSID: {s.State.Ssid ?? "unknown"}. VPN endpoints use the physical gateway."
                    : $"Home/hotspot profile active. SSID: {s.State.Ssid ?? "unknown"}.";
                _tray.ShowBalloonTip(2500, "SplitRoute", text, WF.ToolTipIcon.Info);
            }
        }

        ApplyRouteFilter();

        ToggleButton.IsEnabled = true;
        if (s.Config.Enabled)
        {
            ToggleButton.Content = "Disable Bypass";
            ToggleButton.Background = Res("Red");
        }
        else
        {
            ToggleButton.Content = "Enable Bypass";
            ToggleButton.Background = Res("Green");
        }

        ServiceText.Text = $"Service: ACTIVE  |  endpoint 127.0.0.1:{IpcDefaults.Port}";
        ServiceText.Foreground = Res("Green");
        ServiceDetail.Text = $"Data: {s.DataDir}   |   v{s.ServiceVersion}";

        if (!_settingsLoaded)
        {
            LoadSettings(s.Config);
            _settingsLoaded = true;
        }
    }

    private void SetOffline(string error)
    {
        _lastStatus = null;
        StatusTitle.Text = "OFFLINE";
        StatusTitle.Foreground = Res("Red");
        StatusMessage.Text = "SplitRoute service is not running.";
        StatusMessage.Foreground = Res("Amber");
        StatusMeta.Text = error;
        StatusPill.Background = Res("Red");
        StatusPillText.Text = "OFFLINE";
        StatusPillText.Foreground = Brushes.White;
        PhysicalText.Text = "Physical: -";
        VpnText.Text = "VPN: -";
        TargetsText.Text = "Targets: -";
        RoutesGrid.ItemsSource = null;
        RoutesInfo.Text = "Service offline";
        ToggleButton.IsEnabled = false;
        ServiceText.Text = "Service is not running. Run Setup.exe from the app folder as Administrator, then reopen the app.";
        ServiceText.Foreground = Res("Amber");
        ServiceDetail.Text = _paths.DataDir;
        if (_trayStatus != null) _trayStatus.Text = "Status: service offline";
        if (_tray != null) _tray.Text = "SplitRoute - offline";
    }

    private void LoadSettings(AppConfig c)
    {
        HostsBox.Text = string.Join(Environment.NewLine, c.Hosts);
        ExtraIpsBox.Text = string.Join(Environment.NewLine, c.ExtraIPs);
        SsidPatternsBox.Text = string.Join(Environment.NewLine, c.CampusSsidPatterns);
        VpnEndpointsBox.Text = string.Join(Environment.NewLine, c.VpnEndpointHosts);
        PollBox.Text = c.PollIntervalMs.ToString();
        DnsBox.Text = c.DnsRefreshSeconds.ToString();
        DebounceBox.Text = c.DebounceChecks.ToString();
        MetricBox.Text = c.RouteMetric.ToString();
        _networkMode = c.NetworkMode;
        UpdateProfileButtons();
    }

    private void UpdateProfileButtons()
    {
        if (ProfileAutoButton == null) return;
        foreach (var (button, mode) in new[] { (ProfileAutoButton, "auto"), (ProfileHomeButton, "home"), (ProfileCampusButton, "campus") })
        {
            button.Background = _networkMode == mode ? Res("Green") : Res("Card2");
            button.Foreground = _networkMode == mode ? Brushes.White : Res("Text");
        }
    }

    private async void ProfileButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string mode || _lastStatus == null) return;
        if (mode == _networkMode) return;
        try
        {
            var cfg = JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(_lastStatus.Config, JsonDefaults.Options), JsonDefaults.Options);
            if (cfg == null) return;
            cfg.NetworkMode = mode;
            var response = await _ipc.SendAsync("setconfig", cfg);
            if (!response.Ok) throw new InvalidOperationException(response.Error ?? "Failed");
            _networkMode = mode;
            UpdateProfileButtons();
            StatusMessage.Text = "Network profile updated...";
            StatusMessage.Foreground = Res("Amber");
            await RefreshStatusAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "SplitRoute", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task SetEnabledAsync(bool enabled)
    {
        try
        {
            var response = await _ipc.SendAsync(enabled ? "enable" : "disable");
            if (!response.Ok) throw new InvalidOperationException(response.Error ?? "Failed");
            if (response.Status != null) ApplyStatus(response.Status);
            await RefreshStatusAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "SplitRoute", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void Toggle_Click(object sender, RoutedEventArgs e)
    {
        var enable = _lastStatus == null || !_lastStatus.Config.Enabled;
        await SetEnabledAsync(enable);
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var response = await _ipc.SendAsync("refresh");
            if (!response.Ok) throw new InvalidOperationException(response.Error ?? "Failed");
            StatusMessage.Text = "Refresh requested...";
            StatusMessage.Foreground = Res("Amber");
            await Task.Delay(400);
            await RefreshStatusAsync();
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "SplitRoute", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private async void Preflight_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var response = await _ipc.SendAsync("preflight", timeoutMs: 20000);
            if (!response.Ok) throw new InvalidOperationException(response.Error ?? "Preflight failed");
            MessageBox.Show(response.Message ?? "No preflight data.", "Campus Preflight", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Campus Preflight", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        var current = _lastStatus?.Config;
        if (current == null) { SettingsStatus.Text = "Service offline."; return; }
        if (!int.TryParse(PollBox.Text, out var poll) || !int.TryParse(DnsBox.Text, out var dns) ||
            !int.TryParse(DebounceBox.Text, out var debounce) || !int.TryParse(MetricBox.Text, out var metric))
        {
            SettingsStatus.Text = "Invalid number.";
            return;
        }
        var extraLines = ExtraIpsBox.Text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        var invalidIps = extraLines.Where(x => !System.Net.IPAddress.TryParse(x, out var addr) || addr.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork).ToList();
        if (invalidIps.Count > 0)
        {
            SettingsStatus.Text = "Invalid IPv4: " + string.Join(", ", invalidIps);
            return;
        }

        var cfg = new AppConfig
        {
            Enabled = current.Enabled,
            Hosts = HostsBox.Text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToList(),
            ExtraIPs = extraLines.Distinct().ToList(),
            PollIntervalMs = poll,
            DnsRefreshSeconds = dns,
            DebounceChecks = debounce,
            RouteMetric = metric,
            IncludeIPv6 = current.IncludeIPv6,
            NetworkMode = _networkMode,
            CampusAutoDetect = current.CampusAutoDetect,
            CampusSsidPatterns = SsidPatternsBox.Text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList(),
            VpnEndpointHosts = VpnEndpointsBox.Text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList()
        };
        try
        {
            var response = await _ipc.SendAsync("setconfig", cfg);
            if (!response.Ok) throw new InvalidOperationException(response.Error ?? "Failed");
            SettingsStatus.Text = "Saved. Service will refresh.";
            _settingsLoaded = false;
            await RefreshStatusAsync();
        }
        catch (Exception ex) { SettingsStatus.Text = ex.Message; }
    }

    private void ApplyRouteFilter()
    {
        if (RoutesInfo == null) return;
        if (_lastStatus == null)
        {
            RoutesGrid.ItemsSource = null;
            RoutesInfo.Text = "Service offline";
            return;
        }
        var query = RoutesFilterBox.Text.Trim();
        var routes = _lastStatus.Routes.AsEnumerable();
        if (query.Length > 0)
        {
            routes = routes.Where(r =>
                r.Ip.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.Host.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.Gateway.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.Adapter.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.Status.Contains(query, StringComparison.OrdinalIgnoreCase));
        }
        var list = routes.ToList();
        RoutesGrid.ItemsSource = list;
        RoutesInfo.Text = query.Length == 0
            ? $"{list.Count} routes for {_lastStatus.State.Ips.Count} IP"
            : $"{list.Count} of {_lastStatus.Routes.Count} route (filter: {query})";
    }

    private void RoutesFilterBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => ApplyRouteFilter();

    private async void CheckForUpdates_Click(object sender, RoutedEventArgs e) => await CheckForUpdatesAsync(silent: false);

    private async Task CheckForUpdatesAsync(bool silent)
    {
        try
        {
            var update = await UpdateChecker.CheckAsync();
            if (update == null)
            {
                if (!silent) MessageBox.Show("SplitRoute is up to date.", "Updates", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (silent)
            {
                _tray?.ShowBalloonTip(3000, "SplitRoute update", $"Version {update.Version} is available. Open Settings to update.", WF.ToolTipIcon.Info);
                return;
            }
            var result = MessageBox.Show($"SplitRoute {update.Version} is available. Download and install now?\n\nWindows will ask for administrator approval once.",
                "SplitRoute update", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (result == MessageBoxResult.Yes) UpdateChecker.Apply(update);
        }
        catch (Exception ex)
        {
            if (!silent) MessageBox.Show("Update check failed: " + ex.Message, "Updates", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void Diagnostics_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var response = await _ipc.SendAsync("selftest", timeoutMs: 12000);
            if (!response.Ok) throw new InvalidOperationException(response.Error ?? "Diagnostics failed");
            MessageBox.Show(response.Message ?? "Self-test route OK.", "Diagnostics", MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshStatusAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Diagnostics", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ExportConfig_Click(object sender, RoutedEventArgs e)
    {
        if (_lastStatus == null) { SettingsStatus.Text = "Service offline."; return; }
        var dialog = new SaveFileDialog
        {
            Title = "Export config",
            Filter = "JSON config (*.json)|*.json",
            FileName = "route-bypass-config.json"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(_lastStatus.Config, JsonDefaults.Options));
            SettingsStatus.Text = "Config exported: " + dialog.FileName;
        }
        catch (Exception ex) { SettingsStatus.Text = ex.Message; }
    }

    private async void ImportConfig_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Import config",
            Filter = "JSON config (*.json)|*.json|All files (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(dialog.FileName), JsonDefaults.Options);
            if (cfg == null) throw new InvalidOperationException("Invalid config.");
            var response = await _ipc.SendAsync("setconfig", cfg);
            if (!response.Ok) throw new InvalidOperationException(response.Error ?? "Import failed");
            _settingsLoaded = false;
            SettingsStatus.Text = "Config imported: " + Path.GetFileName(dialog.FileName);
            await RefreshStatusAsync();
        }
        catch (Exception ex) { SettingsStatus.Text = ex.Message; }
    }

    private async void RefreshLogs_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var response = await _ipc.SendAsync("logs");
            if (!response.Ok) throw new InvalidOperationException(response.Error ?? "Failed");
            LogBox.Text = string.Join(Environment.NewLine, response.Logs ?? Array.Empty<string>());
            LogBox.ScrollToEnd();
            LogStatus.Text = $"{response.Logs?.Length ?? 0} baris terakhir";
        }
        catch (Exception ex) { LogBox.Text = ex.Message; }
    }

    private void OpenLog()
    {
        try
        {
            if (!File.Exists(_paths.LogPath)) { MessageBox.Show("Log file not found.", "SplitRoute", MessageBoxButton.OK, MessageBoxImage.Information); return; }
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{_paths.LogPath}\"") { UseShellExecute = true });
        }
        catch { }
    }

    private void OpenData()
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_paths.DataDir}\"") { UseShellExecute = true }); } catch { }
    }

    private void OpenLog_Click(object sender, RoutedEventArgs e) => OpenLog();
    private void OpenData_Click(object sender, RoutedEventArgs e) => OpenData();

    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string tag) return;
        _panel = tag;
        OverviewPanel.Visibility = tag == "Overview" ? Visibility.Visible : Visibility.Collapsed;
        RoutesPanel.Visibility = tag == "Routes" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = tag == "Settings" ? Visibility.Visible : Visibility.Collapsed;
        LogsPanel.Visibility = tag == "Logs" ? Visibility.Visible : Visibility.Collapsed;

        foreach (var (button, name) in new[] { (NavOverview, "Overview"), (NavRoutes, "Routes"), (NavSettings, "Settings"), (NavLogs, "Logs") })
        {
            button.Background = name == tag ? Res("Card2") : Brushes.Transparent;
            button.Foreground = name == tag ? Res("Green") : Res("Muted");
        }
        if (tag == "Logs") RefreshLogs_Click(sender, e);
        if (tag == "Settings" && _lastStatus != null) LoadSettings(_lastStatus.Config);
        if (tag == "Routes") ApplyRouteFilter();
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) ToggleMaximize();
        else if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        MaxButton.Content = WindowState == WindowState.Maximized ? "[]" : "[ ]";
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_exiting) return;
        e.Cancel = true;
        Hide();
        _tray?.ShowBalloonTip(1800, "SplitRoute", "Still running in the tray. Double-click to open.", WF.ToolTipIcon.Info);
    }

    private void ExitApp()
    {
        _exiting = true;
        _timer.Stop();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        System.Windows.Application.Current.Shutdown();
    }

    private const int WmGetMinMaxInfo = 0x0024;
    private const int MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int x; public int y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left; public int Top; public int Right; public int Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint ptReserved;
        public NativePoint ptMaxSize;
        public NativePoint ptMaxPosition;
        public NativePoint ptMinTrackSize;
        public NativePoint ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public NativeRect rcMonitor;
        public NativeRect rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

    private static DateTime? TryDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return DateTime.TryParse(value, null, System.Globalization.DateTimeStyles.RoundtripKind, out var dt) ? dt : null;
    }
}

