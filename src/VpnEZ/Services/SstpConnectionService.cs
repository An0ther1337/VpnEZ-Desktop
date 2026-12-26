using VpnEZ.Localization;
using VpnEZ.Models;

namespace VpnEZ.Services;

public class SstpConnectionService
{
    private const string VpnUserName = "vpn";
    private const string VpnPassword = "vpn";

    private static readonly TimeSpan DialTimeout = TimeSpan.FromSeconds(45);

    private static readonly TimeSpan AbortWait = TimeSpan.FromSeconds(15);

    private readonly object _sync = new();

    private readonly SemaphoreSlim _connectGate = new(1, 1);

    private readonly SemaphoreSlim _disconnectGate = new(1, 1);

    private IntPtr _hRasConn = IntPtr.Zero;
    private string? _currentEntry;

    private Task<RasApi.RasDialResult>? _pendingDial;
    private string? _pendingEntry;

    private Task<RasApi.RasDialResult>? _abortDial;
    private Task? _abortTask;

    private readonly record struct DialOutcome(bool Canceled, RasApi.RasDialResult Result);

    public bool HasActiveConnectionOrAttempt
    {
        get
        {
            lock (_sync)
                return _hRasConn != IntPtr.Zero || _pendingDial is not null;
        }
    }

    public bool IsConnected => RasApi.IsConnected(_hRasConn);
    public VpnServer? ConnectedServer { get; private set; }

    public async Task<bool> ConnectAsync(ServerLocation location, IProgress<string>? log = null, CancellationToken ct = default)
    {
        try
        {
            await _connectGate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false;
        }

        try
        {
            await DisconnectAsync(log).ConfigureAwait(false);
            if (ct.IsCancellationRequested)
                return false;

            var otherVpn = OtherVpnDetector.Detect();
            if (otherVpn is not null)
                throw new InvalidOperationException(Loc.F("Conn.OtherVpn", otherVpn));

            var candidates = location.Servers.Where(s => s.IsReachable).ToList();
            if (candidates.Count == 0)
                candidates = location.Servers.ToList();
            if (candidates.Count == 0)
                throw new InvalidOperationException(Loc.F("Conn.NoServers", location.Country));

            var attempts = candidates.OrderBy(_ => Random.Shared.Next()).Take(3).ToList();
            Exception? lastError = null;

            foreach (var server in attempts)
            {
                if (ct.IsCancellationRequested)
                    return false;
                try
                {
                    if (await ConnectToServerAsync(server, log, ct).ConfigureAwait(false))
                    {
                        ConnectedServer = server;
                        return true;
                    }

                    return false;
                }
                catch (RasDialException ex)
                {

                    if (ct.IsCancellationRequested)
                        return false;

                    lastError = ex;
                    log?.Report(Loc.F("Conn.AttemptFailed", ex.GetReason()));

                    var win32 = (int)(ex.RasErrorCode & 0xFFFF);
                    if (win32 is 720 or 651 or 633)
                        break;

                    if (win32 == 756)
                    {

                        await Task.Run(() =>
                        {
                            RasApi.HangUpEntries("VpnEZ_");
                            RasApi.CleanupStaleEntries("VpnEZ_");
                        }).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return false;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    log?.Report(Loc.T("Conn.TryingNext"));
                }
            }

            throw new InvalidOperationException(Loc.F("Conn.AllFailed", location.Country), lastError);
        }
        finally
        {
            _connectGate.Release();
        }
    }

    private async Task<bool> ConnectToServerAsync(VpnServer server, IProgress<string>? log, CancellationToken ct)
    {
        log?.Report(Loc.T("Conn.Establishing"));
        var entryName = server.RasEntryName;

        RasApi.DeleteEntry(entryName);
        RasApi.CreateSstpEntry(entryName, FormatHost(server));

        var dialTask = Task.Run(() => RasApi.DialRaw(entryName, VpnUserName, VpnPassword));
        lock (_sync)
        {
            _pendingDial = dialTask;
            _pendingEntry = entryName;
            _abortDial = null;
            _abortTask = null;
        }

        try
        {
            var outcome = await WaitDialAsync(dialTask, entryName, ct).ConfigureAwait(false);

            if (outcome.Canceled)
            {

                lock (_sync)
                {
                    if (ReferenceEquals(_pendingDial, dialTask))
                        ClearPendingDialLocked(dialTask);
                }
                return false;
            }

            if (outcome.Result.Error != 0)
                throw new RasDialException(outcome.Result.Error, RasApi.GetErrorText(outcome.Result.Error));

            var accepted = false;
            lock (_sync)
            {
                if (ReferenceEquals(_pendingDial, dialTask))
                {
                    _hRasConn = outcome.Result.Handle;
                    _currentEntry = entryName;
                    _pendingDial = null;
                    _pendingEntry = null;
                    accepted = true;
                }
            }

            if (!accepted)
            {

                await AbortDialAsync(dialTask, entryName, null).ConfigureAwait(false);
                return false;
            }

            log?.Report(Loc.T("Conn.Connected"));
            return true;
        }
        catch
        {

            if (dialTask.IsCompleted)
                await Task.Run(() => RasApi.DeleteEntryWithRetry(entryName)).ConfigureAwait(false);
            throw;
        }
        finally
        {
            if (dialTask.IsCompleted)
            {
                lock (_sync) ClearPendingDialLocked(dialTask);
            }
            else
            {

                _ = dialTask.ContinueWith(_ =>
                {
                    lock (_sync) ClearPendingDialLocked(dialTask);
                }, TaskScheduler.Default);
            }
        }
    }

    private async Task<DialOutcome> WaitDialAsync(Task<RasApi.RasDialResult> dialTask, string entryName, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            await AbortDialAsync(dialTask, entryName, null).ConfigureAwait(false);
            return new DialOutcome(true, default);
        }

        var cancelTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = ct.Register(() => cancelTcs.TrySetResult());
        using var timeoutCts = new CancellationTokenSource();
        var timeoutTask = Task.Delay(DialTimeout, timeoutCts.Token);

        var completed = await Task.WhenAny(dialTask, timeoutTask, cancelTcs.Task).ConfigureAwait(false);
        timeoutCts.Cancel();

        if (completed == dialTask)
        {

            if (ct.IsCancellationRequested)
            {
                await AbortDialAsync(dialTask, entryName, null).ConfigureAwait(false);
                return new DialOutcome(true, default);
            }
            return new DialOutcome(false, await dialTask.ConfigureAwait(false));
        }

        if (completed == cancelTcs.Task || ct.IsCancellationRequested)
        {
            await AbortDialAsync(dialTask, entryName, null).ConfigureAwait(false);
            return new DialOutcome(true, default);
        }

        await AbortDialAsync(dialTask, entryName, null).ConfigureAwait(false);
        throw new RasDialException(651, Loc.T("Conn.TimeoutBusy"));
    }

    private Task AbortDialAsync(Task<RasApi.RasDialResult> dialTask, string entryName, IProgress<string>? log)
    {
        lock (_sync)
        {
            if (ReferenceEquals(_abortDial, dialTask) && _abortTask is not null)
                return _abortTask;
            _abortDial = dialTask;
            _abortTask = AbortDialCoreAsync(dialTask, entryName);
        }
        return _abortTask;
    }

    private async Task AbortDialCoreAsync(Task<RasApi.RasDialResult> dialTask, string entryName)
    {
        if (!dialTask.IsCompleted)
        {

            await Task.Run(() =>
            {
                if (entryName.Length > 0)
                    RasApi.HangUpEntry(entryName);
            }).ConfigureAwait(false);

            var finished = await Task.WhenAny(dialTask, Task.Delay(AbortWait)).ConfigureAwait(false);
            if (finished != dialTask)
            {

                _ = dialTask.ContinueWith(t =>
                {
                    var r = t.IsCompletedSuccessfully ? t.Result : default;
                    if (r.Error == 0 && r.Handle != IntPtr.Zero)
                    {
                        RasApi.HangUp(r.Handle);
                        Thread.Sleep(300);
                    }
                    if (entryName.Length > 0)
                        RasApi.DeleteEntryWithRetry(entryName);
                }, TaskScheduler.Default);
                return;
            }
        }

        var result = dialTask.IsCompletedSuccessfully ? dialTask.Result : default;
        await Task.Run(() =>
        {
            if (result.Error == 0 && result.Handle != IntPtr.Zero)
            {
                RasApi.HangUp(result.Handle);
                Thread.Sleep(300);
            }
            if (entryName.Length > 0)
                RasApi.DeleteEntryWithRetry(entryName);
        }).ConfigureAwait(false);
    }

    public async Task DisconnectAsync(IProgress<string>? log = null)
    {
        await _disconnectGate.WaitAsync().ConfigureAwait(false);
        try
        {
            Task<RasApi.RasDialResult>? pendingDial;
            IntPtr hRasConn;
            string? entryName;
            lock (_sync)
            {
                pendingDial = _pendingDial;
                hRasConn = _hRasConn;
                entryName = _pendingEntry ?? _currentEntry ?? ConnectedServer?.RasEntryName;
            }

            if (pendingDial is not null)
            {

                lock (_sync) ClearPendingDialLocked(pendingDial);

                log?.Report(Loc.T("Conn.Disconnecting"));
                await AbortDialAsync(pendingDial, entryName ?? string.Empty, log).ConfigureAwait(false);
            }

            if (hRasConn != IntPtr.Zero)
            {
                log?.Report(Loc.T("Conn.Disconnecting"));
                var nameForCleanup = entryName;
                await Task.Run(() =>
                {
                    RasApi.HangUp(hRasConn);
                    Thread.Sleep(300);
                    if (nameForCleanup is not null)
                        RasApi.DeleteEntryWithRetry(nameForCleanup);
                }).ConfigureAwait(false);

                lock (_sync)
                {
                    if (_hRasConn == hRasConn)
                        _hRasConn = IntPtr.Zero;
                    _currentEntry = null;
                }
            }

            await Task.Run(() =>
            {
                RasApi.HangUpEntries("VpnEZ_");
                RasApi.CleanupStaleEntries("VpnEZ_");
            }).ConfigureAwait(false);

            ConnectedServer = null;
        }
        finally
        {
            _disconnectGate.Release();
        }
    }

    private void ClearPendingDialLocked(Task<RasApi.RasDialResult> dialTask)
    {
        if (!ReferenceEquals(_pendingDial, dialTask))
            return;
        _pendingDial = null;
        _pendingEntry = null;
    }

    private static string FormatHost(VpnServer server) =>
        server.SstpPort == 443
            ? server.SstpHostName
            : $"{server.SstpHostName}:{server.SstpPort}";
}
