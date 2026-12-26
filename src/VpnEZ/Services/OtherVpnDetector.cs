using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using VpnEZ.Localization;

namespace VpnEZ.Services;

public static class OtherVpnDetector
{

    private static readonly Regex VpnAdapterPattern = new(
        @"\btun\b|\btap\b|wintun|wireguard|openvpn|softether|winsock|sing-?tun|wan miniport \((sstp|pptp|l2tp|ikev2)\)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string? Detect() =>
        DetectCore(GetUpVpnAdapters(), ReadSystemProxy());

    public static string? DetectCore(string[] upVpnAdapters, (bool Enabled, string Server) proxy)
    {
        if (upVpnAdapters.Length > 0)
            return Loc.F("OtherVpn.Adapter", upVpnAdapters[0]);

        if (proxy.Enabled && IsLocalProxyAddress(proxy.Server))
            return Loc.F("OtherVpn.Proxy", proxy.Server);

        return null;
    }

    public static string[] GetUpVpnAdapters()
    {
        var result = new List<string>();
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up)
                continue;
            if (VpnAdapterPattern.IsMatch(adapter.Description))
                result.Add(adapter.Description);
        }
        return result.ToArray();
    }

    private static (bool Enabled, string Server) ReadSystemProxy()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            var enabled = key?.GetValue("ProxyEnable") is int i && i != 0;
            var server = key?.GetValue("ProxyServer") as string ?? string.Empty;
            return (enabled, server);
        }
        catch
        {

            return (false, string.Empty);
        }
    }

    private static bool IsLocalProxyAddress(string proxyServer) =>
        proxyServer.Contains("127.0.0.1", StringComparison.Ordinal) ||
        proxyServer.Contains("localhost", StringComparison.OrdinalIgnoreCase) ||
        proxyServer.Contains("[::1]", StringComparison.Ordinal);
}
