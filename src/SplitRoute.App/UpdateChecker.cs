using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using MessageBox = System.Windows.MessageBox;

namespace SplitRoute.App;

public sealed class UpdateInfo
{
    public string Version { get; init; } = "";
    public string ZipPath { get; init; } = "";
    public string Sha256 { get; init; } = "";
    public string ReleaseUrl { get; init; } = "";
}

public static class UpdateChecker
{
    private const string OwnerRepo = "Xavier1508/splitroute";
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SplitRoute/1.1.0");
        return client;
    }

    public static async Task<UpdateInfo?> CheckAsync()
    {
        var current = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0, 0);
        using var releaseResponse = await Http.GetAsync($"https://api.github.com/repos/{OwnerRepo}/releases/latest");
        if (!releaseResponse.IsSuccessStatusCode) return null;
        using var doc = JsonDocument.Parse(await releaseResponse.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        var tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? "" : "";
        var versionText = tag.TrimStart('v', 'V');
        if (!Version.TryParse(versionText, out var latest) || latest <= current) return null;

        string? zipUrl = null;
        string? sumsUrl = null;
        string? releaseUrl = root.TryGetProperty("html_url", out var urlEl) ? urlEl.GetString() : null;
        if (root.TryGetProperty("assets", out var assets))
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                if (string.Equals(name, "SplitRoute-update.zip", StringComparison.OrdinalIgnoreCase)) zipUrl = url;
                if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)) sumsUrl = url;
            }
        }
        if (string.IsNullOrWhiteSpace(zipUrl) || string.IsNullOrWhiteSpace(sumsUrl)) return null;

        var sums = await Http.GetStringAsync(sumsUrl);
        string? expected = null;
        foreach (var line in sums.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[^1].EndsWith("SplitRoute-update.zip", StringComparison.OrdinalIgnoreCase))
            {
                expected = parts[0].ToLowerInvariant();
                break;
            }
        }
        if (string.IsNullOrWhiteSpace(expected)) return null;

        var updateDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SplitRoute", "updates");
        Directory.CreateDirectory(updateDir);
        var zipPath = Path.Combine(updateDir, $"SplitRoute-update-{versionText}.zip");
        var bytes = await Http.GetByteArrayAsync(zipUrl);
        var actual = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Update checksum mismatch.");
        await File.WriteAllBytesAsync(zipPath, bytes);
        return new UpdateInfo
        {
            Version = versionText,
            ZipPath = zipPath,
            Sha256 = expected,
            ReleaseUrl = releaseUrl ?? ""
        };
    }

    public static void Apply(UpdateInfo update)
    {
        var root = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var updater = Path.Combine(root, "SplitRoute.Updater.exe");
        if (!File.Exists(updater))
        {
            MessageBox.Show("SplitRoute.Updater.exe is missing. Run Setup Repair once.", "SplitRoute", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var serviceDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SplitRoute", "service");
        var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SplitRoute", "data");
        var psi = new ProcessStartInfo
        {
            FileName = updater,
            Arguments = $"--zip \"{update.ZipPath}\" --sha256 {update.Sha256} --root \"{root}\" --service-dir \"{serviceDir}\" --data-dir \"{dataDir}\"",
            UseShellExecute = true,
            Verb = "runas"
        };
        try
        {
            Process.Start(psi);
            System.Windows.Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "SplitRoute update", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
