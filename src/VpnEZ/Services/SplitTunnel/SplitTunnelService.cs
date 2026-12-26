using System.Security.Cryptography;
using VpnEZ.Localization;
using static VpnEZ.Services.SplitTunnel.SplitTunnelInterop;
using System.IO;

namespace VpnEZ.Services.SplitTunnel;

internal enum KernelServiceState
{
    NotInstalled,
    Stopped,
    Running,
    Changing,
}

internal static class SplitTunnelService
{
    public const string ServiceName = "vpnez-split-tunnel";
    public const string DisplayName = "VpnEZ split tunnel driver (Mullvad)";
    public const string DriverFileName = "mullvad-split-tunnel.sys";
    public const string InstalledDriverFileName = "vpnez-mullvad-split-tunnel.sys";
    public const string DriverVersion = "1.3.1.0";

    public const string DriverSha256 =
        "b5c6d9a1c5b467dd82cb4fdb78aaa5314cb8df945088b4457d95d14c03061654";

    private static readonly string[] ForeignServiceNames =
    [
        "mullvad-split-tunnel",
        "AmneziaVPNSplitTunnel",
    ];

    public static string DriverFilePath =>
        Path.Combine(AppContext.BaseDirectory, "Drivers", DriverFileName);

    public static string InstalledDriverPath =>
        Path.Combine(Environment.SystemDirectory, "drivers", InstalledDriverFileName);

    public static string ComputeSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static void VerifyDriverFile(string filePath)
    {
        if (!File.Exists(filePath))
            throw new InvalidOperationException(Loc.F("Service.DriverMissing", filePath));

        var actual = ComputeSha256(filePath);
        if (!string.Equals(actual, DriverSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(Loc.F("Service.DriverHashMismatch", DriverVersion, actual));
    }

    public static string? FindForeignDriverOwner()
    {
        foreach (var name in ForeignServiceNames)
        {
            try
            {
                var state = GetServiceState(name);
                if (state is KernelServiceState.Running or KernelServiceState.Changing)
                    return name;
            }
            catch
            {

            }
        }
        return null;
    }

    public static KernelServiceState GetServiceState(string serviceName)
    {
        var scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
            throw new InvalidOperationException(
                Loc.F("Service.ScmOpenFailed", System.Runtime.InteropServices.Marshal.GetLastWin32Error()));

        try
        {
            var service = OpenServiceW(scm, serviceName, SERVICE_QUERY_STATUS);
            if (service == IntPtr.Zero)
            {
                var error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                if (error == ERROR_SERVICE_DOES_NOT_EXIST)
                    return KernelServiceState.NotInstalled;
                throw new InvalidOperationException(Loc.F("Service.OpenFailed", serviceName, error));
            }

            try
            {
                if (!QueryServiceStatus(service, out var status))
                    throw new InvalidOperationException(
                        Loc.F("Service.QueryFailed", serviceName, System.Runtime.InteropServices.Marshal.GetLastWin32Error()));

                return status.dwCurrentState switch
                {
                    SERVICE_RUNNING => KernelServiceState.Running,
                    SERVICE_STOPPED => KernelServiceState.Stopped,
                    _ => KernelServiceState.Changing,
                };
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    public static bool EnsureInstalledAndRunning(Action<string>? log = null)
    {
        var foreign = FindForeignDriverOwner();
        if (foreign is not null)
            throw new InvalidOperationException(Loc.F("Service.ForeignOwner", foreign));

        var scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT | SC_MANAGER_CREATE_SERVICE);
        if (scm == IntPtr.Zero)
        {
            var error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            throw new InvalidOperationException(
                error == ERROR_ACCESS_DENIED
                    ? Loc.T("Service.AdminRequired")
                    : Loc.F("Service.ScmOpenFailed", error));
        }

        try
        {
            var service = OpenServiceW(scm, ServiceName, SERVICE_ALL_ACCESS);
            if (service == IntPtr.Zero)
            {
                var openError = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                if (openError != ERROR_SERVICE_DOES_NOT_EXIST)
                    throw new InvalidOperationException(Loc.F("Service.OpenFailedAdmin", ServiceName, openError));

                VerifyDriverFile(DriverFilePath);
                var target = InstalledDriverPath;
                File.Copy(DriverFilePath, target, overwrite: true);
                VerifyDriverFile(target);

                service = CreateServiceW(
                    scm,
                    ServiceName,
                    DisplayName,
                    SERVICE_ALL_ACCESS,
                    SERVICE_KERNEL_DRIVER,
                    SERVICE_DEMAND_START,
                    SERVICE_ERROR_NORMAL,
                    target,
                    null,
                    IntPtr.Zero,
                    null,
                    null,
                    null);

                if (service == IntPtr.Zero)
                {
                    var createError = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                    throw new InvalidOperationException(Loc.F("Service.CreateFailed", createError));
                }

                log?.Invoke(Loc.F("Service.Installed", DriverVersion));
            }

            try
            {
                if (!QueryServiceStatus(service, out var status))
                    throw new InvalidOperationException(
                        Loc.F("Service.DriverQueryFailed", System.Runtime.InteropServices.Marshal.GetLastWin32Error()));

                if (status.dwCurrentState == SERVICE_RUNNING)
                    return true;

                if (!StartServiceW(service, 0, IntPtr.Zero))
                {
                    var startError = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                    if (startError != ERROR_SERVICE_ALREADY_RUNNING)
                        throw new InvalidOperationException(Loc.F("Service.StartFailed", startError));
                }

                var deadline = DateTime.UtcNow.AddSeconds(30);
                while (DateTime.UtcNow < deadline)
                {
                    if (QueryServiceStatus(service, out var current) && current.dwCurrentState == SERVICE_RUNNING)
                    {
                        log?.Invoke(Loc.T("Service.Started"));
                        return false;
                    }
                    Thread.Sleep(100);
                }

                throw new InvalidOperationException(Loc.T("Service.StartTimeout"));
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }

    public static void StopIfRunning()
    {
        var scm = OpenSCManagerW(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero)
            return;

        try
        {
            var service = OpenServiceW(scm, ServiceName, SERVICE_STOP | SERVICE_QUERY_STATUS);
            if (service == IntPtr.Zero)
                return;

            try
            {
                if (!QueryServiceStatus(service, out var status) || status.dwCurrentState == SERVICE_STOPPED)
                    return;

                if (!ControlService(service, SERVICE_CONTROL_STOP, out _))
                {
                    var error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                    if (error == ERROR_SERVICE_NOT_ACTIVE)
                        return;
                    throw new InvalidOperationException(Loc.F("Service.StopFailed", error));
                }

                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (DateTime.UtcNow < deadline)
                {
                    if (QueryServiceStatus(service, out var current) && current.dwCurrentState == SERVICE_STOPPED)
                        return;
                    Thread.Sleep(100);
                }

                throw new InvalidOperationException(Loc.T("Service.StopTimeout"));
            }
            finally
            {
                CloseServiceHandle(service);
            }
        }
        finally
        {
            CloseServiceHandle(scm);
        }
    }
}
