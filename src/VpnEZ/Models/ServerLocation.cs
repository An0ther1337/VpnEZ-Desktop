using System.Collections.ObjectModel;
using VpnEZ.Localization;
using VpnEZ.Models;

namespace VpnEZ.Models;

public class ServerLocation
{
    public required string Country { get; init; }
    public required string CountryCode { get; init; }
    public ObservableCollection<VpnServer> Servers { get; } = new();

    public int ServerCount => Servers.Count;
    public int ReachableCount { get; set; }

    public override string ToString() =>
        ReachableCount > 0
            ? Loc.F("Location.Available", Country, ReachableCount, ServerCount)
            : $"{Country} ({ServerCount})";
}
