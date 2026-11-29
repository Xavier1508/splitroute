using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;

namespace SplitRoute.Core;

public sealed class RouteEngine
{
    private readonly AppPaths _paths;
    private readonly ConfigStore _config;
    private readonly StateStore _stateStore;
    private readonly FileLogger _log;
    private readonly NetworkInfo _net = new();
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private readonly object _stateGate = new();

    private AppState _state;
    private string? _lastGwKey;
    private bool _forceApply = true;
    private int _pendingCount;
    private List<string> _lastDesired = new();
    private DateTime _lastDns = DateTime.MinValue;
    private DateTime _lastSave = DateTime.MinValue;
    private int _waitCount;
    private DateTime _lastMissingCheck = DateTime.MinValue;
    private DateTime _lastSsidCheck = DateTime.MinValue;
    private string _profile = "home";

    public RouteEngine(AppPaths paths)
    {
        _paths = paths;
        _config = new ConfigStore(paths);
        _stateStore = new StateStore(paths);
        _log = new FileLogger(paths);
        _state = _stateStore.Load();
        _lastDesired = _state.Ips.Select(x => x.Ip).Where(x => x.Length > 0).ToList();
        _state.WatcherPid = Environment.ProcessId;
        _state.HeartbeatUtc = DateTime.UtcNow.ToString("o");
        _state.Enabled = _config.Load().Enabled;
        _profile = string.IsNullOrWhiteSpace(_state.Profile) ? "home" : _state.Profile;
    }

    public AppPaths Paths => _paths;
    public FileLogger Log => _log;

    public AppConfig GetConfig() => _config.Load();

    public StatusResponse GetStatus()
    {
        var cfg = _config.Load();
        AppState snapshot;
        lock (_stateGate)
        {
            snapshot = CloneState(_state);
        }

        var routes = new List<RouteInfo>();
        try
        {
            var rows = NativeRoutes.GetForwardRows();
            var hostMap = NativeRoutes.HostRouteMap(rows);
            foreach (var item in snapshot.Ips)
            {
                var row = hostMap.TryGetValue(item.Ip, out var found) ? found : null;
                var adapter = row != null ? _net.GetAdapter(row.IfIndex) : null;
                routes.Add(new RouteInfo
                {
                    Ip = item.Ip,
                    Host = item.Host,
                    Gateway = row?.NextHop ?? "MISSING",
                    IfIndex = row?.IfIndex ?? 0,
                    Metric = row?.Metric ?? 0,
                    Adapter = adapter?.Name ?? "",
                    Status = row == null ? "MISSING" : "OK"
                });
            }
        }
        catch (Exception ex)
        {
            _log.Warn("Status route read failed: " + ex.Message);
        }

        var (gp, ovpn) = _net.GetVpnSummary();
        return new StatusResponse
        {
            ServiceVersion = "1.1.0",
            ServiceRunning = true,
            DataDir = _paths.DataDir,
            State = snapshot,
            Config = cfg,
            Routes = routes,
            GpUp = gp,
            OvpnUp = ovpn
        };
    }

    public void SetEnabled(bool enabled)
    {
        var cfg = _config.Load();
        cfg.Enabled = enabled;
        _config.Save(cfg);
        _lastDns = DateTime.MinValue;
        _lastSsidCheck = DateTime.MinValue;
        _lastGwKey = null;
        _forceApply = true;
        _pendingCount = 0;
        _log.Info(enabled ? "Config enabled" : "Config disabled");
    }

    public void SaveConfig(AppConfig incoming)
    {
        var current = _config.Load();
        incoming.Enabled = current.Enabled;
        incoming.Normalize();
        _config.Save(incoming);
        _lastDns = DateTime.MinValue;
        _lastSsidCheck = DateTime.MinValue;
        _forceApply = true;
        _pendingCount = 0;
        _log.Info($"Config saved ({incoming.Hosts.Count} hosts, poll={incoming.PollIntervalMs}ms)");
    }

    public void RequestRefresh()
    {
        _lastDns = DateTime.MinValue;
        _lastSsidCheck = DateTime.MinValue;
        _lastGwKey = null;
        _forceApply = true;
        _pendingCount = 0;
        _log.Info("Refresh requested");
    }

    public string[] GetLogs(int lines) => _log.Tail(lines);

    public async Task<(bool Ok, string Message)> SelfTestAsync()
    {
        var gw = _net.GetGateway();
        if (gw == null) return (false, "No physical gateway");
        var ip = "203.0.113.254";
        try
        {
            var map = NativeRoutes.HostRouteMap(NativeRoutes.GetForwardRows());
            if (map.TryGetValue(ip, out var old)) NativeRoutes.DeleteRoute(old);
            var rc = NativeRoutes.AddHostRoute(ip, gw.Gateway, gw.IfIndex, gw.Metric + 5);
            await Task.Delay(120);
            var check = NativeRoutes.HostRouteMap(NativeRoutes.GetForwardRows()).GetValueOrDefault(ip);
            var ok = check != null && check.NextHop == gw.Gateway && check.IfIndex == gw.IfIndex;
            if (check != null) NativeRoutes.DeleteRoute(check);
            _log.Info(ok
                ? $"SELFTEST OK: add/verify/delete {ip} via {gw.Gateway} if {gw.IfIndex}"
                : $"SELFTEST FAILED: rc={rc} via {gw.Gateway} if {gw.IfIndex}");
            return (ok, ok ? "Self-test route OK" : $"Self-test failed (rc={rc})");
        }
        catch (Exception ex)
        {
            _log.Error("SELFTEST ERROR: " + ex.Message);
            return (false, ex.Message);
        }
    }

    public async Task<string> PreflightAsync(CancellationToken ct = default)
    {
        var cfg = _config.Load();
        var ssid = NetworkProfile.GetSsid(true);
        var (profile, _) = NetworkProfile.Detect(cfg, ssid);
        var gw = _net.GetGateway();
        var lines = new List<string>
        {
            $"SSID: {ssid ?? "unknown"}",
            $"Profile: {profile}",
            $"Gateway: {(gw == null ? "none" : $"{gw.Gateway} / {gw.Adapter} (if {gw.IfIndex})")}",
            $"AI hosts: {cfg.Hosts.Count}",
            $"VPN endpoints: {(cfg.VpnEndpointHosts.Count == 0 ? "none configured" : string.Join(", ", cfg.VpnEndpointHosts))}"
        };

        if (cfg.VpnEndpointHosts.Count == 0)
        {
            lines.Add("VPN endpoint routing: skipped (no endpoints configured)");
        }
        else
        {
            foreach (var host in cfg.VpnEndpointHosts.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var addresses = await Dns.GetHostAddressesAsync(host, ct);
                    var v4 = addresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).Distinct().ToList();
                    lines.Add($"DNS {host}: {(v4.Count == 0 ? "no IPv4" : string.Join(", ", v4))}");
                    foreach (var ip in v4.Take(2))
                    {
                        var ok443 = await TcpCheckAsync(ip, 443, ct);
                        lines.Add($"TCP {host} ({ip}):443: {(ok443 ? "OK" : "FAILED")}");
                    }
                }
                catch (Exception ex)
                {
                    lines.Add($"DNS {host}: FAILED ({ex.Message})");
                }
            }
        }

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
            using var response = await http.GetAsync("http://connectivitycheck.gstatic.com/generate_204", ct);
            var location = response.Headers.Location?.ToString();
            lines.Add($"Captive portal check: HTTP {(int)response.StatusCode}" + (string.IsNullOrWhiteSpace(location) ? "" : $" -> {location}"));
            if ((int)response.StatusCode is >= 300 and < 400 || response.StatusCode != System.Net.HttpStatusCode.NoContent)
                lines.Add("Captive portal: possible login page required");
        }
        catch (Exception ex)
        {
            lines.Add("Captive portal check: FAILED (" + ex.Message + ")");
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static async Task<bool> TcpCheckAsync(string host, int port, CancellationToken ct)
    {
        using var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            await client.ConnectAsync(host, port, timeout.Token);
            return true;
        }
        catch { return false; }
    }

    public async Task TickAsync(CancellationToken ct)
    {
        var cfg = _config.Load();
        var now = DateTime.UtcNow;
        UpdateProfile(cfg);

        if (!cfg.Enabled)
        {
            if (GetStateIps().Count > 0)
            {
                await ResetRoutesAsync(cfg, "Bypass disabled; routes removed", saveDisabled: false);
            }
            _state.Enabled = false;
            SetStatus("off", "Bypass disabled", null);
            _forceApply = true;
            _lastGwKey = null;
            _lastDesired.Clear();
            SaveHeartbeat();
            return;
        }

        GatewayInfo? gw;
        try
        {
            gw = _net.GetGateway();
        }
        catch (Exception ex)
        {
            SetStatus("error", "Failed to read route table - retrying...", ex.Message);
            _log.Error("Gateway probe failed: " + ex.Message);
            SaveHeartbeat();
            return;
        }

        if (gw == null)
        {
            _waitCount++;
            _lastGwKey = null;
            if (_waitCount >= 3 && GetStateIps().Count > 0)
            {
                await ResetRoutesAsync(cfg, "Gateway lost - bypass routes removed", saveDisabled: false);
            }
            else
            {
                SetStatus("waiting", "Waiting for physical gateway (Wi-Fi/LAN)...", null);
            }
            SaveHeartbeat();
            return;
        }

        _waitCount = 0;
        if (gw.Key != _lastGwKey)
        {
            _lastGwKey = gw.Key;
            _pendingCount = 0;
            _forceApply = true;
            _lastDns = DateTime.MinValue;
            SetStatus("applying", $"Network changed - checking {gw.Adapter}...", null);
        }

        if ((now - _lastDns).TotalSeconds >= cfg.DnsRefreshSeconds || _lastDns == DateTime.MinValue)
        {
            var map = await ResolveTargetsAsync(cfg, ct);
            _lastDns = DateTime.UtcNow;
            if (map.Count == 0)
            {
                _log.Warn("DNS returned no target IPs; keeping current routes");
            }
            else
            {
                var desired = map.Keys.Where(IsIpv4).OrderBy(x => x, StringComparer.Ordinal).ToList();
                if (!desired.SequenceEqual(_lastDesired, StringComparer.Ordinal))
                {
                    _lastDesired = desired;
                    _pendingCount = 0;
                    _forceApply = true;
                    SetStatus("applying", $"Target IPs changed - waiting for stability ({desired.Count} IP)...", null);
                }
            }
        }

        if (!_forceApply && GetStateIps().Count > 0 && (DateTime.UtcNow - _lastMissingCheck).TotalSeconds >= 1)
        {
            _lastMissingCheck = DateTime.UtcNow;
            try
            {
                var rows = NativeRoutes.GetForwardRows();
                if (!TestInstalled(_state, gw, rows))
                {
                    _forceApply = true;
                    _pendingCount = 0;
                    SetStatus("applying", "Routes missing - reapplying...", null);
                }
            }
            catch
            {
                _forceApply = true;
                _pendingCount = 0;
                SetStatus("applying", "Route table unreadable - reapplying...", null);
            }
        }

        if (_forceApply)
        {
            _pendingCount++;
            if (_pendingCount >= cfg.DebounceChecks)
            {
                SetStatus("applying", $"Memperbarui route via {gw.Adapter}...", null);
                var map = await ResolveTargetsAsync(cfg, ct);
                if (await ApplyAsync(cfg, gw, map, ct))
                {
                    _forceApply = false;
                    _lastDns = DateTime.UtcNow;
                    _lastDesired = GetStateIps();
                }
                _pendingCount = 0;
            }
            else
            {
                SetStatus("applying", $"Waiting for network stability ({_pendingCount}/{cfg.DebounceChecks})...", null);
            }
        }
        else if (_state.Status != "active")
        {
            var count = GetStateIps().Count;
            SetStatus("active", $"{count} route via {gw.Adapter} ({gw.Gateway})", null);
        }

        SaveHeartbeat();
    }

    private void UpdateProfile(AppConfig cfg)
    {
        if ((DateTime.UtcNow - _lastSsidCheck).TotalSeconds < 5 && _profile == _state.Profile) return;
        _lastSsidCheck = DateTime.UtcNow;
        var ssid = NetworkProfile.GetSsid();
        var (profile, detected) = NetworkProfile.Detect(cfg, ssid);
        if (profile == _state.Profile && ssid == _state.Ssid && detected == _state.CampusDetected) return;

        lock (_stateGate)
        {
            _state.Profile = profile;
            _state.Ssid = ssid;
            _state.CampusDetected = detected;
        }
        _profile = profile;
        _log.Info($"Network profile: {profile}" + (ssid != null ? $" (SSID: {ssid})" : " (SSID unknown)"));
        _lastDns = DateTime.MinValue;
        _forceApply = true;
        SaveState();
    }

    private async Task<Dictionary<string, string>> ResolveTargetsAsync(AppConfig cfg, CancellationToken ct)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var hosts = cfg.Hosts.Concat(cfg.ExtraIPs).Concat(cfg.VpnEndpointHosts)
            .Where(h => !string.IsNullOrWhiteSpace(h)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var tasks = hosts.Select(async host =>
        {
            try
            {
                var addrs = await Dns.GetHostAddressesAsync(host, ct);
                foreach (var a in addrs)
                    if (a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                        map[a.ToString()] = host;
            }
            catch { }
        }).ToArray();

        try { await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(6), ct); }
        catch { }
        return map;
    }

    private async Task<bool> ApplyAsync(AppConfig cfg, GatewayInfo gw, Dictionary<string, string> map, CancellationToken ct)
    {
        await _applyGate.WaitAsync(ct);
        try
        {
            var sw = Stopwatch.StartNew();
            var desired = map.Keys.Where(IsIpv4).OrderBy(x => x, StringComparer.Ordinal).ToList();
            if (desired.Count == 0)
            {
                SetStatus("error", "No target IPs resolved", "DNS resolution failed");
                return false;
            }

            var stateBefore = CloneState(_state);
            var oldIps = stateBefore.Ips.Select(x => x.Ip).Where(x => x.Length > 0).ToList();
            var rows = NativeRoutes.GetForwardRows();
            var hostMap = NativeRoutes.HostRouteMap(rows);
            var snapshot = new List<ForwardRow>();
            var toDelete = new List<ForwardRow>();
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var conflicts = new Dictionary<string, ForwardRow>(StringComparer.OrdinalIgnoreCase);

            foreach (var ip in oldIps.Concat(desired).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!hostMap.TryGetValue(ip, out var row)) continue;
                if (row.NextHop == gw.Gateway && row.IfIndex == gw.IfIndex)
                {
                    keep.Add(ip);
                    snapshot.Add(row);
                    continue;
                }
                var owned = (stateBefore.Gateway == row.NextHop && stateBefore.IfIndex == row.IfIndex)
                            || (row.Proto == 3 && _net.IsPhysical(row.IfIndex));
                if (!owned)
                {
                    conflicts[ip] = row;
                    _log.Warn($"CONFLICT {ip} via {row.NextHop} if {row.IfIndex} (left untouched)");
                    continue;
                }
                snapshot.Add(row);
                toDelete.Add(row);
            }

            var errors = new List<string>();
            foreach (var row in toDelete)
            {
                var rc = NativeRoutes.DeleteRoute(row);
                if (rc != 0) errors.Add($"delete {row.Dest} rc={rc}");
            }
            if (errors.Count > 0)
            {
                RestoreSnapshot(snapshot, gw.Metric);
                SetStatus("error", "Failed to remove old routes - restored", string.Join("; ", errors));
                _log.Error("APPLY aborted before add: " + string.Join("; ", errors));
                return false;
            }

            var added = new List<string>();
            var nativeMetric = gw.Metric + cfg.RouteMetric;
            foreach (var ip in desired)
            {
                if (keep.Contains(ip) || conflicts.ContainsKey(ip)) continue;
                var rc = NativeRoutes.AddHostRoute(ip, gw.Gateway, gw.IfIndex, nativeMetric);
                if (rc != 0 && rc != 5010)
                {
                    errors.Add($"add {ip} rc={rc}");
                    continue;
                }
                added.Add(ip);
            }

            var after = _net.GetGateway();
            if (after == null || after.Gateway != gw.Gateway || after.IfIndex != gw.IfIndex)
            {
                Rollback(added, snapshot, gw);
                SetStatus("applying", "Gateway changed during apply - rolled back, waiting...", null);
                _log.Warn("APPLY aborted: gateway changed during apply; rolled back");
                return false;
            }

            var verifyMap = NativeRoutes.HostRouteMap(NativeRoutes.GetForwardRows());
            var verified = new List<InstalledRoute>();
            var expected = 0;
            foreach (var ip in desired)
            {
                if (conflicts.ContainsKey(ip)) continue;
                expected++;
                if (verifyMap.TryGetValue(ip, out var row) && row.NextHop == gw.Gateway && row.IfIndex == gw.IfIndex)
                    verified.Add(new InstalledRoute { Ip = ip, Host = map.GetValueOrDefault(ip, "") });
                else
                    errors.Add($"verify {ip} missing/mismatch");
            }

            if (expected == 0)
            {
                Rollback(added, snapshot, gw);
                SetStatus("error", "All target routes conflict with other routes", string.Join("; ", conflicts.Keys));
                _log.Error("APPLY failed: all target routes conflict");
                return false;
            }

            if (errors.Count > 0 || verified.Count < expected)
            {
                Rollback(added, snapshot, gw);
                SetStatus("error", "Apply failed - routes rolled back", string.Join("; ", errors));
                _log.Error($"APPLY failed after {sw.ElapsedMilliseconds} ms; rolled back: {string.Join("; ", errors)}");
                return false;
            }

            lock (_stateGate)
            {
                _state.Enabled = true;
                _state.Gateway = gw.Gateway;
                _state.IfIndex = gw.IfIndex;
                _state.Adapter = gw.Adapter;
                _state.Ips = verified;
                _state.WatcherPid = Environment.ProcessId;
                _state.HeartbeatUtc = DateTime.UtcNow.ToString("o");
                _state.LastError = errors.Count > 0 ? string.Join("; ", errors) : null;
            }
            var conflictText = conflicts.Count > 0 ? $"; {conflicts.Count} conflict" : "";
            SetStatus("active", $"{verified.Count} route via {gw.Adapter} ({gw.Gateway}){conflictText}", errors.Count > 0 ? string.Join("; ", errors) : null);
            _log.Info($"APPLY {verified.Count} routes in {sw.ElapsedMilliseconds} ms");
            return true;
        }
        finally
        {
            _applyGate.Release();
        }
    }

    private async Task ResetRoutesAsync(AppConfig cfg, string message, bool saveDisabled)
    {
        await _applyGate.WaitAsync();
        try
        {
            var state = CloneState(_state);
            var map = NativeRoutes.HostRouteMap(NativeRoutes.GetForwardRows());
            var removed = 0;
            foreach (var item in state.Ips)
            {
                if (!map.TryGetValue(item.Ip, out var row)) continue;
                var owned = (state.Gateway == row.NextHop && state.IfIndex == row.IfIndex)
                            || (row.Proto == 3 && _net.IsPhysical(row.IfIndex));
                if (!owned)
                {
                    _log.Warn($"SKIP {item.Ip} via {row.NextHop} if {row.IfIndex} (not ours)");
                    continue;
                }
                if (NativeRoutes.DeleteRoute(row) == 0) removed++;
            }
            lock (_stateGate)
            {
                _state.Ips.Clear();
                _state.Gateway = null;
                _state.IfIndex = null;
                _state.Adapter = null;
                _state.LastError = null;
                if (!saveDisabled)
                {
                    _state.Status = "off";
                    _state.Message = message;
                }
            }
            _log.Info($"Removed {removed} of {state.Ips.Count} state routes");
            SaveState();
        }
        finally
        {
            _applyGate.Release();
        }
    }

    private void Rollback(List<string> added, List<ForwardRow> snapshot, GatewayInfo gw)
    {
        try
        {
            var map = NativeRoutes.HostRouteMap(NativeRoutes.GetForwardRows());
            foreach (var ip in added)
                if (map.TryGetValue(ip, out var row) && row.NextHop == gw.Gateway && row.IfIndex == gw.IfIndex)
                    NativeRoutes.DeleteRoute(row);
        }
        catch { }
        RestoreSnapshot(snapshot, gw.Metric);
    }

    private void RestoreSnapshot(List<ForwardRow> snapshot, int interfaceMetric)
    {
        var restored = 0;
        foreach (var row in snapshot)
        {
            var metric = row.Metric < interfaceMetric ? interfaceMetric + Math.Max(1, row.Metric) : row.Metric;
            var rc = NativeRoutes.AddHostRoute(row.Dest, row.NextHop, row.IfIndex, metric);
            if (rc == 0 || rc == 5010) restored++;
            else _log.Warn($"RESTORE {row.Dest} rc={rc}");
        }
        if (restored > 0) _log.Warn($"Restored {restored} route(s) from snapshot");
    }

    private static bool TestInstalled(AppState state, GatewayInfo gw, ForwardRow[] rows)
    {
        var map = NativeRoutes.HostRouteMap(rows);
        foreach (var item in state.Ips)
        {
            if (!map.TryGetValue(item.Ip, out var row) || row.NextHop != gw.Gateway || row.IfIndex != gw.IfIndex)
                return false;
        }
        return true;
    }

    private static bool IsIpv4(string ip) => IPAddress.TryParse(ip, out var a) && a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;

    private void SetStatus(string status, string message, string? error)
    {
        bool changed;
        lock (_stateGate)
        {
            changed = _state.Status != status || _state.Message != message || _state.LastError != error;
            _state.Status = status;
            _state.Message = message;
            _state.LastError = error;
            _state.Enabled = _config.Load().Enabled;
            _state.WatcherPid = Environment.ProcessId;
        }
        if (changed) SaveState();
    }

    private void SaveHeartbeat()
    {
        var should = (DateTime.UtcNow - _lastSave).TotalSeconds >= 2;
        if (!should) return;
        lock (_stateGate)
        {
            _state.WatcherPid = Environment.ProcessId;
            _state.HeartbeatUtc = DateTime.UtcNow.ToString("o");
            _state.Enabled = _config.Load().Enabled;
        }
        SaveState();
        _lastSave = DateTime.UtcNow;
    }

    public void SaveState()
    {
        AppState copy;
        lock (_stateGate)
        {
            _state.UpdatedUtc = DateTime.UtcNow.ToString("o");
            copy = CloneState(_state);
        }
        _stateStore.Save(copy);
    }

    private List<string> GetStateIps()
    {
        lock (_stateGate) return _state.Ips.Select(x => x.Ip).Where(x => x.Length > 0).ToList();
    }

    private static AppState CloneState(AppState s) => new()
    {
        Version = s.Version,
        Enabled = s.Enabled,
        Status = s.Status,
        Message = s.Message,
        Profile = s.Profile,
        Ssid = s.Ssid,
        CampusDetected = s.CampusDetected,
        Gateway = s.Gateway,
        IfIndex = s.IfIndex,
        Adapter = s.Adapter,
        Ips = s.Ips.Select(x => new InstalledRoute { Ip = x.Ip, Host = x.Host }).ToList(),
        UpdatedUtc = s.UpdatedUtc,
        HeartbeatUtc = s.HeartbeatUtc,
        WatcherPid = s.WatcherPid,
        LastError = s.LastError
    };
}


