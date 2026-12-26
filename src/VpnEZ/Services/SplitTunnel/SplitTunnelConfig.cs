using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace VpnEZ.Services.SplitTunnel;

public sealed class SplitTunnelConfig
{
    public bool Enabled { get; set; }

    public List<string> Exclusions { get; set; } = [];
}

public sealed class SplitTunnelStatus
{
    public string Phase { get; set; } = "Stopped";

    public string Message { get; set; } = string.Empty;

    public string Tunnel { get; set; } = string.Empty;

    public string Internet { get; set; } = string.Empty;

    public int Configured { get; set; }

    public string[] Log { get; set; } = [];

    public DateTime UpdatedAt { get; set; }
}

public static class SplitTunnelFiles
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string AppDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VpnEZ");

    public static string ConfigPath => Path.Combine(AppDataDirectory, "split-tunnel.json");

    public static string StatusPath => Path.Combine(AppDataDirectory, "split-tunnel-status.json");

    public static string AgentLogPath => Path.Combine(AppDataDirectory, "split-tunnel-agent.log");

    public static SplitTunnelConfig LoadConfig(string? path = null)
    {
        path ??= ConfigPath;
        try
        {
            if (!File.Exists(path))
                return new SplitTunnelConfig();
            var json = File.ReadAllText(path, Encoding.UTF8);
            var config = JsonSerializer.Deserialize<SplitTunnelConfig>(json, JsonOptions) ?? new SplitTunnelConfig();
            config.Exclusions ??= [];
            config.Exclusions = config.Exclusions
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => p.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            return config;
        }
        catch
        {
            return new SplitTunnelConfig();
        }
    }

    public static void SaveConfig(SplitTunnelConfig config, string? path = null)
    {
        path ??= ConfigPath;
        AtomicWriteAllText(path, JsonSerializer.Serialize(config, JsonOptions));
    }

    public static SplitTunnelStatus? LoadStatus(string? path = null)
    {
        path ??= StatusPath;
        try
        {
            if (!File.Exists(path))
                return null;
            var json = File.ReadAllText(path, Encoding.UTF8);
            return JsonSerializer.Deserialize<SplitTunnelStatus>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public static void SaveStatus(SplitTunnelStatus status, string? path = null)
    {
        path ??= StatusPath;
        try
        {
            AtomicWriteAllText(path, JsonSerializer.Serialize(status, JsonOptions));
        }
        catch
        {

        }
    }

    private static void AtomicWriteAllText(string path, string text)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var temp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(temp, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(temp, path, overwrite: true);
    }
}
