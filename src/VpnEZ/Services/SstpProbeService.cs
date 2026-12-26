using System.Net.Security;
using System.Net.Sockets;
using VpnEZ.Localization;
using VpnEZ.Models;

namespace VpnEZ.Services;

public class SstpProbeService
{
    private const int ConnectTimeoutMs = 4000;
    private const int HandshakeTimeoutMs = 5000;
    private const int MaxDegreeOfParallelism = 16;

    public async Task<int> CheckAllAsync(
        IEnumerable<VpnServer> servers,
        IProgress<string>? log = null,
        CancellationToken ct = default)
    {
        var list = servers.ToList();
        var done = 0;
        var reachable = 0;

        using var semaphore = new SemaphoreSlim(MaxDegreeOfParallelism);
        var tasks = new List<Task>(list.Count);
        foreach (var server in list)
        {
            tasks.Add(ProbeServerAsync(server, semaphore, log, list.Count, () => Interlocked.Increment(ref done), () => Interlocked.Increment(ref reachable), ct));
        }

        var all = Task.WhenAll(tasks);
        try
        {
            await all;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {

        }
        _ = all.Exception;
        return reachable;
    }

    private static async Task ProbeServerAsync(
        VpnServer server,
        SemaphoreSlim semaphore,
        IProgress<string>? log,
        int total,
        Func<int> nextDone,
        Func<int> nextReachable,
        CancellationToken ct)
    {
        await semaphore.WaitAsync(ct);
        try
        {
            server.IsReachable = await ProbeAsync(server.SstpHostName, server.SstpPort);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            server.IsReachable = false;
        }
        finally
        {
            semaphore.Release();
        }

        var current = nextDone();
        if (server.IsReachable)
            nextReachable();
        if (current % 25 == 0 || current == total)
            log?.Report(Loc.F("Probe.Checking", current, total));
    }

    public static async Task<bool> ProbeAsync(string host, int port)
    {
        try
        {
            using var tcp = new TcpClient();
            using var timeoutCts = new CancellationTokenSource(HandshakeTimeoutMs);

            var connectTask = tcp.ConnectAsync(host, port, timeoutCts.Token).AsTask();
            var timeoutTask = Task.Delay(ConnectTimeoutMs, timeoutCts.Token);
            var completed = await Task.WhenAny(connectTask, timeoutTask);
            if (completed != connectTask || !tcp.Connected)
            {

                _ = ObserveQuietly(connectTask);
                _ = ObserveQuietly(timeoutTask);
                return false;
            }

            _ = ObserveQuietly(timeoutTask);
            await connectTask;

            using var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = host,

                RemoteCertificateValidationCallback = (_, _, _, _) => true,
            }, timeoutCts.Token);

            var request =
                "SSTP_DUPLEX_POST /sra_{BA195980-CD49-458b-9E23-C84EE0ADCD75}/ HTTP/1.1\r\n" +
                $"Host: {host}:{port}\r\n" +
                $"SSTPCORRELATIONID: {{{Guid.NewGuid()}}}\r\n" +
                "Content-Length: 18446744073709551615\r\n" +
                "\r\n";
            var bytes = System.Text.Encoding.ASCII.GetBytes(request);
            await ssl.WriteAsync(bytes, timeoutCts.Token);
            await ssl.FlushAsync(timeoutCts.Token);

            var buffer = new byte[1024];
            var total = 0;
            while (total < buffer.Length)
            {
                var read = await ssl.ReadAsync(buffer.AsMemory(total), timeoutCts.Token);
                if (read == 0)
                    return false;
                total += read;

                var response = System.Text.Encoding.ASCII.GetString(buffer, 0, total);
                if (response.Contains("\r\n\r\n", StringComparison.Ordinal))
                {
                    return response.StartsWith("HTTP/1.1 200", StringComparison.Ordinal)
                           || response.StartsWith("HTTP/1.0 200", StringComparison.Ordinal);
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static async Task ObserveQuietly(Task task)
    {
        try
        {
            await task;
        }
        catch
        {

        }
    }
}
