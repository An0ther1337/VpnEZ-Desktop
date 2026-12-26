using System.Net;
using System.Net.Http;
using VpnEZ.Localization;
using VpnEZ.Models;

namespace VpnEZ.Services;

public class VpnGateApiClient
{
    private static readonly (string Name, string Url)[] Sources =
    [
        ("Source.Primary", "https://rainsstory.github.io/vpngate-mirror/api/iphone/"),
        ("Source.Backup", "https://cdn.jsdelivr.net/gh/GeorgeXie2333/vpngate-list-mirror@latest/data/vpngate.csv"),
        ("Source.Backup2", "https://download.vpngate.jp/api/iphone/"),
    ];

    private const int RequestTimeoutSeconds = 60;

    public async Task<(string Csv, string SourceName)> FetchCsvAsync(IProgress<string>? log = null, CancellationToken ct = default)
    {
        var exceptions = new List<Exception>();

        foreach (var (nameKey, url) in Sources)
        {
            var name = Loc.T(nameKey);
            try
            {
                log?.Report(Loc.F("Api.Loading", name));
                var csv = await DownloadAsync(url, ct);
                log?.Report(Loc.F("Api.Loaded", name, csv.Length));
                return (csv, name);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                log?.Report(Loc.F("Api.SourceUnavailable", name, ex.Message));
                exceptions.Add(ex);
            }
        }

        throw new AggregateException(Loc.T("Api.AllUnavailable"), exceptions);
    }

    private static async Task<string> DownloadAsync(string url, CancellationToken ct)
    {
        using var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(RequestTimeoutSeconds),
        };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(RequestTimeoutSeconds) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("VpnEZ/0.1");

        try
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {

            throw new TimeoutException(Loc.F("Api.Timeout", url, RequestTimeoutSeconds));
        }
    }
}
