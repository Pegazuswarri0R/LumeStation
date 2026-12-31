using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LumeConsole.Services;

/// <summary>
/// Pure Win32 USB HID bridge for GAMDIAS Digital Display CPU Coolers
/// (CHIONE Digital 1B80:B53C, BOREAS P2-62D 1B80:B53A, ATLAS Digital 1B80:B538, BOREAS M2-51D 1B80:B554).
///
/// Runs seamlessly inside LumeStation's headless CPU sensor daemon (`--cpu-sensor-daemon`) with ZERO
/// external NuGet dependencies and ZERO conflict with ZEUS CAST:
/// - Automatically yields whenever `ZEUS CAST.exe` is running on Host Windows.
/// - Automatically drives the cooler's digital temperature LCD in LumeStation OS (or whenever ZEUS CAST isn't installed/running).
/// </summary>
public sealed class GamdiasDisplayBridge : IDisposable
{
    private static readonly string[] SupportedTokens =
    [
        "vid_1b80&pid_b53c", // GAMDIAS CHIONE Digital Display (AIO Watercooler)
        "vid_1b80&pid_b53a", // GAMDIAS BOREAS P2-62D
        "vid_1b80&pid_b538", // GAMDIAS ATLAS Digital Display
        "vid_1b80&pid_b554"  // GAMDIAS BOREAS M2-51D
    ];

    private const int ReportLength = 65; // [0] ReportID (0x00) + 64-byte HID payload
    private const byte Header1 = 0x3A;
    private const byte Header2 = 0xB5;
    private const byte CmdInit = 0xFF;
    private const byte CmdDisplay = 0x01;
    private const byte BlankDigit = 0x20;
    private const double FlashAlarmTempC = 90.0;

    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SP_DEVICE_INTERFACE_DETAIL_DATA
    {
        public int cbSize;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 512)]
        public string DevicePath;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")]
    private static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("hid.dll")]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll")]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid,
        uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(
        IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData,
        ref SP_DEVICE_INTERFACE_DETAIL_DATA detailData, int detailDataSize,
        out int requiredSize, IntPtr deviceInfoData);

    [DllImport("setupapi.dll")]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition,
        uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    private SafeFileHandle? _handle;
    private FileStream? _stream;
    private long _lastProbeTick;
    private long _lastZeusCheckTick;
    private bool _zeusCastRunning;
    private bool _initialized;

    public void UpdateTemperature(double cpuTempC)
    {
        if (cpuTempC < 1.0 || cpuTempC > 125.0) return;

        long now = Environment.TickCount64;
        if (now - _lastZeusCheckTick >= 3000)
        {
            _lastZeusCheckTick = now;
            _zeusCastRunning = IsZeusCastRunning();
            if (_zeusCastRunning)
            {
                Disconnect();
                return;
            }
        }
        if (_zeusCastRunning) return;

        if (_stream == null)
        {
            if (now - _lastProbeTick < 4000) return;
            _lastProbeTick = now;
            if (!TryConnect()) return;
        }

        try
        {
            if (!_initialized)
            {
                var initPkt = BuildInitPacket();
                _stream!.Write(initPkt, 0, initPkt.Length);
                _stream.Flush();
                _initialized = true;
                Thread.Sleep(80);
            }

            var pkt = BuildTemperaturePacket(cpuTempC, flashing: cpuTempC >= FlashAlarmTempC);
            _stream!.Write(pkt, 0, pkt.Length);
            _stream.Flush();
        }
        catch
        {
            Disconnect();
        }
    }

    private bool TryConnect()
    {
        Disconnect();
        var path = FindSupportedDevicePath();
        if (string.IsNullOrWhiteSpace(path)) return false;

        try
        {
            var h = CreateFile(
                path,
                GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero,
                OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (h.IsInvalid)
            {
                h.Dispose();
                return false;
            }

            _handle = h;
            _stream = new FileStream(_handle, FileAccess.ReadWrite, ReportLength, isAsync: false);
            _initialized = false;
            return true;
        }
        catch
        {
            Disconnect();
            return false;
        }
    }

    private static string? FindSupportedDevicePath()
    {
        IntPtr info = IntPtr.Zero;
        try
        {
            HidD_GetHidGuid(out Guid hidGuid);
            info = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (info == IntPtr.Zero || info == new IntPtr(-1)) return null;

            var iface = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint idx = 0; SetupDiEnumDeviceInterfaces(info, IntPtr.Zero, ref hidGuid, idx, ref iface); idx++)
            {
                var det = new SP_DEVICE_INTERFACE_DETAIL_DATA { cbSize = IntPtr.Size == 8 ? 8 : 6 };
                if (!SetupDiGetDeviceInterfaceDetail(info, ref iface, ref det, Marshal.SizeOf(det), out _, IntPtr.Zero))
                    continue;

                var p = det.DevicePath;
                if (string.IsNullOrWhiteSpace(p)) continue;
                bool matched = false;
                foreach (var tok in SupportedTokens)
                {
                    if (p.Contains(tok, StringComparison.OrdinalIgnoreCase))
                    {
                        matched = true;
                        break;
                    }
                }
                if (!matched) continue;

                // Confirm it exposes the 65-byte Output Report endpoint before opening for write
                using var probe = CreateFile(p, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                if (probe.IsInvalid) continue;
                if (HidD_GetPreparsedData(probe, out IntPtr pp))
                {
                    try
                    {
                        HidP_GetCaps(pp, out var caps);
                        if (caps.OutputReportByteLength == ReportLength)
                            return p;
                    }
                    finally
                    {
                        HidD_FreePreparsedData(pp);
                    }
                }
            }
        }
        catch { }
        finally
        {
            if (info != IntPtr.Zero && info != new IntPtr(-1))
                SetupDiDestroyDeviceInfoList(info);
        }
        return null;
    }

    private static byte[] BuildInitPacket()
    {
        var pkt = new byte[ReportLength];
        pkt[0] = 0x00;       // Windows HID Report ID
        pkt[1] = Header1;    // 0x3A
        pkt[2] = Header2;    // 0xB5
        pkt[3] = CmdInit;    // 0xFF (RPT_DEVICE_ID_GET)
        pkt[4] = BlankDigit; // 0x20
        pkt[5] = BlankDigit;
        pkt[6] = BlankDigit;
        pkt[7] = BlankDigit;
        pkt[8] = 0x00;       // decimal off
        pkt[9] = 0x01;       // Celsius
        pkt[10] = 0x01;      // CPU icon
        pkt[11] = 0x00;      // Temp mode
        pkt[12] = 0x00;      // Flash off
        pkt[13] = ComputeChecksum(pkt);
        return pkt;
    }

    private static byte[] BuildTemperaturePacket(double tempC, bool flashing)
    {
        int scaled = Math.Clamp((int)Math.Round(tempC * 10.0), 0, 9999);
        byte d1 = (byte)(scaled / 1000);
        byte d2 = (byte)((scaled / 100) % 10);
        byte d3 = (byte)((scaled / 10) % 10);
        byte d4 = (byte)(scaled % 10);

        // Suppress leading zeros (e.g., 58.9 -> [blank, 5, 8, 9])
        if (d1 == 0)
        {
            d1 = BlankDigit;
            if (d2 == 0) d2 = BlankDigit;
        }

        var pkt = new byte[ReportLength];
        pkt[0] = 0x00;       // Windows HID Report ID
        pkt[1] = Header1;    // 0x3A
        pkt[2] = Header2;    // 0xB5
        pkt[3] = CmdDisplay; // 0x01 (RPT_DEVICE_ID)
        pkt[4] = d1;
        pkt[5] = d2;
        pkt[6] = d3;
        pkt[7] = d4;
        pkt[8] = 0x01;       // Decimal point ON (between d3 and d4)
        pkt[9] = 0x01;       // Celsius (°C)
        pkt[10] = 0x01;      // CPU icon ON
        pkt[11] = 0x00;      // Temperature mode
        pkt[12] = (byte)(flashing ? 0x01 : 0x00);
        pkt[13] = ComputeChecksum(pkt);
        return pkt;
    }

    private static byte ComputeChecksum(byte[] pkt)
    {
        int sum = 0;
        for (int i = 0; i < 13; i++) sum += pkt[i];
        return (byte)(sum & 0xFF);
    }

    private static bool IsZeusCastRunning()
    {
        try
        {
            var procs = Process.GetProcessesByName("ZEUS CAST");
            bool any = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            return any;
        }
        catch { return false; }
    }

    private void Disconnect()
    {
        _initialized = false;
        try { _stream?.Dispose(); } catch { }
        _stream = null;
        try { _handle?.Dispose(); } catch { }
        _handle = null;
    }

    public void Dispose() => Disconnect();
}
