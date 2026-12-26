using VpnEZ.Localization;
using VpnEZ.Services.SplitTunnel;

namespace VpnEZ;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {

        Loc.Initialize();

        if (args.Length > 0 && string.Equals(args[0], SplitTunnelAgent.Argument, StringComparison.Ordinal))
            return SplitTunnelAgent.Run(args);

        var app = new App();
        app.InitializeComponent();
        app.Run();
        return 0;
    }
}
