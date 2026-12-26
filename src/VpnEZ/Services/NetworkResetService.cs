using System.ComponentModel;
using System.Diagnostics;
using VpnEZ.Localization;

namespace VpnEZ.Services;

public class NetworkResetService
{

    public async Task<bool> ResetAsync(IProgress<string>? log = null)
    {
        log?.Report(Loc.T("Reset.Starting"));

        var script = "try { " +
                     "Restart-Service RasMan -Force -ErrorAction Stop; " +
                     "Restart-Service SstpSvc -Force -ErrorAction Stop; " +
                     "exit 0 } catch { exit 1 }";
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -WindowStyle Hidden -Command \"{script}\"",
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };

        Process? process;
        try
        {
            process = Process.Start(psi);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            log?.Report(Loc.T("Reset.CanceledUac"));
            return false;
        }
        if (process is null)
            throw new InvalidOperationException(Loc.T("Reset.PowerShellUnavailable"));

        using (process)
        {
            await process.WaitForExitAsync();
            if (process.ExitCode != 0)
                throw new InvalidOperationException(
                    Loc.F("Reset.RestartFailed", process.ExitCode));
        }

        var hungUp = RasApi.HangUpAll();
        log?.Report(hungUp > 0
            ? Loc.F("Reset.HungUpCount", hungUp)
            : Loc.T("Reset.NoConnections"));

        await Task.Delay(1500);
        await Task.Run(() => RasApi.CleanupStaleEntries("VpnEZ_"));

        log?.Report(Loc.T("Reset.Done"));
        return true;
    }
}
