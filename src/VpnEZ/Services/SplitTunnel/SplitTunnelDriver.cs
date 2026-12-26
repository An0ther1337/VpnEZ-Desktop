using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using VpnEZ.Localization;
using static VpnEZ.Services.SplitTunnel.SplitTunnelInterop;

namespace VpnEZ.Services.SplitTunnel;

internal enum DriverRunState : uint
{
    None = 0,
    Started = 1,
    Initialized = 2,
    Ready = 3,
    Engaged = 4,
    Zombie = 5,
}

internal sealed class SplitTunnelDriverException : Exception
{
    public int ErrorCode { get; }

    public SplitTunnelDriverException(string message, int errorCode, Exception? inner = null)
        : base(message, inner)
    {
        ErrorCode = errorCode;
    }
}

internal sealed class SplitTunnelDriver : IDisposable
{
    private readonly SafeFileHandle _handle;
    private bool _disposed;

    private SplitTunnelDriver(SafeFileHandle handle)
    {
        _handle = handle;
    }

    public static SplitTunnelDriver Open()
    {
        var handle = TryOpenDriverDevice(out var error);
        if (handle is null)
        {
            var message = error switch
            {
                ERROR_FILE_NOT_FOUND => Loc.T("Driver.NotLoaded"),
                ERROR_ACCESS_DENIED => Loc.T("Driver.AccessDenied"),
                _ => Loc.F("Driver.OpenFailed", error),
            };
            throw new SplitTunnelDriverException(message, error);
        }
        return new SplitTunnelDriver(handle);
    }

    public DriverRunState GetState()
    {
        var output = new byte[8];
        Ioctl(IOCTL_ST_GET_STATE, null, output);
        return (DriverRunState)BitConverter.ToUInt64(output, 0);
    }

    public void Reset() => Ioctl(IOCTL_ST_RESET, null, null);

    public void Initialize(Guid baselineSublayer, Guid dnsSublayer)
    {

        var input = new byte[32];
        baselineSublayer.ToByteArray().CopyTo(input, 0);
        dnsSublayer.ToByteArray().CopyTo(input, 16);
        Ioctl(IOCTL_ST_INITIALIZE, input, null);
    }

    public void RegisterProcesses(byte[] buffer) => Ioctl(IOCTL_ST_REGISTER_PROCESSES, buffer, null);

    public void SetConfiguration(IReadOnlyList<string> devicePaths)
    {
        if (devicePaths.Count == 0)
        {
            ClearConfiguration();
            return;
        }
        Ioctl(IOCTL_ST_SET_CONFIGURATION, BuildConfigurationBuffer(devicePaths), null);
    }

    public void ClearConfiguration() => Ioctl(IOCTL_ST_CLEAR_CONFIGURATION, null, null);

    public void RegisterAddresses(byte[] addresses40) => Ioctl(IOCTL_ST_REGISTER_IP_ADDRESSES, addresses40, null);

    public bool? QueryProcessSplit(uint pid)
    {
        var input = new byte[8];
        BitConverter.GetBytes((ulong)pid).CopyTo(input, 0);
        var output = new byte[24 + 2 * 32768];
        try
        {
            Ioctl(IOCTL_ST_QUERY_PROCESS, input, output);
            return output[16] != 0;
        }
        catch (SplitTunnelDriverException)
        {
            return null;
        }
    }

    public void Prepare(Guid baselineSublayer, Guid dnsSublayer)
    {
        var state = GetState();
        if (state == DriverRunState.Zombie)
            throw new SplitTunnelDriverException(Loc.T("Driver.Zombie"), 0);

        if (state != DriverRunState.Started)
            Reset();

        Initialize(baselineSublayer, dnsSublayer);
        RegisterProcesses(BuildProcessSnapshotBuffer());

        var after = GetState();
        if (after != DriverRunState.Ready)
            throw new SplitTunnelDriverException(Loc.F("Driver.NotReady", after), 0);
    }

    private void Ioctl(uint code, byte[]? input, byte[]? output)
    {
        var ok = TryDeviceIoControl(
            _handle,
            code,
            input,
            (uint)(input?.Length ?? 0),
            output,
            (uint)(output?.Length ?? 0),
            out _,
            out var error);

        if (!ok)
        {
            var message = error switch
            {
                1 => Loc.T("Driver.RejectedState"),
                5 => Loc.T("Driver.AccessDeniedIoctl"),
                87 => Loc.T("Driver.RejectedParams"),
                1168 => Loc.T("Driver.NotSupported"),
                _ => Loc.F("Driver.IoctlFailed", error),
            };
            throw new SplitTunnelDriverException(message, error);
        }
    }

    public static byte[] BuildConfigurationBuffer(IReadOnlyList<string> devicePaths)
    {
        const int headerSize = 16;
        const int entrySize = 16;

        var totalStrings = devicePaths.Sum(p => Encoding.Unicode.GetByteCount(p));
        var total = headerSize + entrySize * devicePaths.Count + totalStrings;
        var buffer = new byte[total];

        BitConverter.GetBytes((ulong)devicePaths.Count).CopyTo(buffer, 0);
        BitConverter.GetBytes((ulong)total).CopyTo(buffer, 8);

        var stringOffset = 0;
        for (var i = 0; i < devicePaths.Count; i++)
        {
            var entryOffset = headerSize + entrySize * i;
            var bytes = Encoding.Unicode.GetBytes(devicePaths[i]);
            BitConverter.GetBytes((ulong)stringOffset).CopyTo(buffer, entryOffset);
            BitConverter.GetBytes(checked((ushort)bytes.Length)).CopyTo(buffer, entryOffset + 8);
            bytes.CopyTo(buffer, headerSize + entrySize * devicePaths.Count + stringOffset);
            stringOffset += bytes.Length;
        }

        return buffer;
    }

    public static byte[] BuildProcessBuffer(IReadOnlyList<ProcessIdentity> processes)
    {
        const int headerSize = 16;
        const int entrySize = 32;

        var totalStrings = processes.Sum(p => Encoding.Unicode.GetByteCount(p.ImagePath));
        var total = headerSize + entrySize * processes.Count + totalStrings;
        var buffer = new byte[total];

        BitConverter.GetBytes((ulong)processes.Count).CopyTo(buffer, 0);
        BitConverter.GetBytes((ulong)total).CopyTo(buffer, 8);

        var stringsStart = headerSize + entrySize * processes.Count;
        var stringOffset = 0;
        for (var i = 0; i < processes.Count; i++)
        {
            var p = processes[i];
            var entryOffset = headerSize + entrySize * i;
            BitConverter.GetBytes((ulong)p.Pid).CopyTo(buffer, entryOffset);
            BitConverter.GetBytes((ulong)p.ParentPid).CopyTo(buffer, entryOffset + 8);
            BitConverter.GetBytes((ulong)stringOffset).CopyTo(buffer, entryOffset + 16);

            var bytes = p.ImagePath.Length == 0 ? [] : Encoding.Unicode.GetBytes(p.ImagePath);
            BitConverter.GetBytes(checked((ushort)bytes.Length)).CopyTo(buffer, entryOffset + 24);
            if (bytes.Length > 0)
                bytes.CopyTo(buffer, stringsStart + stringOffset);
            stringOffset += bytes.Length;
        }

        return buffer;
    }

    public static byte[] BuildProcessSnapshotBuffer() => BuildProcessBuffer(CaptureProcesses());

    private static List<ProcessIdentity> CaptureProcesses()
    {
        var result = new List<ProcessIdentity>();
        var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == new IntPtr(-1) || snapshot == IntPtr.Zero)
            throw new SplitTunnelDriverException(
                Loc.F("Driver.SnapshotFailed", Marshal.GetLastWin32Error()),
                Marshal.GetLastWin32Error());

        try
        {
            var entry = new PROCESSENTRY32W
            {
                dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>(),
                szExeFile = string.Empty,
            };

            if (!Process32FirstW(snapshot, ref entry))
                return result;

            do
            {
                var pid = entry.th32ProcessID;
                var parent = entry.th32ParentProcessID;
                var processHandle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (processHandle == IntPtr.Zero)
                    continue;

                try
                {
                    ulong created = 0;
                    if (GetProcessTimes(processHandle, out var creation, out _, out _, out _))
                        created = ((ulong)creation.dwHighDateTime << 32) | creation.dwLowDateTime;

                    var image = new char[1024];
                    var length = K32GetProcessImageFileNameW(processHandle, image, (uint)image.Length);
                    var path = length > 0
                        ? new string(image, 0, (int)Math.Min(length, (uint)image.Length))
                        : string.Empty;

                    result.Add(new ProcessIdentity(pid, parent, created, path));
                }
                finally
                {
                    CloseHandle(processHandle);
                }
            }
            while (Process32NextW(snapshot, ref entry));
        }
        finally
        {
            CloseHandle(snapshot);
        }

        var creationTimes = new Dictionary<uint, ulong>();
        foreach (var process in result)
            creationTimes[process.Pid] = process.Created;

        for (var i = 0; i < result.Count; i++)
        {
            var p = result[i];
            if (p.ParentPid != 0 && creationTimes.TryGetValue(p.ParentPid, out var parentCreated) && parentCreated > p.Created)
                result[i] = p with { ParentPid = 0 };
        }

        return result;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _handle.Dispose();
    }
}

internal readonly record struct ProcessIdentity(uint Pid, uint ParentPid, ulong Created, string ImagePath);
