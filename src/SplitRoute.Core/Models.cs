using System.Text.Json;
using System.Text.Json.Serialization;

namespace SplitRoute.Core;

public sealed class AppConfig
{
    public bool Enabled { get; set; }
    public List<string> Hosts { get; set; } = Defaults.Hosts();
    public List<string> ExtraIPs { get; set; } = new();
    public int RouteMetric { get; set; } = 5;
    public bool IncludeIPv6 { get; set; }
    public int PollIntervalMs { get; set; } = 500;
    public int DnsRefreshSeconds { get; set; } = 30;
    public int DebounceChecks { get; set; } = 3;
    public string NetworkMode { get; set; } = "auto";
    public bool CampusAutoDetect { get; set; } = true;
    public List<string> CampusSsidPatterns { get; set; } = new() { "BINUS", "Campus", "Kampus" };
    public List<string> VpnEndpointHosts { get; set; } = new();

    public void Normalize()
    {
        Hosts = (Hosts ?? new List<string>())
            .Select(x => (x ?? "").Trim())
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (Hosts.Count == 0) Hosts = Defaults.Hosts();
        ExtraIPs = (ExtraIPs ?? new List<string>())
            .Select(x => (x ?? "").Trim())
            .Where(x => System.Net.IPAddress.TryParse(x, out _))
            .Distinct()
            .ToList();
        RouteMetric = Math.Clamp(RouteMetric, 1, 500);
        PollIntervalMs = Math.Clamp(PollIntervalMs, 250, 5000);
        DnsRefreshSeconds = Math.Clamp(DnsRefreshSeconds, 5, 3600);
        DebounceChecks = Math.Clamp(DebounceChecks, 1, 20);
        NetworkMode = (NetworkMode ?? "auto").Trim().ToLowerInvariant();
        if (NetworkMode is not ("auto" or "home" or "campus")) NetworkMode = "auto";
        CampusSsidPatterns = (CampusSsidPatterns ?? new List<string>())
            .Select(x => (x ?? "").Trim())
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (CampusSsidPatterns.Count == 0) CampusSsidPatterns = new() { "BINUS", "Campus", "Kampus" };
        VpnEndpointHosts = (VpnEndpointHosts ?? new List<string>())
            .Select(x => (x ?? "").Trim())
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

public sealed class InstalledRoute
{
    public string Ip { get; set; } = "";
    public string Host { get; set; } = "";
}

public sealed class AppState
{
    public int Version { get; set; } = 1;
    public bool Enabled { get; set; }
    public string Status { get; set; } = "off";
    public string Message { get; set; } = "Bypass disabled";
    public string Profile { get; set; } = "home";
    public string? Ssid { get; set; }
    public bool CampusDetected { get; set; }
    public string? Gateway { get; set; }
    public int? IfIndex { get; set; }
    public string? Adapter { get; set; }
    public List<InstalledRoute> Ips { get; set; } = new();
    public string? UpdatedUtc { get; set; }
    public string? HeartbeatUtc { get; set; }
    public int? WatcherPid { get; set; }
    public string? LastError { get; set; }
}

public sealed class RouteInfo
{
    public string Ip { get; set; } = "";
    public string Host { get; set; } = "";
    public string Gateway { get; set; } = "MISSING";
    public int IfIndex { get; set; }
    public int Metric { get; set; }
    public string Adapter { get; set; } = "";
    public string Status { get; set; } = "MISSING";
}

public sealed class StatusResponse
{
    public int Version { get; set; } = 1;
    public string ServiceVersion { get; set; } = "1.0.0";
    public bool ServiceRunning { get; set; } = true;
    public string DataDir { get; set; } = "";
    public AppState State { get; set; } = new();
    public AppConfig Config { get; set; } = new();
    public List<RouteInfo> Routes { get; set; } = new();
    public bool GpUp { get; set; }
    public bool OvpnUp { get; set; }
}

public sealed class IpcRequest
{
    public string Token { get; set; } = "";
    public string Command { get; set; } = "status";
    public JsonElement? Payload { get; set; }
}

public sealed class IpcResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public StatusResponse? Status { get; set; }
    public AppConfig? Config { get; set; }
    public string? Message { get; set; }
    public string[]? Logs { get; set; }
}

public static class Defaults
{
    public static List<string> Hosts() => new()
    {
        "opencode.ai", "api.opencode.ai", "models.opencode.ai", "api.deepseek.com",
        "chatgpt.com", "www.chatgpt.com", "ab.chatgpt.com", "chat.openai.com",
        "api.openai.com", "auth.openai.com", "auth0.openai.com", "cdn.oaistatic.com",
        "files.oaiusercontent.com", "openai.com", "platform.openai.com", "oaistatic.com",
        "claude.ai", "www.claude.ai", "platform.claude.com", "code.claude.com",
        "docs.claude.com", "claude.com", "www.claude.com", "api.anthropic.com",
        "a-api.anthropic.com", "console.anthropic.com", "statsig.anthropic.com",
        "status.anthropic.com", "support.anthropic.com", "sentry.anthropic.com",
        "mcp-proxy.anthropic.com", "a-cdn.anthropic.com", "s-cdn.anthropic.com",
        "a-cdn.claude.ai", "a.claude.ai", "status.claude.ai"
    };
}

public static class JsonDefaults
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static readonly JsonSerializerOptions Compact = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}
