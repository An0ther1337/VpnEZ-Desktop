using System.Diagnostics;
using System.IO;
using System.Text;
using VpnEZ.Localization;

namespace VpnEZ.Services.SplitTunnel;

public static class SplitTunnelAgent
{
    public const string Argument = "--split-agent";

    public static int Run(string[] args)
    {
        if (args.Length < 5
            || !string.Equals(args[0], Argument, StringComparison.Ordinal)
            || !int.TryParse(args[4], out var parentPid))
        {
            return 2;
        }

        var configPath = args[1];
        var statusPath = args[2];
        var logPath = args[3];

        using var mutex = new Mutex(false, @"Local\VpnEZ.SplitTunnel.Agent");
        var owned = false;
        try
        {
            owned = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            owned = true;
        }

        if (!owned)
            return 0;

        try
        {
            Process? parent = null;
            try
            {
                parent = Process.GetProcessById(parentPid);
            }
            catch (ArgumentException)
            {
            }

            if (parent is null)
                return 0;

            var worker = new AgentWorker(configPath, statusPath, logPath, parent);
            return worker.Run();
        }
        finally
        {
            if (owned)
            {
                try
                {
                    mutex.ReleaseMutex();
                }
                catch
                {

                }
            }
        }
    }

    private sealed class AgentWorker
    {
        private const int MaxRecentLog = 25;
        private const int PollIntervalMs = 500;

        private readonly string _configPath;
        private readonly string _statusPath;
        private readonly string _logPath;
        private readonly Process _parent;
        private readonly Queue<string> _recentLog = new();

        private SplitTunnelDriver? _driver;
        private List<string> _appliedPaths = [];
        private List<string> _wantedPaths = [];
        private List<string> _lastExclusions = [];
        private byte[]? _appliedAddresses;
        private List<(uint IfIndex, bool V6)> _openedRoutes = [];
        private string? _lastError;
        private string? _lastSkippedMessage;

        private string _phase = "Starting";
        private string _message = Loc.T("Agent.Starting");
        private string _tunnel = string.Empty;
        private string _internet = string.Empty;
        private int _configured;
        private bool _dirty = true;
        private DateTime _lastPublishUtc = DateTime.MinValue;

        public AgentWorker(string configPath, string statusPath, string logPath, Process parent)
        {
            _configPath = configPath;
            _statusPath = statusPath;
            _logPath = logPath;
            _parent = parent;
        }

        public int Run()
        {
            try
            {
                try
                {
                    var dir = Path.GetDirectoryName(_logPath);
                    if (!string.IsNullOrEmpty(dir))
                        Directory.CreateDirectory(dir);
                    File.WriteAllText(_logPath, string.Empty, Encoding.UTF8);
                }
                catch
                {

                }

                Log(Loc.T("Agent.WorkerStarted"));
                PublishStatus();

                while (true)
                {
                    if (!IsParentAlive())
                    {
                        Log(Loc.T("Agent.ParentClosed"));
                        break;
                    }

                    var config = SplitTunnelFiles.LoadConfig(_configPath);
                    if (!config.Enabled || config.Exclusions.Count == 0)
                    {
                        Log(Loc.T("Agent.ExclusionsOff"));
                        SetStatus("Stopped", Loc.T("Exclusions.Disabled"));
                        break;
                    }

                    try
                    {
                        Sync(config);
                        _lastError = null;
                    }
                    catch (Exception ex)
                    {
                        if (!string.Equals(_lastError, ex.Message, StringComparison.Ordinal))
                        {
                            Log(Loc.F("Main.ErrorPrefix", ex.Message));
                            _lastError = ex.Message;
                        }
                        SetStatus("Error", ex.Message);
                        ReleaseDriver();
                    }

                    if ((DateTime.UtcNow - _lastPublishUtc).TotalMilliseconds >= 1000)
                        _dirty = true;
                    PublishStatus();
                    Thread.Sleep(PollIntervalMs);
                }
            }
            catch (Exception ex)
            {
                Log(Loc.F("Agent.CriticalError", ex.Message));
                SetStatus("Error", ex.Message);
            }
            finally
            {
                try
                {
                    CloseRoutes(keepIfIndex: null, tunnelUp: TunnelStillUp());
                }
                catch (Exception ex)
                {
                    Log(Loc.F("Agent.RoutesRestoreFailed", ex.Message));
                }

                ReleaseDriver();
                try
                {
                    if (SplitTunnelService.GetServiceState(SplitTunnelService.ServiceName) == KernelServiceState.Running)
                    {
                        if (DriverReadyForUnload())
                            SplitTunnelService.StopIfRunning();
                        else
                            Log(Loc.T("Agent.UnsafeUnload"));
                    }
                }
                catch (Exception ex)
                {
                    Log(Loc.F("Agent.UnloadFailed", ex.Message));
                }

                _tunnel = string.Empty;
                _internet = string.Empty;
                _configured = 0;
                _dirty = true;
                SetStatus("Stopped", string.Empty);
                PublishStatus();
            }

            return 0;
        }

        private bool IsParentAlive()
        {
            try
            {
                return !_parent.HasExited;
            }
            catch
            {
                return false;
            }
        }

        private bool TunnelStillUp()
        {
            try
            {
                return SplitTunnelAdapters.PickTunnel(SplitTunnelAdapters.GetAdapters()) is not null;
            }
            catch
            {
                return false;
            }
        }

        private void Sync(SplitTunnelConfig config)
        {
            if (_driver is null)
                AttachDriver();

            var driver = _driver!;

            if (!config.Exclusions.SequenceEqual(_lastExclusions, StringComparer.OrdinalIgnoreCase))
            {
                _lastExclusions = config.Exclusions.ToList();
                var converted = new List<string>();
                var skipped = new List<string>();
                foreach (var exe in _lastExclusions)
                {
                    try
                    {
                        converted.Add(SplitTunnelPaths.ToDevicePath(exe));
                    }
                    catch (Exception ex)
                    {
                        skipped.Add($"{exe} ({ex.Message})");
                    }
                }

                _wantedPaths = converted.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.Ordinal).ToList();

                var skippedMessage = skipped.Count == 0
                    ? null
                    : Loc.F("Agent.PathPrepareFailed", string.Join("; ", skipped));
                if (!string.Equals(skippedMessage, _lastSkippedMessage, StringComparison.Ordinal))
                {
                    _lastSkippedMessage = skippedMessage;
                    if (skippedMessage is not null)
                        Log(skippedMessage);
                }
            }

            if (!_wantedPaths.SequenceEqual(_appliedPaths, StringComparer.Ordinal))
            {
                driver.SetConfiguration(_wantedPaths);
                _appliedPaths = _wantedPaths.ToList();
                if (_appliedPaths.Count == 0)
                    Log(Loc.T("Agent.ConfigCleared"));
                else
                    Log(Loc.F("Agent.PathsSent", _appliedPaths.Count));
            }

            var adapters = SplitTunnelAdapters.GetAdapters();
            var tunnel = SplitTunnelAdapters.PickTunnel(adapters);
            var internet = SplitTunnelAdapters.PickInternet(adapters, tunnel);

            var addresses = SplitTunnelAdapters.BuildDriverAddresses(tunnel, internet);
            if (_appliedAddresses is null || !_appliedAddresses.AsSpan().SequenceEqual(addresses))
            {
                driver.RegisterAddresses(addresses);
                _appliedAddresses = addresses;
            }

            _tunnel = tunnel?.Display ?? string.Empty;
            _internet = internet?.Display ?? string.Empty;
            _configured = _appliedPaths.Count;

            if (tunnel is not null && internet is not null && _appliedPaths.Count > 0)
            {
                CloseRoutes(keepIfIndex: internet.IfIndex, tunnelUp: true);
                OpenRoutes(internet);
            }
            else
            {
                CloseRoutes(keepIfIndex: null, tunnelUp: tunnel is not null);
            }

            var state = driver.GetState();
            switch (state)
            {
                case DriverRunState.Engaged:
                    SetStatus(
                        "Engaged",
                        _appliedPaths.Count == 1
                            ? Loc.T("Agent.ActiveOne")
                            : Loc.F("Agent.ActiveMany", _appliedPaths.Count));
                    break;

                case DriverRunState.Ready:
                    if (_appliedPaths.Count == 0)
                        SetStatus("Ready", Loc.T("Agent.ReadyEmpty"));
                    else if (tunnel is null)
                        SetStatus("Ready", Loc.T("Agent.ReadyNoVpn"));
                    else if (internet is null)
                        SetStatus("Ready", Loc.T("Agent.ReadyNoInternet"));
                    else
                        SetStatus("Ready", Loc.T("Agent.ReadyWaiting"));
                    break;

                case DriverRunState.Zombie:
                    throw new InvalidOperationException(Loc.T("Driver.Zombie"));

                default:
                    throw new InvalidOperationException(Loc.F("Agent.UnexpectedState", state));
            }
        }

        private void AttachDriver()
        {
            var serviceRunning = false;
            try
            {
                serviceRunning = SplitTunnelService.GetServiceState(SplitTunnelService.ServiceName) == KernelServiceState.Running;
            }
            catch
            {

            }

            if (!serviceRunning)
                SplitTunnelService.EnsureInstalledAndRunning(Log);

            SplitTunnelFirewall.EnsureSublayers();

            var driver = SplitTunnelDriver.Open();
            try
            {
                driver.Prepare(SplitTunnelFirewall.BaselineSublayer, SplitTunnelFirewall.DnsSublayer);
            }
            catch
            {
                try
                {
                    driver.Reset();
                }
                catch
                {

                }
                driver.Dispose();
                throw;
            }

            _driver = driver;
            _appliedPaths = [];
            _appliedAddresses = null;
            Log(Loc.T("Agent.ConnectedToDriver"));
        }

        private bool DriverReadyForUnload()
        {
            try
            {
                using var device = SplitTunnelDriver.Open();
                var state = device.GetState();
                if (state == DriverRunState.Started)
                    return true;
                if (state == DriverRunState.Zombie)
                    return false;
                device.Reset();
                return device.GetState() == DriverRunState.Started;
            }
            catch (SplitTunnelDriverException ex) when (ex.ErrorCode == SplitTunnelInterop.ERROR_FILE_NOT_FOUND)
            {
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void ReleaseDriver()
        {
            if (_driver is null)
                return;

            var driver = _driver;
            _driver = null;
            try
            {
                driver.Reset();
            }
            catch (Exception ex)
            {
                Log(Loc.F("Agent.DriverResetFailed", ex.Message));
            }
            finally
            {
                driver.Dispose();
            }

            _appliedPaths = [];
            _appliedAddresses = null;
            _configured = 0;
        }

        private void OpenRoutes(SplitTunnelAdapter internet)
        {
            var families = new[]
            {
                (V6: false, Usable: internet.Ipv4 is not null && internet.GatewayV4),
                (V6: true, Usable: internet.Ipv6 is not null && internet.GatewayV6),
            };

            foreach (var (v6, usable) in families)
            {
                if (!usable || internet.IfIndex == 0)
                    continue;

                var key = (internet.IfIndex, v6);
                try
                {
                    if (!SplitTunnelAdapters.DefaultRoutesIgnored(internet.IfIndex, v6))
                        continue;

                    SplitTunnelAdapters.SetDefaultRoutesIgnored(internet.IfIndex, v6, false);
                    if (!_openedRoutes.Contains(key))
                        _openedRoutes.Add(key);
                    Log(Loc.F("Agent.RoutesRestored", internet.Name, v6 ? "IPv6" : "IPv4"));
                }
                catch (Exception ex)
                {
                    Log(Loc.F("Agent.DirectRouteEnableFailed", internet.Name, ex.Message));
                }
            }
        }

        private void CloseRoutes(uint? keepIfIndex, bool tunnelUp)
        {
            if (_openedRoutes.Count == 0)
                return;

            var kept = new List<(uint IfIndex, bool V6)>();
            foreach (var key in _openedRoutes)
            {
                if (keepIfIndex.HasValue && key.IfIndex == keepIfIndex.Value)
                {
                    kept.Add(key);
                    continue;
                }

                if (!tunnelUp)
                    continue;

                try
                {
                    SplitTunnelAdapters.SetDefaultRoutesIgnored(key.IfIndex, key.V6, true);
                }
                catch (Exception ex)
                {
                    Log(Loc.F("Agent.RouteFlagRestoreFailed", key.IfIndex, ex.Message));
                }
            }

            _openedRoutes = kept;
        }

        private void SetStatus(string phase, string message)
        {
            if (_phase == phase && _message == message)
                return;
            _phase = phase;
            _message = message;
            _dirty = true;
        }

        private void Log(string message)
        {
            var line = $"{DateTime.Now:HH:mm:ss}  {message}";
            _recentLog.Enqueue(line);
            while (_recentLog.Count > MaxRecentLog)
                _recentLog.Dequeue();

            try
            {
                File.AppendAllText(_logPath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch
            {

            }

            _dirty = true;
            PublishStatus();
        }

        private void PublishStatus()
        {
            if (!_dirty)
                return;
            _dirty = false;
            _lastPublishUtc = DateTime.UtcNow;

            var status = new SplitTunnelStatus
            {
                Phase = _phase,
                Message = _message,
                Tunnel = _tunnel,
                Internet = _internet,
                Configured = _configured,
                Log = _recentLog.ToArray(),
                UpdatedAt = DateTime.Now,
            };
            SplitTunnelFiles.SaveStatus(status, _statusPath);
        }
    }
}
