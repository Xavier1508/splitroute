using System.Net.NetworkInformation;
using System.Text.RegularExpressions;

namespace SplitRoute.Core;

public sealed class AdapterInfo
{
    public int Index { get; init; }
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Type { get; init; } = "";
    public string Status { get; init; } = "";
}

public sealed class GatewayInfo
{
    public string Gateway { get; init; } = "";
    public int IfIndex { get; init; }
    public string Adapter { get; init; } = "";
    public string Description { get; init; } = "";
    public int Metric { get; init; }
    public string Key => $"{Gateway}|{IfIndex}";
}

public sealed class NetworkInfo
{
    private static readonly Regex Exclude = new(
        "(PANGP|GlobalProtect|OpenVPN|Tailscale|WireGuard|VPN|Hyper-V|VMware|VirtualBox|WSL|Loopback|vEthernet|TAP|Npcap|Bluetooth|Wi-Fi Direct|Sophos)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly object _gate = new();
    private AdapterInfo[] _adapters = Array.Empty<AdapterInfo>();
    private Dictionary<int, AdapterInfo> _byIndex = new();
    private DateTime _adaptersAt = DateTime.MinValue;

    public AdapterInfo[] GetAdapters(bool force = false)
    {
        lock (_gate)
        {
            if (!force && _adapters.Length > 0 && (DateTime.UtcNow - _adaptersAt).TotalSeconds < 5)
                return _adapters;

            var list = new List<AdapterInfo>();
            var byIndex = new Dictionary<int, AdapterInfo>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    int index;
                    try { index = ni.GetIPProperties().GetIPv4Properties().Index; }
                    catch { continue; }
                    var item = new AdapterInfo
                    {
                        Index = index,
                        Name = ni.Name ?? "",
                        Description = ni.Description ?? "",
                        Type = ni.NetworkInterfaceType.ToString(),
                        Status = ni.OperationalStatus.ToString()
                    };
                    list.Add(item);
                    byIndex[index] = item;
                }
            }
            catch { }
            _adapters = list.ToArray();
            _byIndex = byIndex;
            _adaptersAt = DateTime.UtcNow;
            return _adapters;
        }
    }

    public AdapterInfo? GetAdapter(int ifIndex, bool force = false)
    {
        GetAdapters(force);
        lock (_gate)
            return _byIndex.TryGetValue(ifIndex, out var adapter) ? adapter : null;
    }

    public bool IsPhysical(int ifIndex)
    {
        var a = GetAdapter(ifIndex);
        if (a == null) return false;
        if (!string.Equals(a.Status, "Up", StringComparison.OrdinalIgnoreCase)) return false;
        if (Exclude.IsMatch(a.Description) || Exclude.IsMatch(a.Name)) return false;
        return a.Type is "Ethernet" or "Wireless80211";
    }

    public GatewayInfo? GetGateway()
    {
        var rows = NativeRoutes.GetForwardRows();
        var defaults = rows
            .Where(r => r.Dest == "0.0.0.0" && r.Mask == "0.0.0.0")
            .OrderBy(r => r.Metric).ThenBy(r => r.IfIndex);
        var refreshed = false;
        foreach (var r in defaults)
        {
            if (r.NextHop == "0.0.0.0" || r.NextHop.StartsWith("169.254.", StringComparison.Ordinal)) continue;
            if (r.NextHop.StartsWith("100.", StringComparison.Ordinal))
            {
                var parts = r.NextHop.Split('.');
                if (parts.Length == 4 && int.TryParse(parts[1], out var second) && second is >= 64 and <= 127) continue;
            }
            var adapter = GetAdapter(r.IfIndex);
            if (adapter == null && !refreshed)
            {
                adapter = GetAdapter(r.IfIndex, true);
                refreshed = true;
            }
            if (adapter == null) continue;
            if (!string.Equals(adapter.Status, "Up", StringComparison.OrdinalIgnoreCase)) continue;
            if (Exclude.IsMatch(adapter.Description) || Exclude.IsMatch(adapter.Name)) continue;
            if (adapter.Type is not ("Ethernet" or "Wireless80211")) continue;
            return new GatewayInfo
            {
                Gateway = r.NextHop,
                IfIndex = r.IfIndex,
                Adapter = adapter.Name,
                Description = adapter.Description,
                Metric = r.Metric
            };
        }
        return null;
    }

    public (bool Gp, bool Ovpn) GetVpnSummary()
    {
        var adapters = GetAdapters(true);
        var gp = adapters.Any(a => a.Description.Contains("PANGP", StringComparison.OrdinalIgnoreCase) && a.Status == "Up");
        var ovpn = adapters.Any(a => a.Description.Contains("OpenVPN Data Channel Offload", StringComparison.OrdinalIgnoreCase) && a.Status == "Up");
        return (gp, ovpn);
    }
}
