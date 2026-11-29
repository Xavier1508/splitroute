using System.Text;
using System.Text.Json;

namespace SplitRoute.Core;

public sealed class ConfigStore
{
    private readonly AppPaths _paths;
    private readonly object _gate = new();

    public ConfigStore(AppPaths paths)
    {
        _paths = paths;
        _paths.EnsureDataDir();
    }

    public AppConfig Load()
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(_paths.ConfigPath))
                {
                    var json = File.ReadAllText(_paths.ConfigPath, Encoding.UTF8);
                    var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonDefaults.Options) ?? new AppConfig();
                    cfg.Normalize();
                    return cfg;
                }
            }
            catch { }

            var created = new AppConfig();
            created.Normalize();
            Save(created);
            return created;
        }
    }

    public void Save(AppConfig config)
    {
        lock (_gate)
        {
            config.Normalize();
            _paths.EnsureDataDir();
            var json = JsonSerializer.Serialize(config, JsonDefaults.Options);
            var tmp = _paths.ConfigPath + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, _paths.ConfigPath, true);
        }
    }
}

public sealed class FileLogger
{
    private readonly AppPaths _paths;
    private readonly object _gate = new();
    private const long MaxBytes = 1_500_000;

    public FileLogger(AppPaths paths)
    {
        _paths = paths;
        _paths.EnsureDataDir();
    }

    public void Info(string message) => Write("INFO", message);
    public void Warn(string message) => Write("WARN", message);
    public void Error(string message) => Write("ERROR", message);

    public void Write(string level, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}";
        lock (_gate)
        {
            try
            {
                if (File.Exists(_paths.LogPath) && new FileInfo(_paths.LogPath).Length > MaxBytes)
                {
                    var old = _paths.LogPath + ".1";
                    File.Delete(old);
                    File.Move(_paths.LogPath, old);
                }
                File.AppendAllText(_paths.LogPath, line + Environment.NewLine, new UTF8Encoding(false));
            }
            catch { }
        }
    }

    public string[] Tail(int lines)
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_paths.LogPath)) return Array.Empty<string>();
                return File.ReadLines(_paths.LogPath).TakeLast(Math.Clamp(lines, 10, 2000)).ToArray();
            }
            catch { return Array.Empty<string>(); }
        }
    }
}

public sealed class StateStore
{
    private readonly AppPaths _paths;
    private readonly object _gate = new();

    public StateStore(AppPaths paths) => _paths = paths;

    public AppState Load()
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(_paths.StatePath))
                {
                    var json = File.ReadAllText(_paths.StatePath, Encoding.UTF8);
                    return JsonSerializer.Deserialize<AppState>(json, JsonDefaults.Options) ?? new AppState();
                }
            }
            catch { }
            return new AppState();
        }
    }

    public void Save(AppState state)
    {
        lock (_gate)
        {
            _paths.EnsureDataDir();
            state.UpdatedUtc = DateTime.UtcNow.ToString("o");
            var json = JsonSerializer.Serialize(state, JsonDefaults.Options);
            var tmp = _paths.StatePath + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, _paths.StatePath, true);
        }
    }
}

