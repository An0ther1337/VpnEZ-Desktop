using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using VpnEZ.Localization;
using static VpnEZ.Services.SplitTunnel.SplitTunnelInterop;

namespace VpnEZ.Services.SplitTunnel;

internal enum SplitTunnelAdapterKind
{
    Ethernet,
    Wifi,
    Vpn,
    Loopback,
    Other,
}

internal sealed record SplitTunnelAdapter(
    string Name,
    string Description,
    uint IfIndex,
    SplitTunnelAdapterKind Kind,
    IPAddress? Ipv4,
    IPAddress? Ipv6,
    bool GatewayV4,
    bool GatewayV6,
    uint MetricV4,
    bool WindowsVpn)
{
    public bool HasAddress => Ipv4 is not null || Ipv6 is not null;

    public string Display => $"{Name} ({(Ipv4 ?? Ipv6)?.ToString() ?? Loc.T("Adapter.NoAddress")})";
}

internal static class SplitTunnelAdapters
{
    private static readonly string[] VpnWords =
    [
        "tap-windows", "wintun", "wireguard", "openvpn", "vpn", "tunnel",
        "nordlynx", "anyconnect", "fortinet", "zerotier", "tailscale", "sing-tun", "singbox", "sing-box",
    ];

    private static readonly string[] NotVpnWords =
    [
        "teredo", "6to4", "isatap", "ip-https",
    ];

    public static List<SplitTunnelAdapter> GetAdapters()
    {
        var result = new List<SplitTunnelAdapter>();

        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up)
                continue;

            IPInterfaceProperties props;
            try
            {
                props = ni.GetIPProperties();
            }
            catch (NetworkInformationException)
            {
                continue;
            }

            IPAddress? ipv4 = null;
            IPAddress? ipv6 = null;

            try
            {
                foreach (var unicast in props.UnicastAddresses)
                {
                    var address = unicast.Address;
                    if (address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        if (ipv4 is null && !IPAddress.IsLoopback(address) && !IsLinkLocalV4(address))
                            ipv4 = address;
                    }
                    else if (address.AddressFamily == AddressFamily.InterNetworkV6)
                    {
                        if (ipv6 is null && IsGlobalV6(address))
                            ipv6 = address;
                    }
                }
            }
            catch (NetworkInformationException)
            {

            }

            bool gatewayV4 = false, gatewayV6 = false;
            try
            {
                foreach (var gateway in props.GatewayAddresses)
                {
                    if (gateway.Address.AddressFamily == AddressFamily.InterNetwork)
                        gatewayV4 = true;
                    else if (gateway.Address.AddressFamily == AddressFamily.InterNetworkV6)
                        gatewayV6 = true;
                }
            }
            catch (NetworkInformationException)
            {
            }

            uint ifIndex = 0;
            try
            {
                ifIndex = (uint)props.GetIPv4Properties().Index;
            }
            catch (NetworkInformationException)
            {
                try
                {
                    ifIndex = (uint)props.GetIPv6Properties().Index;
                }
                catch (NetworkInformationException)
                {
                }
            }

            var kind = Classify(ni.NetworkInterfaceType, ni.Name, ni.Description);
            var metricV4 = ipv4 is not null ? GetInterfaceMetric(ifIndex, v6: false) : uint.MaxValue;

            result.Add(new SplitTunnelAdapter(
                ni.Name,
                ni.Description,
                ifIndex,
                kind,
                ipv4,
                ipv6,
                gatewayV4,
                gatewayV6,
                metricV4,
                ni.NetworkInterfaceType == NetworkInterfaceType.Ppp));
        }

        return result;
    }

    public static SplitTunnelAdapter? PickTunnel(IReadOnlyList<SplitTunnelAdapter> adapters)
    {
        var addressed = adapters.Where(a => a.HasAddress).ToList();
        if (addressed.Count == 0)
            return null;

        var named = addressed
            .Where(a => a.Name.StartsWith("VpnEZ_", StringComparison.OrdinalIgnoreCase))
            .OrderBy(a => a.MetricV4)
            .FirstOrDefault();
        if (named is not null)
            return named;

        var sstp = addressed
            .Where(a => a.Description.Contains("SSTP", StringComparison.OrdinalIgnoreCase))
            .OrderBy(a => a.MetricV4)
            .FirstOrDefault();
        if (sstp is not null)
            return sstp;

        var wan = addressed
            .Where(a => a.WindowsVpn && a.Description.Contains("WAN Miniport", StringComparison.OrdinalIgnoreCase))
            .OrderBy(a => a.MetricV4)
            .FirstOrDefault();
        return wan;
    }

    public static SplitTunnelAdapter? PickInternet(IReadOnlyList<SplitTunnelAdapter> adapters, SplitTunnelAdapter? tunnel)
    {
        return adapters
            .Where(a => tunnel is null || a.IfIndex != tunnel.IfIndex)
            .Where(a => a.Kind is not (SplitTunnelAdapterKind.Vpn or SplitTunnelAdapterKind.Loopback))
            .Where(a => (a.Ipv4 is not null && a.GatewayV4) || (a.Ipv6 is not null && a.GatewayV6))
            .OrderBy(a => a.GatewayV4 ? 0 : 1)
            .ThenBy(a => a.MetricV4)
            .FirstOrDefault();
    }

    public static byte[] BuildDriverAddresses(SplitTunnelAdapter? tunnel, SplitTunnelAdapter? internet)
    {
        var result = new byte[40];
        if (tunnel is null || internet is null)
            return result;

        var tunnelV4 = tunnel.Ipv4?.GetAddressBytes();
        var internetV4 = internet.GatewayV4 ? internet.Ipv4?.GetAddressBytes() : null;

        if (tunnelV4 is not null && internetV4 is not null)
        {
            tunnelV4.CopyTo(result, 0);
            internetV4.CopyTo(result, 4);
            var tunnelV6 = tunnel.Ipv6?.GetAddressBytes() ?? MapV4ToV6(tunnelV4);
            var internetV6 = MapV4ToV6(internetV4);
            tunnelV6.CopyTo(result, 8);
            internetV6.CopyTo(result, 24);
        }
        else
        {
            tunnelV4?.CopyTo(result, 0);
            internetV4?.CopyTo(result, 4);
            if (tunnel.Ipv6 is not null)
                tunnel.Ipv6.GetAddressBytes().CopyTo(result, 8);
            if (internet.GatewayV6 && internet.Ipv6 is not null)
                internet.Ipv6.GetAddressBytes().CopyTo(result, 24);
        }

        return result;
    }

    private static byte[] MapV4ToV6(byte[] v4)
    {
        var result = new byte[16];
        result[10] = 0xFF;
        result[11] = 0xFF;
        Array.Copy(v4, 0, result, 12, 4);
        return result;
    }

    private static SplitTunnelAdapterKind Classify(NetworkInterfaceType type, string name, string description)
    {
        var desc = description.ToLowerInvariant();
        bool HasWord(string word) => desc.Contains(word, StringComparison.Ordinal);

        if (type == NetworkInterfaceType.Loopback)
            return SplitTunnelAdapterKind.Loopback;
        if (NotVpnWords.Any(HasWord))
            return SplitTunnelAdapterKind.Other;

        if (type is NetworkInterfaceType.Ppp or NetworkInterfaceType.Tunnel
            || VpnWords.Any(HasWord)
            || desc.Contains("sstp", StringComparison.Ordinal)
            || desc.Contains("wan miniport", StringComparison.Ordinal)
            || name.StartsWith("VpnEZ_", StringComparison.OrdinalIgnoreCase))
            return SplitTunnelAdapterKind.Vpn;

        if (type == NetworkInterfaceType.Wireless80211)
            return SplitTunnelAdapterKind.Wifi;
        if (type is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
            or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx)
            return SplitTunnelAdapterKind.Ethernet;

        return SplitTunnelAdapterKind.Other;
    }

    private static bool IsLinkLocalV4(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes.Length == 4 && bytes[0] == 169 && bytes[1] == 254;
    }

    private static bool IsGlobalV6(IPAddress address) =>
        !IPAddress.IsLoopback(address)
        && !address.IsIPv6LinkLocal
        && !address.IsIPv6Multicast
        && !address.IsIPv6Teredo
        && !address.Equals(IPAddress.IPv6Any);

    public static uint GetInterfaceMetric(uint ifIndex, bool v6)
    {
        try
        {
            return GetRow(ifIndex, v6).Metric;
        }
        catch
        {
            return uint.MaxValue;
        }
    }

    public static bool DefaultRoutesIgnored(uint ifIndex, bool v6)
    {
        try
        {
            return GetRow(ifIndex, v6).DisableDefaultRoutes != 0;
        }
        catch
        {
            return false;
        }
    }

    public static void SetDefaultRoutesIgnored(uint ifIndex, bool v6, bool ignored)
    {
        var row = GetRow(ifIndex, v6);
        if (!v6)
            row.SitePrefixLength = 0;
        row.DisableDefaultRoutes = ignored ? (byte)1 : (byte)0;
        var error = SetIpInterfaceEntry(ref row);
        if (error != 0)
            throw new InvalidOperationException($"SetIpInterfaceEntry({ifIndex}) failed: {error}");
    }

    private static MIB_IPINTERFACE_ROW GetRow(uint ifIndex, bool v6)
    {
        if (ifIndex == 0)
            throw new InvalidOperationException(Loc.T("Adapter.UnknownIfIndex"));
        var row = new MIB_IPINTERFACE_ROW
        {
            Family = (ushort)(v6 ? AF_INET6 : AF_INET),
            InterfaceIndex = ifIndex,
        };
        var error = GetIpInterfaceEntry(ref row);
        if (error != 0)
            throw new InvalidOperationException($"GetIpInterfaceEntry({ifIndex}) failed: {error}");
        return row;
    }
}
