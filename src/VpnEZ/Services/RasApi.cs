using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using VpnEZ.Localization;

namespace VpnEZ.Services;

internal static class RasApi
{
    private const int Ras_MaxEntryName = 256;
    private const int Ras_MaxPhoneNumber = 128;

    private const int RasE_Success = 0;

    private static readonly string PhonebookPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Microsoft", "Network", "Connections", "Pbk", "rasphone.pbk");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
    private struct RASCONN
    {
        public uint dwSize;
        public IntPtr hrasconn;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = Ras_MaxEntryName + 1)]
        public string szEntryName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 17)]
        public string szDeviceType;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 129)]
        public string szDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szPhonebook;
        public uint dwSubEntry;
        public Guid guidId;
        public uint dwFlags;
        public ulong luid;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] tail;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RASCONNSTATUS
    {
        public uint dwSize;
        public int rasconnstate;
        public uint dwError;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 17)]
        public string szDeviceType;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 129)]
        public string szDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = Ras_MaxPhoneNumber + 1)]
        public string szPhoneNumber;
    }

    [DllImport("rasapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RasSetEntryPropertiesW(
        string? phonebook, string entryName, byte[] entry, uint entrySize, byte[]? deviceInfo, uint deviceInfoSize);

    [DllImport("rasapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RasGetEntryPropertiesW(
        string? phonebook, string entryName, byte[]? entry, ref uint entrySize, byte[]? deviceInfo, ref uint deviceInfoSize);

    [DllImport("rasapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RasDeleteEntryW(string? phonebook, string entryName);

    [DllImport("rasapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RasGetConnectStatus(IntPtr hRasConn, ref RASCONNSTATUS status);

    [DllImport("rasapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RasEnumConnections(
        RASCONN[]? connections, ref uint bufferSize, out uint count);

    [DllImport("rasapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RasEnumEntriesW(
        string? reserved, string? phonebook, byte[]? entryNames, ref uint bufferSize, out uint count);

    [DllImport("rasapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RasDialW(
        IntPtr extensions, string? phonebook, ref RASDIALPARAMS parameters,
        uint notifierType, IntPtr notifier, out IntPtr hRasConn);

    [DllImport("rasapi32.dll", SetLastError = true)]
    private static extern uint RasHangUp(IntPtr hRasConn);

    [DllImport("rasapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RasGetErrorStringW(uint errorCode, StringBuilder buffer, int bufferSize);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
    private struct RASDIALPARAMS
    {
        public uint dwSize;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)] public string szEntryName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 129)] public string szPhoneNumber;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 129)] public string szCallbackNumber;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)] public string szUserName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)] public string szPassword;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 16)] public string szDomain;
        public uint dwSubEntry;
        public UIntPtr dwCallbackId;
        public uint dwIfIndex;
    }

    internal readonly record struct RasDialResult(uint Error, IntPtr Handle);

    internal static RasDialResult DialRaw(string entryName, string userName, string password)
    {
        var parameters = new RASDIALPARAMS
        {
            dwSize = (uint)Marshal.SizeOf<RASDIALPARAMS>(),
            szEntryName = entryName,
            szPhoneNumber = string.Empty,
            szCallbackNumber = string.Empty,
            szUserName = userName,
            szPassword = password,
            szDomain = string.Empty,
            dwSubEntry = 0,
            dwCallbackId = UIntPtr.Zero,
            dwIfIndex = 0,
        };

        var result = RasDialW(IntPtr.Zero, PhonebookPath, ref parameters, 0, IntPtr.Zero, out var hRasConn);
        return result == RasE_Success
            ? new RasDialResult(0, hRasConn)
            : new RasDialResult(result, IntPtr.Zero);
    }

    public static IntPtr Dial(string entryName, string userName, string password)
    {
        var result = DialRaw(entryName, userName, password);
        if (result.Error != RasE_Success)
        {

            throw new RasDialException(result.Error, GetErrorText(result.Error));
        }

        return result.Handle;
    }

    public static void HangUp(IntPtr hRasConn)
    {
        if (hRasConn != IntPtr.Zero)
            RasHangUp(hRasConn);
    }

    private static uint? _entrySize;

    private const uint MinFullEntrySize = 6724;

    private const uint ReferenceEntrySize = 6724;

    private static uint? _rasConnSize;

    private static uint RasConnSize
    {
        get
        {
            if (!_rasConnSize.HasValue)
            {

                uint size = 0, count = 0;
                RasEnumConnections(null, ref size, out count);
                _rasConnSize = size > 0 ? size : (uint)Marshal.SizeOf<RASCONN>();
            }
            return _rasConnSize.Value;
        }
    }

    private static uint GetEntrySize()
    {
        if (_entrySize.HasValue)
            return _entrySize.Value;

        foreach (var name in EnumEntryNames())
        {
            uint size = 0, devSize = 0;
            RasGetEntryPropertiesW(PhonebookPath, name, null, ref size, null, ref devSize);
            if (size >= MinFullEntrySize)
            {
                _entrySize = size;
                return size;
            }
        }

        for (var size = ReferenceEntrySize; size <= ReferenceEntrySize + 256; size += 4)
        {
            var entry = new byte[size];
            FillSstpEntry(entry, "VpnEZ_Bootstrap", "vpn258254532.opengw.net:1548");
            if (RasSetEntryPropertiesW(PhonebookPath, "VpnEZ_Bootstrap", entry, size, null, 0) == RasE_Success)
            {
                RasDeleteEntryW(PhonebookPath, "VpnEZ_Bootstrap");
                _entrySize = size;
                return size;
            }
        }

        throw new InvalidOperationException(Loc.T("Ras.EntrySizeError"));
    }

    public static void CreateSstpEntry(string entryName, string host)
    {
        var size = GetEntrySize();
        var buf = new byte[size];
        FillSstpEntry(buf, entryName, host);

        var result = RasSetEntryPropertiesW(PhonebookPath, entryName, buf, size, null, 0);
        if (result != RasE_Success)
            throw new Win32Exception((int)result, $"RasSetEntryProperties failed: {result} ({GetErrorText(result)})");
    }

    private static void WriteUnicode(byte[] buffer, int offset, string value, int maxChars)
    {
        var bytes = Encoding.Unicode.GetBytes(value + "\0");
        var max = maxChars * 2;
        if (bytes.Length > max)
            bytes = bytes[..max];
        Array.Copy(bytes, 0, buffer, offset, bytes.Length);
        for (var i = offset + bytes.Length; i < offset + max; i++)
            buffer[i] = 0;
    }

    private static void FillSstpEntry(byte[] buf, string entryName, string host)
    {
        var size = (uint)buf.Length;
        BitConverter.GetBytes(size).CopyTo(buf, 0);
        BitConverter.GetBytes(0x27001D10u).CopyTo(buf, 4);
        WriteUnicode(buf, 38, host, 129);
        WriteUnicode(buf, 1892, "vpn", 17);
        WriteUnicode(buf, 1926, "WAN Miniport (SSTP)", 129);
        WriteUnicode(buf, 1964, "VPN1-0", 8);
        if (size >= 6724)
        {
            BitConverter.GetBytes(12u).CopyTo(buf, 324);
            BitConverter.GetBytes(1u).CopyTo(buf, 328);
            BitConverter.GetBytes(1u).CopyTo(buf, 3468);
            BitConverter.GetBytes(2u).CopyTo(buf, 3496);
            BitConverter.GetBytes(1u).CopyTo(buf, 3500);
            BitConverter.GetBytes(5u).CopyTo(buf, 4044);
            BitConverter.GetBytes(0x2104u).CopyTo(buf, 4048);
            BitConverter.GetBytes(3u).CopyTo(buf, 5608);
            BitConverter.GetBytes(60u).CopyTo(buf, 5612);
        }
    }

    public static bool DeleteEntry(string entryName) =>
        RasDeleteEntryW(PhonebookPath, entryName) == RasE_Success;

    public static bool DeleteEntryWithRetry(string entryName, int attempts = 10, int delayMs = 250)
    {
        for (var i = 0; i < attempts; i++)
        {
            var code = RasDeleteEntryW(PhonebookPath, entryName);
            if ((code == RasE_Success || code == 623) && !EntryExists(entryName))
                return true;
            Thread.Sleep(delayMs);
        }

        if (!EntryExists(entryName))
            return true;

        for (var i = 0; i < 5; i++)
        {
            if (RemoveEntryFromFile(entryName) && !EntryExists(entryName))
                return true;
            Thread.Sleep(delayMs);
        }

        return !EntryExists(entryName);
    }

    public static int CleanupStaleEntries(string prefix)
    {
        var removed = 0;
        foreach (var name in EnumEntryNames().ToList())
        {
            if (!name.StartsWith(prefix, StringComparison.Ordinal))
                continue;
            if (IsEntryConnected(name))
                continue;
            if (DeleteEntryWithRetry(name, attempts: 3, delayMs: 150))
                removed++;
        }
        return removed;
    }

    private static bool RemoveEntryFromFile(string entryName)
    {
        try
        {
            var pbkPath = PhonebookPath;
            if (!File.Exists(pbkPath))
                return false;

            byte[] raw;
            using (var fs = new FileStream(pbkPath, FileMode.Open, FileAccess.Read,
                       FileShare.ReadWrite | FileShare.Delete))
            using (var ms = new MemoryStream())
            {
                fs.CopyTo(ms);
                raw = ms.ToArray();
            }

            var text = Encoding.Latin1.GetString(raw);
            var parts = text.Split('[');
            var kept = new List<string>(parts.Length) { parts[0] };
            var removed = false;
            for (var i = 1; i < parts.Length; i++)
            {
                var name = parts[i].Split(']', 2)[0];
                if (string.Equals(name, entryName, StringComparison.Ordinal))
                {
                    removed = true;
                    continue;
                }
                kept.Add("[" + parts[i]);
            }
            if (!removed)
                return false;

            File.WriteAllBytes(pbkPath, Encoding.Latin1.GetBytes(string.Join("", kept)));
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool EntryExists(string entryName) =>
        EnumEntryNames().Any(n => string.Equals(n, entryName, StringComparison.Ordinal));

    private readonly record struct RasConnection(string EntryName, IntPtr Handle);

    private static List<RasConnection> EnumConnections()
    {
        var size = 64u * (uint)Marshal.SizeOf<RASCONN>();
        var buffer = new RASCONN[64];
        for (var i = 0; i < buffer.Length; i++)
            buffer[i].dwSize = RasConnSize;

        var result = RasEnumConnections(buffer, ref size, out var count);
        var list = new List<RasConnection>();
        if (result != RasE_Success)
            return list;

        var n = Math.Min(count, (uint)buffer.Length);
        for (var i = 0; i < n; i++)
            list.Add(new RasConnection(buffer[i].szEntryName ?? string.Empty, buffer[i].hrasconn));

        return list;
    }

    public static bool IsEntryConnected(string entryName) =>
        EnumConnections().Any(c => c.Handle != IntPtr.Zero &&
                                   string.Equals(c.EntryName, entryName, StringComparison.Ordinal));

    public static bool IsConnected(IntPtr hRasConn)
    {
        if (hRasConn == IntPtr.Zero)
            return false;
        var status = new RASCONNSTATUS { dwSize = (uint)Marshal.SizeOf<RASCONNSTATUS>() };
        return RasGetConnectStatus(hRasConn, ref status) == RasE_Success
               && status.rasconnstate == 0x2000;
    }

    public static int HangUpEntry(string entryName)
    {
        var hungUp = 0;
        foreach (var c in EnumConnections())
        {
            if (c.Handle == IntPtr.Zero)
                continue;
            if (!string.Equals(c.EntryName, entryName, StringComparison.OrdinalIgnoreCase))
                continue;
            RasHangUp(c.Handle);
            hungUp++;
        }
        return hungUp;
    }

    public static int HangUpEntries(string prefix)
    {
        var hungUp = 0;
        foreach (var c in EnumConnections())
        {
            if (c.Handle == IntPtr.Zero)
                continue;
            if (!c.EntryName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            RasHangUp(c.Handle);
            hungUp++;
        }

        if (hungUp > 0)
            Thread.Sleep(500);
        return hungUp;
    }

    public static int HangUpAll()
    {
        var hungUp = 0;
        foreach (var c in EnumConnections())
        {
            if (c.Handle == IntPtr.Zero)
                continue;
            RasHangUp(c.Handle);
            hungUp++;
        }

        if (hungUp > 0)
            Thread.Sleep(500);
        return hungUp;
    }

    private static IEnumerable<string> EnumEntryNames()
    {
        uint size = 0, count = 0;
        RasEnumEntriesW(null, PhonebookPath, null, ref size, out count);
        if (size == 0)
            yield break;

        var buf = new byte[size];
        var stride = (int)(size / Math.Max(count, 1));
        for (var i = 0; i < count; i++)
            BitConverter.GetBytes((uint)stride).CopyTo(buf, i * stride);

        var result = RasEnumEntriesW(null, PhonebookPath, buf, ref size, out count);
        if (result != RasE_Success)
            yield break;

        for (var i = 0; i < count; i++)
        {

            var raw = Encoding.Unicode.GetString(buf, i * stride + 4, stride - 4);
            var nul = raw.IndexOf('\0');
            var name = nul >= 0 ? raw[..nul] : raw;
            if (name.Length > 0)
                yield return name;
        }
    }

    internal static string GetErrorText(uint code)
    {
        var sb = new StringBuilder(512);
        if (RasGetErrorStringW(code, sb, 512) == RasE_Success && sb.Length > 0)
            return sb.ToString();

        if ((code & 0xFFFF0000) == 0x80070000)
        {
            var win32 = code & 0xFFFF;
            if (RasGetErrorStringW(win32, sb, 512) == RasE_Success && sb.Length > 0)
                return $"{sb.ToString()} (Win32 {win32})";
            var win32Text = new Win32Exception((int)win32).Message;
            return $"{win32Text} (Win32 {win32})";
        }

        return Loc.F("Ras.Code", code);
    }
}

public class RasDialException : Win32Exception
{

    public uint RasErrorCode { get; }

    public RasDialException(uint code, string message)
        : base((int)code, message)
    {
        RasErrorCode = code;
    }

    public string GetReason()
    {

        var win32 = (RasErrorCode & 0xFFFF0000) == 0x80070000
            ? RasErrorCode & 0xFFFF
            : RasErrorCode;

        return win32 switch
        {

            619 => Loc.T("Ras.Reason.619"),
            633 => Loc.T("Ras.Reason.633"),
            651 => Loc.T("Ras.Reason.651"),

            720 => Loc.T("Ras.Reason.720"),

            734 => Loc.T("Ras.Reason.734"),
            733 => Loc.T("Ras.Reason.733"),
            691 => Loc.T("Ras.Reason.691"),

            756 => Loc.T("Ras.Reason.756"),
            809 => Loc.T("Ras.Reason.809"),

            10060 => Loc.T("Ras.Reason.10060"),
            10061 => Loc.T("Ras.Reason.10061"),
            1231 => Loc.T("Ras.Reason.1231"),
            _ => Message,
        };
    }
}
