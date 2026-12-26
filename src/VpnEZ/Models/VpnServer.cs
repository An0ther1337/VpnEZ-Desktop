namespace VpnEZ.Models;

public class VpnServer
{
    public required string HostName { get; init; }
    public required string Ip { get; init; }
    public long Score { get; init; }
    public int Ping { get; init; }
    public long Speed { get; init; }
    public required string CountryLong { get; init; }
    public required string CountryShort { get; init; }
    public int NumVpnSessions { get; init; }
    public string OpenVpnConfigBase64 { get; init; } = string.Empty;

    public string SstpHostName { get; init; } = string.Empty;

    public int SstpPort { get; init; } = 443;

    public bool IsReachable { get; set; }

    public string RasEntryName => $"VpnEZ_{SstpHostName}";
}
