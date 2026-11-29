using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

var argsMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
for (var i = 0; i < args.Length - 1; i++)
{
    if (args[i].StartsWith("--", StringComparison.Ordinal))
        argsMap[args[i][2..]] = args[i + 1];
}

string root = argsMap.GetValueOrDefault("root") ?? Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SplitRoute");
string serviceDir = argsMap.GetValueOrDefault("service-dir") ?? Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SplitRoute", "service");
string dataDir = argsMap.GetValueOrDefault("data-dir") ?? Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SplitRoute", "data");
string zipPath = argsMap.GetValueOrDefault("zip") ?? "";
string expectedHash = argsMap.GetValueOrDefault("sha256") ?? "";
const string ServiceName = "SplitRoute";

string logDir = Path.Combine(dataDir, "updates");
Directory.CreateDirectory(logDir);
string logPath = Path.Combine(logDir, "updater.log");
void Log(string message)
{
    try { File.AppendAllText(logPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}", new UTF8Encoding(false)); }
    catch { }
}

bool IsAdmin()
{
    using var identity = WindowsIdentity.GetCurrent();
    var principal = new WindowsPrincipal(identity);
    return principal.IsInRole(WindowsBuiltInRole.Administrator);
}

int Run(string exe, string arguments)
{
    try
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var p = Process.Start(psi);
        if (p == null) return -1;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        if (!p.WaitForExit(20000)) { try { p.Kill(true); } catch { } return -2; }
        if (!string.IsNullOrWhiteSpace(output)) Log($"{Path.GetFileName(exe)}: {output.Trim()}");
        return p.ExitCode;
    }
    catch (Exception ex)
    {
        Log($"{exe} error: {ex.Message}");
        return -3;
    }
}

void StopService()
{
    Run("sc.exe", $"stop {ServiceName}");
    for (var i = 0; i < 25; i++)
    {
        var psi = new ProcessStartInfo("sc.exe", $"query {ServiceName}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var p = Process.Start(psi);
        if (p == null) break;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit(3000);
        if (!output.Contains("STOPPED", StringComparison.OrdinalIgnoreCase)) Thread.Sleep(400);
        else break;
    }
    foreach (var name in new[] { "SplitRoute", "SplitRoute.Service" })
        foreach (var p in Process.GetProcessesByName(name))
            try { p.Kill(true); } catch { }
}

void StartService() => Run("sc.exe", $"start {ServiceName}");

bool ServiceHealthy()
{
    var statePath = Path.Combine(dataDir, "state.json");
    for (var i = 0; i < 30; i++)
    {
        Thread.Sleep(500);
        try
        {
            if (File.Exists(statePath) && DateTime.UtcNow - File.GetLastWriteTimeUtc(statePath) < TimeSpan.FromSeconds(8))
                return true;
        }
        catch { }
    }
    return false;
}

try
{
    Log("Updater started");
    if (!IsAdmin())
    {
        Log("Not elevated");
        return 2;
    }
    if (!File.Exists(zipPath)) throw new FileNotFoundException("Update package not found", zipPath);
    if (string.IsNullOrWhiteSpace(expectedHash)) throw new InvalidOperationException("Missing SHA256");
    var actualHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zipPath))).ToLowerInvariant();
    if (!string.Equals(actualHash, expectedHash.Trim(), StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("Update package SHA256 mismatch");

    string appExe = Path.Combine(root, "SplitRoute.exe");
    string serviceExe = Path.Combine(serviceDir, "SplitRoute.Service.exe");
    if (!File.Exists(appExe)) throw new FileNotFoundException("Installed app not found", appExe);
    if (!File.Exists(serviceExe)) throw new FileNotFoundException("Installed service not found", serviceExe);

    string backup = Path.Combine(root, "backup", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
    Directory.CreateDirectory(backup);
    File.Copy(appExe, Path.Combine(backup, "SplitRoute.exe"), true);
    Directory.CreateDirectory(Path.Combine(backup, "service"));
    foreach (var f in Directory.GetFiles(serviceDir))
        File.Copy(f, Path.Combine(backup, "service", Path.GetFileName(f)), true);
    Log("Backup: " + backup);

    StopService();

    string temp = Path.Combine(Path.GetTempPath(), "SplitRoute.Update." + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(temp);
    try
    {
        ZipFile.ExtractToDirectory(zipPath, temp, true);
        string newApp = Path.Combine(temp, "SplitRoute.exe");
        string newService = Path.Combine(temp, "service", "SplitRoute.Service.exe");
        if (!File.Exists(newApp) || !File.Exists(newService))
            throw new InvalidOperationException("Update package is missing SplitRoute.exe or service binary");

        File.Copy(newApp, appExe, true);
        Directory.CreateDirectory(serviceDir);
        foreach (var f in Directory.GetFiles(Path.Combine(temp, "service")))
            File.Copy(f, Path.Combine(serviceDir, Path.GetFileName(f)), true);
        Log("Binaries replaced");
    }
    finally
    {
        try { Directory.Delete(temp, true); } catch { }
    }

    StartService();
    if (!ServiceHealthy())
    {
        Log("Health check failed; rolling back");
        Run("sc.exe", $"stop {ServiceName}");
        try
        {
            File.Copy(Path.Combine(backup, "SplitRoute.exe"), appExe, true);
            foreach (var f in Directory.GetFiles(Path.Combine(backup, "service")))
                File.Copy(f, Path.Combine(serviceDir, Path.GetFileName(f)), true);
        }
        catch (Exception ex) { Log("Rollback copy failed: " + ex.Message); }
        StartService();
        return 3;
    }

    Log("Update successful");
    try
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{Path.Combine(root, "SplitRoute.exe")}\"",
            UseShellExecute = true
        });
    }
    catch { }
    return 0;
}
catch (Exception ex)
{
    Log("UPDATE ERROR: " + ex);
    return 1;
}
