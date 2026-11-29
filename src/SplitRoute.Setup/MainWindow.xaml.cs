using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;
using SplitRoute.Core;
using MessageBox = System.Windows.MessageBox;

namespace SplitRoute.Setup;

public partial class MainWindow : Window
{
    private const string ServiceName = "SplitRoute";
    private const string LegacyServiceName = "OpenCodeRouteBypass";
    private const string TaskName = "SplitRoute";
    private bool _busy;

    private static string ProgramFilesRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SplitRoute");
    private static string LegacyProgramFilesRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenCode Route Bypass");
    private static string ServiceRoot => Path.Combine(ProgramFilesRoot, "service");
    private static string DataRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SplitRoute", "data");
    private static string LegacyDataRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "OpenCode Route Bypass", "data");
    private static string LegacyLegacyRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "OpenCodeRouteBypass");
    private static string LegacyAppRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "OpenCode Route Bypass");

    public MainWindow()
    {
        InitializeComponent();
        TargetBox.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SplitRoute");
        AppendLog("Setup ready. Default target is filled in.");
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        InstallButton.IsEnabled = !busy;
        UninstallButton.IsEnabled = !busy;
        Progress.IsIndeterminate = busy;
        if (!busy) Progress.Value = 100;
    }

    private void AppendLog(string text)
    {
        Dispatcher.Invoke(() =>
        {
            LogBox.AppendText($"{DateTime.Now:HH:mm:ss}  {text}{Environment.NewLine}");
            LogBox.ScrollToEnd();
        });
    }

    private void SetStatus(string text) => Dispatcher.Invoke(() => StatusText.Text = text);

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            var target = TargetBox.Text.Trim();
            await Task.Run(() => InstallCore(target));
            SetStatus("Done. Open the Desktop shortcut.");
        }
        catch (Exception ex)
        {
            AppendLog("ERROR: " + ex);
            SetStatus("Failed: " + ex.Message);
            MessageBox.Show(ex.Message, "SplitRoute Setup", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { SetBusy(false); }
    }

    private void InstallCore(string target)
    {
        if (string.IsNullOrWhiteSpace(target))
            throw new InvalidOperationException("Target folder is empty.");
        target = Path.GetFullPath(target);
        Directory.CreateDirectory(target);
        AppendLog("Target: " + target);
        SetStatus("Stopping old service/app...");

        StopEverything(target);
        SetStatus("Extracting payload...");
        ExtractPayload(target);
        SetStatus("Preparing data...");
        MigrateData(target);
        SetStatus("Configuring ACLs...");
        SetAcl(target);
        SetStatus("Installing Windows Service...");
        InstallService();
        SetStatus("Creating shortcuts...");
        CreateShortcuts(target);
        RegisterUninstallEntry(target);
        SetStatus("Waiting for service...");
        var status = WaitForState();
        CleanupOld(target, status is "active" or "waiting");
        AppendLog("Install complete. Status: " + status);
    }

    private void StopServiceAndWait(string name = ServiceName)
    {
        Run("sc.exe", $"stop {name}");
        for (var i = 0; i < 20; i++)
        {
            var query = RunCapture("sc.exe", $"query {name}");
            if (query.Code != 0) break;
            if (query.Output.Contains("STOPPED", StringComparison.OrdinalIgnoreCase)) break;
            Thread.Sleep(400);
        }
        Run("sc.exe", $"delete {name}");
        Thread.Sleep(500);
    }

    private void StopEverything(string target)
    {
        StopServiceAndWait(ServiceName);
        StopServiceAndWait(LegacyServiceName);
        Run("schtasks.exe", $"/Delete /TN \"{TaskName}\" /F");
        Run("schtasks.exe", $"/Delete /TN \"OpenCodeRouteBypass\" /F");

        foreach (var p in Process.GetProcessesByName("SplitRoute")) Kill(p);
        foreach (var p in Process.GetProcessesByName("OpenCodeRouteBypass")) Kill(p);
        foreach (var p in Process.GetProcessesByName("RouteBypass")) Kill(p);
        foreach (var p in Process.GetProcessesByName("SplitRoute.Service")) Kill(p);
        foreach (var p in Process.GetProcessesByName("OpenCodeRouteBypass.Service")) Kill(p);

        foreach (var dir in new[]
                 {
                     DataRoot,
                     LegacyDataRoot,
                     LegacyLegacyRoot,
                     Path.Combine(target, "data"),
                     Path.Combine(LegacyAppRoot, "data")
                 })
        {
            var state = Path.Combine(dir, "state.json");
            try
            {
                if (!File.Exists(state)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(state));
                if (doc.RootElement.TryGetProperty("watcherPid", out var pidEl) && pidEl.TryGetInt32(out var pid))
                {
                    try { Kill(Process.GetProcessById(pid)); } catch { }
                }
            }
            catch { }
        }

        foreach (var p in Process.GetProcessesByName("powershell"))
        {
            try { if (p.MainWindowTitle == "SplitRoute") Kill(p); } catch { }
        }
        Thread.Sleep(800);
    }

    private static void Kill(Process p)
    {
        try { if (!p.HasExited) p.Kill(true); } catch { }
    }

    private void ExtractPayload(string target)
    {
        var asm = Assembly.GetExecutingAssembly();
        var name = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("payload.zip", StringComparison.OrdinalIgnoreCase));
        if (name == null) throw new InvalidOperationException("Installer payload not found.");
        var temp = Path.Combine(Path.GetTempPath(), "SplitRoute.Setup." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            using (var stream = asm.GetManifestResourceStream(name)!)
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                zip.ExtractToDirectory(temp, true);

            foreach (var oldDir in new[] { "app", "core", "install", "assets", "service" })
            {
                var p = Path.Combine(target, oldDir);
                if (!Directory.Exists(p)) continue;
                try { Directory.Delete(p, true); }
                catch { AppendLog("Legacy folder locked, skipped: " + oldDir); }
            }
            foreach (var oldFile in new[] { "SplitRoute.exe", "start-gui.vbs" })
            {
                var p = Path.Combine(target, oldFile);
                if (!File.Exists(p)) continue;
                try { File.Delete(p); } catch { AppendLog("File lama terkunci, dilewati: " + oldFile); }
            }

            // GUI + README go to the user-visible app folder.
            foreach (var file in Directory.GetFiles(temp))
            {
                var dest = Path.Combine(target, Path.GetFileName(file));
                File.Copy(file, dest, true);
            }

            // The privileged service lives in Program Files, never in Documents.
            var serviceSource = Path.Combine(temp, "service");
            if (!Directory.Exists(serviceSource)) throw new InvalidOperationException("Service payload not found.");
            Directory.CreateDirectory(ServiceRoot);
            foreach (var old in Directory.GetFiles(ServiceRoot)) { try { File.Delete(old); } catch { } }
            foreach (var old in Directory.GetDirectories(ServiceRoot)) { try { Directory.Delete(old, true); } catch { } }
            CopyDirectory(serviceSource, ServiceRoot);
            AppendLog("Payload diekstrak (GUI: Documents, service: Program Files).");
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
        foreach (var dir in Directory.GetDirectories(source))
            CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
    }

    private void MigrateData(string target)
    {
        Directory.CreateDirectory(DataRoot);
        var config = Path.Combine(DataRoot, "config.json");
        var marker = Path.Combine(DataRoot, "installed.flag");
        var isNew = !File.Exists(marker);

        if (!File.Exists(config))
        {
            var candidates = new[]
            {
                Path.Combine(target, "data"),
                LegacyDataRoot,
                Path.Combine(LegacyAppRoot, "data"),
                LegacyLegacyRoot
            };
            foreach (var candidate in candidates)
            {
                var candidateConfig = Path.Combine(candidate, "config.json");
                if (!File.Exists(candidateConfig)) continue;
                if (Directory.Exists(candidate))
                {
                    foreach (var file in Directory.GetFiles(candidate))
                    {
                        try { File.Copy(file, Path.Combine(DataRoot, Path.GetFileName(file)), true); } catch { }
                    }
                }
                AppendLog("Migrated data from " + candidate);
                break;
            }
        }

        var paths = new AppPaths(target, DataRoot);
        var store = new ConfigStore(paths);
        var cfg = store.Load();
        cfg.Enabled = isNew || cfg.Enabled;
        store.Save(cfg);
        File.WriteAllText(marker, $"version=1.1.0{Environment.NewLine}installed={DateTime.Now:o}{Environment.NewLine}", Encoding.ASCII);
        AppendLog($"Config: {cfg.Hosts.Count} host, enabled={cfg.Enabled}");
        AppendLog("Data dir: " + DataRoot);
    }

    private void SetAcl(string target)
    {
        var user = $"{Environment.UserDomainName}\\{Environment.UserName}";
        // User-visible app folder: the user can update the GUI/source.
        Run("icacls.exe", $"\"{target}\" /grant \"{user}:(OI)(CI)M\" /T /C");

        // Privileged service: only SYSTEM/Administrators can write.
        Run("icacls.exe", $"\"{ProgramFilesRoot}\" /inheritance:r /T /C");
        Run("icacls.exe", $"\"{ProgramFilesRoot}\" /grant \"*S-1-5-18:(OI)(CI)F\" /T /C");
        Run("icacls.exe", $"\"{ProgramFilesRoot}\" /grant \"*S-1-5-32-544:(OI)(CI)F\" /T /C");
        Run("icacls.exe", $"\"{ProgramFilesRoot}\" /grant \"*S-1-5-32-545:(OI)(CI)RX\" /T /C");

        // Config/state/token/log: service writes, user only reads.
        Run("icacls.exe", $"\"{DataRoot}\" /inheritance:r /T /C");
        Run("icacls.exe", $"\"{DataRoot}\" /grant \"*S-1-5-18:(OI)(CI)F\" /T /C");
        Run("icacls.exe", $"\"{DataRoot}\" /grant \"*S-1-5-32-544:(OI)(CI)F\" /T /C");
        Run("icacls.exe", $"\"{DataRoot}\" /grant \"{user}:(OI)(CI)RX\" /T /C");
    }

    private void InstallService()
    {
        var serviceExe = Path.Combine(ServiceRoot, "SplitRoute.Service.exe");
        if (!File.Exists(serviceExe)) throw new InvalidOperationException("Service exe not found: " + serviceExe);

        StopServiceAndWait();
        var binPath = "\\\"" + serviceExe + "\\\"";
        var create = Run("sc.exe", $"create {ServiceName} binPath= \"{binPath}\" start= auto obj= LocalSystem DisplayName= \"SplitRoute Service\"");
        if (create != 0) throw new InvalidOperationException("Failed to create service (sc exit " + create + "). See log.");
        Run("sc.exe", $"description {ServiceName} \"Maintains host routes for OpenCode AI endpoints via the physical gateway.\"");
        Run("sc.exe", $"failure {ServiceName} reset= 86400 actions= restart/5000/restart/10000/restart/30000");
        var start = Run("sc.exe", $"start {ServiceName}");
        if (start != 0) AppendLog("Warning: sc start exit " + start + " (check service status).");
        AppendLog("Service dipasang: " + serviceExe);
        Run(serviceExe, "--selftest");
    }

    private void CreateShortcuts(string target)
    {
        var exe = Path.Combine(target, "SplitRoute.exe");
        if (!File.Exists(exe)) throw new InvalidOperationException("App exe not found: " + exe);
        foreach (var old in new[]
                 {
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "OpenCode Route Bypass.lnk"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "OpenCode Route Bypass.lnk")
                 })
        {
            try { if (File.Exists(old)) File.Delete(old); } catch { }
        }
        CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "SplitRoute.lnk"), exe, target);
        CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "SplitRoute.lnk"), exe, target);
        var setupExe = Path.Combine(target, "installer", "Setup.exe");
        if (File.Exists(setupExe))
            CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Uninstall SplitRoute.lnk"), setupExe, target, "--uninstall");
    }

    private void RegisterUninstallEntry(string target)
    {
        try
        {
            var setupExe = Path.Combine(target, "installer", "Setup.exe");
            var appExe = Path.Combine(target, "SplitRoute.exe");
            using var key = Registry.CurrentUser.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\SplitRoute");
            key.SetValue("DisplayName", "SplitRoute");
            key.SetValue("DisplayVersion", "1.1.0");
            key.SetValue("Publisher", "SplitRoute contributors");
            key.SetValue("InstallLocation", target);
            key.SetValue("DisplayIcon", appExe);
            key.SetValue("UninstallString", $"\"{setupExe}\" --uninstall");
            key.SetValue("URLInfoAbout", "https://github.com/Xavier1508/splitroute");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            AppendLog("Registered Apps & Features uninstall entry.");
        }
        catch (Exception ex) { AppendLog("Uninstall registry warning: " + ex.Message); }
    }

    private static void CreateShortcut(string path, string exe, string workDir, string arguments = "")
    {
        var type = Type.GetTypeFromProgID("WScript.Shell");
        dynamic shell = Activator.CreateInstance(type!)!;
        dynamic link = shell.CreateShortcut(path);
        link.TargetPath = exe;
        link.Arguments = arguments;
        link.WorkingDirectory = workDir;
        link.IconLocation = exe + ",0";
        link.Description = "SplitRoute";
        link.Save();
    }

    private void CleanupOld(string target, bool removeOldData)
    {
        // Never delete the new ProgramData/DataRoot. Remove only legacy paths.
        foreach (var legacy in new[] { LegacyLegacyRoot, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "OpenCode Route Bypass"), LegacyProgramFilesRoot, LegacyAppRoot })
        {
            if (string.IsNullOrWhiteSpace(legacy)) continue;
            if (Path.GetFullPath(legacy).Equals(Path.GetFullPath(ProgramFilesRoot), StringComparison.OrdinalIgnoreCase)) continue;
            try { if (Directory.Exists(legacy)) Directory.Delete(legacy, true); }
            catch { AppendLog("Legacy folder still locked: " + legacy); }
        }

        var dirs = new List<string> { "app", "core", "install", "assets", "service" };
        if (removeOldData && File.Exists(Path.Combine(DataRoot, "config.json"))) dirs.Add("data");
        else if (!removeOldData) AppendLog("Legacy data kept because the service is not active yet.");
        foreach (var oldDir in dirs)
        {
            var p = Path.Combine(target, oldDir);
            if (!Directory.Exists(p)) continue;
            try { Directory.Delete(p, true); AppendLog("Removed legacy folder: " + oldDir); }
            catch { AppendLog("Legacy folder still locked: " + oldDir); }
        }
        foreach (var old in new[] { "RouteBypass.exe", "start-gui.vbs" })
        {
            var p = Path.Combine(target, old);
            if (File.Exists(p)) { try { File.Delete(p); } catch { } }
        }
    }

    private string WaitForState()
    {
        var state = Path.Combine(DataRoot, "state.json");
        for (var i = 0; i < 20; i++)
        {
            Thread.Sleep(500);
            try
            {
                if (!File.Exists(state)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(state));
                if (doc.RootElement.TryGetProperty("status", out var status))
                {
                    var s = status.GetString() ?? "unknown";
                    AppendLog("Service status: " + s);
                    if (s is "active" or "waiting" or "error" or "off") return s;
                }
            }
            catch { }
        }
        AppendLog("Service status not readable; check ProgramData\\SplitRoute\\data\\splitroute.log.");
        return "unknown";
    }

    private (int Code, string Output) RunCapture(string exe, string args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            if (p == null) return (-1, "");
            var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            if (!p.WaitForExit(20000)) { try { p.Kill(true); } catch { } return (-2, output); }
            return (p.ExitCode, output);
        }
        catch (Exception ex)
        {
            return (-3, ex.Message);
        }
    }

    private int Run(string exe, string args)
    {
        var result = RunCapture(exe, args);
        if (!string.IsNullOrWhiteSpace(result.Output)) AppendLog($"{Path.GetFileName(exe)}: {result.Output.Trim()}");
        return result.Code;
    }

    private void Uninstall_Click(object sender, RoutedEventArgs e) => RequestUninstall();

    public void RequestUninstall()
    {
        if (_busy) return;
        if (MessageBox.Show("Uninstall service and app? Config data in the data folder will be preserved.", "SplitRoute", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        SetBusy(true);
        try
        {
            var target = Path.GetFullPath(TargetBox.Text.Trim());
            StopServiceAndWait();
            foreach (var p in Process.GetProcessesByName("SplitRoute")) Kill(p);
            foreach (var p in Process.GetProcessesByName("SplitRoute.Service")) Kill(p);
            var desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "SplitRoute.lnk");
            var programs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "SplitRoute.lnk");
            var uninstallLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Uninstall SplitRoute.lnk");
            if (File.Exists(desktop)) File.Delete(desktop);
            if (File.Exists(programs)) File.Delete(programs);
            if (File.Exists(uninstallLink)) File.Delete(uninstallLink);
            try { Registry.CurrentUser.DeleteSubKeyTree(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\SplitRoute", false); } catch { }

            try { if (Directory.Exists(ProgramFilesRoot)) Directory.Delete(ProgramFilesRoot, true); }
            catch { AppendLog("Program Files folder still locked."); }

            foreach (var name in new[] { "SplitRoute.exe", "SplitRoute.Updater.exe", "README.md", "service", "data", "core", "app", "install", "assets" })
            {
                var p = Path.Combine(target, name);
                try
                {
                    if (Directory.Exists(p)) Directory.Delete(p, true);
                    else if (File.Exists(p)) File.Delete(p);
                }
                catch { AppendLog("Cannot remove: " + name); }
            }
            AppendLog("Uninstall complete. Data preserved at " + DataRoot);
            SetStatus("Uninstall complete.");
        }
        catch (Exception ex)
        {
            AppendLog("ERROR uninstall: " + ex);
            MessageBox.Show(ex.Message, "SplitRoute", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { SetBusy(false); }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        Close();
    }
}

