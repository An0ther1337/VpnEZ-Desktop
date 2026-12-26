using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using VpnEZ.Models;

namespace VpnEZ.Services;

public class ServerRepository
{
    private readonly List<VpnServer> _servers = [];
    public IReadOnlyList<VpnServer> Servers => _servers;

    public int LoadFromCsv(string csv)
    {
        var parsed = ParseCsv(csv);
        _servers.Clear();
        _servers.AddRange(parsed);
        return _servers.Count;
    }

    public List<ServerLocation> GroupByLocation() =>
        _servers
            .GroupBy(s => (s.CountryLong, s.CountryShort))
            .Select(g =>
            {
                var servers = g.OrderByDescending(s => s.Score).ToList();
                var location = new ServerLocation
                {
                    Country = g.Key.CountryLong,
                    CountryCode = g.Key.CountryShort,
                };
                foreach (var s in servers)
                    location.Servers.Add(s);
                return location;
            })
            .OrderBy(l => l.Country, StringComparer.CurrentCulture)
            .ToList();

    internal static List<VpnServer> ParseCsv(string csv)
    {
        var result = new List<VpnServer>();
        using var reader = new StringReader(csv);

        string? header = null;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.Length == 0)
                continue;

            if (line.StartsWith("*", StringComparison.Ordinal))
                continue;

            if (header is null)
            {
                header = line;
                continue;
            }

            var fields = ParseCsvLine(line);
            if (fields.Count != 15)
                continue;

            VpnServer server;
            try
            {
                var (sstpHost, sstpPort) = GetSstpEndpoint(fields[0], fields[14]);
                server = new VpnServer
                {
                    HostName = fields[0],
                    Ip = fields[1],
                    Score = ParseLong(fields[2]),
                    Ping = (int)ParseLong(fields[3]),
                    Speed = ParseLong(fields[4]),
                    CountryLong = fields[5],
                    CountryShort = fields[6],
                    NumVpnSessions = (int)ParseLong(fields[7]),
                    OpenVpnConfigBase64 = fields[14],
                    SstpHostName = sstpHost,
                    SstpPort = sstpPort,
                };
            }
            catch (FormatException)
            {
                continue;
            }

            if (server.Ip.Length == 0 || server.CountryLong.Length == 0 || server.SstpHostName.Length == 0)
                continue;

            result.Add(server);
        }

        return result
            .GroupBy(s => s.Ip)
            .Select(g => g.First())
            .ToList();
    }

    private static long ParseLong(string value) =>
        long.Parse(value, CultureInfo.InvariantCulture);

    private static (string Host, int Port) GetSstpEndpoint(string hostName, string openVpnConfigBase64)
    {

        var match = Regex.Match(hostName, @"(?:public-)?vpn(\d+)$");
        if (!match.Success)
            return (string.Empty, 443);

        var port = 443;
        try
        {
            var config = Encoding.UTF8.GetString(Convert.FromBase64String(openVpnConfigBase64));
            var remote = Regex.Match(config, @"^remote\s+\S+\s+(\d+)", RegexOptions.Multiline);
            if (remote.Success)
                port = int.Parse(remote.Groups[1].Value, CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {

        }

        return ($"vpn{match.Groups[1].Value}.opengw.net", port);
    }

    private static List<string> ParseCsvLine(string line)
    {
        var fields = new List<string>(16);
        var current = new System.Text.StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    current.Append(c);
                }
            }
            else if (c == '"')
            {
                inQuotes = true;
            }
            else if (c == ',')
            {
                fields.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        fields.Add(current.ToString());
        return fields;
    }
}
