namespace SplitRoute.Core;

public sealed class AppPaths
{
    public string Root { get; }
    public string DataDir { get; }
    public string ConfigPath { get; }
    public string StatePath { get; }
    public string LogPath { get; }
    public string TokenPath { get; }

    public AppPaths(string? root = null, string? dataDir = null)
    {
        string baseDir = (root ?? AppContext.BaseDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrWhiteSpace(baseDir))
            baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        var leaf = Path.GetFileName(baseDir);
        if (string.Equals(leaf, "service", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(leaf, "app", StringComparison.OrdinalIgnoreCase))
        {
            Root = Directory.GetParent(baseDir)?.FullName ?? baseDir;
        }
        else
        {
            Root = baseDir;
        }

        if (!string.IsNullOrWhiteSpace(dataDir))
        {
            DataDir = dataDir;
        }
        else
        {
            var env = Environment.GetEnvironmentVariable("SPLITROUTE_DATA");
            if (!string.IsNullOrWhiteSpace(env))
            {
                DataDir = env;
            }
            else
            {
                var programData = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "SplitRoute", "data");
                DataDir = Directory.Exists(programData) ? programData : Path.Combine(Root, "data");
            }
        }

        ConfigPath = Path.Combine(DataDir, "config.json");
        StatePath = Path.Combine(DataDir, "state.json");
        LogPath = Path.Combine(DataDir, "splitroute.log");
        TokenPath = Path.Combine(DataDir, "ipc.token");
    }

    public void EnsureDataDir() => Directory.CreateDirectory(DataDir);
}

