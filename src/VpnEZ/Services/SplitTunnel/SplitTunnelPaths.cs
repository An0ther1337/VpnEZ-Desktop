using static VpnEZ.Services.SplitTunnel.SplitTunnelInterop;
using System.IO;
using VpnEZ.Localization;

namespace VpnEZ.Services.SplitTunnel;

internal static class SplitTunnelPaths
{
    public static string ToDevicePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException(Loc.T("Path.Empty"));

        var normalized = path.Trim();
        if (normalized.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase))
            return normalized;

        if (normalized.StartsWith(@"\\?\", StringComparison.Ordinal))
            normalized = normalized[4..];

        if (normalized.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidOperationException(Loc.T("Path.Unc"));

        try
        {
            using var handle = OpenForPathQuery(normalized);
            var final = GetFinalPathNameNt(handle);
            if (!string.IsNullOrEmpty(final))
                return final;
        }
        catch (IOException)
        {

        }

        if (normalized.Length < 3 || normalized[1] != ':' || normalized[2] != '\\')
            throw new InvalidOperationException(Loc.T("Path.AbsoluteRequired"));

        var device = QueryDosDevice(normalized[..2]);
        if (string.IsNullOrEmpty(device))
            throw new InvalidOperationException(Loc.F("Path.DriveDeviceUnknown", normalized[..2]));

        return device + normalized[2..];
    }
}
