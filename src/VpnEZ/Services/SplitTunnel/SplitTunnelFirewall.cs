using System.Runtime.InteropServices;
using VpnEZ.Localization;
using static VpnEZ.Services.SplitTunnel.SplitTunnelInterop;

namespace VpnEZ.Services.SplitTunnel;

internal static class SplitTunnelFirewall
{
    public static readonly Guid BaselineSublayer = new("7a6b1c2d-4e5f-4a6b-8c9d-0e1f2a3b4c51");
    public static readonly Guid DnsSublayer = new("7a6b1c2d-4e5f-4a6b-8c9d-0e1f2a3b4c52");

    private const ushort BaselineWeight = 0xF000;
    private const ushort DnsWeight = 0xF001;
    private const string DescriptionKey = "Firewall.Description";

    public static void EnsureSublayers()
    {
        const uint RPC_C_AUTHN_DEFAULT = 0xFFFFFFFF;
        var error = FwpmEngineOpen0(null, RPC_C_AUTHN_DEFAULT, IntPtr.Zero, IntPtr.Zero, out var engine);
        if (error != 0)
            throw new InvalidOperationException(Loc.F("Firewall.OpenFailed", error));

        try
        {
            AddSublayer(engine, BaselineSublayer, "VpnEZ split tunnel", BaselineWeight);
            AddSublayer(engine, DnsSublayer, "VpnEZ split tunnel (DNS)", DnsWeight);
        }
        finally
        {
            FwpmEngineClose0(engine);
        }
    }

    private static void AddSublayer(IntPtr engine, Guid key, string name, ushort weight)
    {
        var namePtr = Marshal.StringToHGlobalUni(name);
        var descriptionPtr = Marshal.StringToHGlobalUni(Loc.T(DescriptionKey));
        try
        {
            var sublayer = new FWPM_SUBLAYER0
            {
                subLayerKey = key,
                displayData = new FWPM_DISPLAY_DATA0 { name = namePtr, description = descriptionPtr },
                flags = 0,
                providerKey = IntPtr.Zero,
                providerData = new FWP_BYTE_BLOB { size = 0, data = IntPtr.Zero },
                weight = weight,
            };

            var error = FwpmSubLayerAdd0(engine, ref sublayer, IntPtr.Zero);
            if (error != 0 && error != FWP_E_ALREADY_EXISTS)
                throw new InvalidOperationException(Loc.F("Firewall.SublayerFailed", name, error));
        }
        finally
        {
            Marshal.FreeHGlobal(namePtr);
            Marshal.FreeHGlobal(descriptionPtr);
        }
    }
}
