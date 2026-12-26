using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.IO;
using VpnEZ.Localization;

namespace VpnEZ.Services.SplitTunnel;

public sealed class SplitTunnelController
{
    private readonly object _gate = new();
    private Process? _agent;

    public SplitTunnelConfig LoadConfig() => SplitTunnelFiles.LoadConfig();

    public void SaveConfig(SplitTunnelConfig config) => SplitTunnelFiles.SaveConfig(config);

    public SplitTunnelStatus? ReadStatus() => SplitTunnelFiles.LoadStatus();

    public bool IsAgentRunning
    {
        get
        {
            lock (_gate)
            {
                try
                {
                    return _agent is { HasExited: false };
                }
                catch
                {
                    return false;
                }
            }
        }
    }

    public async Task<bool> EnsureAgentRunningAsync(Action<string>? log = null)
    {
        var config = LoadConfig();
        if (!config.Enabled || config.Exclusions.Count == 0)
            return false;
        if (IsAgentRunning)
            return true;

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        void LogSafe(string message)
        {
            if (log is null)
                return;
            if (dispatcher is null || dispatcher.CheckAccess())
                log(message);
            else
                dispatcher.BeginInvoke(() => log(message));
        }

        return await Task.Run(() => StartAgent(LogSafe));
    }

    private bool StartAgent(Action<string>? log)
    {
        lock (_gate)
        {
            try
            {
                if (_agent is { HasExited: false })
                    return true;
            }
            catch
            {

            }

            try
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe))
                {
                    log?.Invoke(Loc.T("Agent.ExePathUnknown"));
                    return false;
                }

                var entryAssembly = Assembly.GetEntryAssembly()?.Location ?? string.Empty;
                var prefix = string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase)
                             && !string.IsNullOrEmpty(entryAssembly)
                    ? $"\"{entryAssembly}\" "
                    : string.Empty;

                var arguments =
                    $"{prefix}{SplitTunnelAgent.Argument} \"{SplitTunnelFiles.ConfigPath}\" \"{SplitTunnelFiles.StatusPath}\" \"{SplitTunnelFiles.AgentLogPath}\" {Environment.ProcessId}";

                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = arguments,
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = AppContext.BaseDirectory,
                };

                _agent = Process.Start(psi);
                if (_agent is null)
                {
                    log?.Invoke(Loc.T("Agent.StartFailedWindows"));
                    return false;
                }

                log?.Invoke(Loc.T("Agent.Started"));
                return true;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                log?.Invoke(Loc.T("Agent.StartCanceledUac"));
            }
            catch (Exception ex)
            {
                log?.Invoke(Loc.F("Agent.StartFailed", ex.Message));
            }

            return false;
        }
    }
}
