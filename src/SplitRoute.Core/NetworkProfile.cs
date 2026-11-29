using System.Diagnostics;
using System.Text.RegularExpressions;

namespace SplitRoute.Core;

public static class NetworkProfile
{
    private static readonly object Gate = new();
    private static DateTime _lastCheck = DateTime.MinValue;
    private static string? _lastSsid;

    public static string? GetSsid(bool force = false)
    {
        lock (Gate)
        {
            if (!force && (DateTime.UtcNow - _lastCheck).TotalSeconds < 5) return _lastSsid;
            _lastCheck = DateTime.UtcNow;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "netsh.exe",
                    Arguments = "wlan show interfaces",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using var p = Process.Start(psi);
                if (p == null) return _lastSsid;
                var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                if (!p.WaitForExit(2500)) { try { p.Kill(true); } catch { } return _lastSsid; }
                foreach (var line in output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (line.Contains("BSSID", StringComparison.OrdinalIgnoreCase)) continue;
                    var match = Regex.Match(line, @"^\s*SSID\s*:\s*(.+?)\s*$", RegexOptions.IgnoreCase);
                    if (match.Success)
                    {
                        var value = match.Groups[1].Value.Trim();
                        if (value.Length > 0)
                        {
                            _lastSsid = value;
                            return value;
                        }
                    }
                }
            }
            catch { }
            _lastSsid = null;
            return null;
        }
    }

    public static (string Profile, bool CampusDetected) Detect(AppConfig config, string? ssid)
    {
        var detected = !string.IsNullOrWhiteSpace(ssid) &&
                       config.CampusSsidPatterns.Any(pattern =>
                           !string.IsNullOrWhiteSpace(pattern) &&
                           ssid.Contains(pattern, StringComparison.OrdinalIgnoreCase));
        var profile = config.NetworkMode switch
        {
            "campus" => "campus",
            "home" => "home",
            _ => detected ? "campus" : "home"
        };
        return (profile, detected);
    }
}
