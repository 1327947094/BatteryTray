using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace BatteryTray.Native;

/// <summary>hid.dll：属性/PreparsedData/Caps/Feature/字符串。</summary>
public static class HidNative
{
    public const uint HIDP_STATUS_SUCCESS = 0x00110000;

    public enum HidPReportType : uint
    {
        Input = 0,
        Output = 1,
        Feature = 2,
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HIDD_ATTRIBUTES
    {
        public uint Size;
        public ushort VendorId;
        public ushort ProductId;
        public ushort VersionNumber;
    }

    /// <summary>Win32 原布局（hidpi.h 默认对齐；全部 USHORT 后接 ULONG）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        public ushort Reserved17; // Reserved[17] 展开
        public ushort R1, R2, R3, R4, R5, R6, R7, R8, R9, R10, R11, R12, R13, R14, R15, R16;
        public uint NumberLinkCollectionNodes;
        public uint NumberInputButtonCaps;
        public uint NumberInputValueCaps;
        public uint NumberInputDataIndices;
        public uint NumberOutputButtonCaps;
        public uint NumberOutputValueCaps;
        public uint NumberOutputDataIndices;
        public uint NumberFeatureButtonCaps;
        public uint NumberFeatureValueCaps;
        public uint NumberFeatureDataIndices;
    }

    // 注意：hid.dll 的 HidD_* 全部返回 BOOLEAN（1字节），必须按 U1 封送，
    // 否则失败时会读到残留 EAX 而“假成功”。

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll")]
    public static extern uint HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

    [DllImport("hid.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_GetManufacturerString(SafeFileHandle hidDeviceObject, byte[] buffer, uint bufferLength);

    [DllImport("hid.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_GetProductString(SafeFileHandle hidDeviceObject, byte[] buffer, uint bufferLength);

    [DllImport("hid.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_GetSerialNumberString(SafeFileHandle hidDeviceObject, byte[] buffer, uint bufferLength);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_GetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, uint reportBufferLength);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_SetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, uint reportBufferLength);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static extern bool HidD_GetInputReport(SafeFileHandle hidDeviceObject, byte[] reportBuffer, uint reportBufferLength);

    [DllImport("hid.dll")]
    public static extern uint HidP_GetUsageValue(
        HidPReportType reportType, ushort usagePage, ushort usage, ushort linkCollection,
        IntPtr preparsedData, byte[] report, uint reportLength, out uint usageValue);

    [DllImport("hid.dll")]
    public static extern uint HidP_GetUsages(
        HidPReportType reportType, ushort usagePage, ushort usage, ushort linkCollection,
        byte[] usageList, ref uint usageLength, IntPtr preparsedData, byte[] report, uint reportLength);

    /// <summary>值能力（含 ReportID）。布局按 hidpi.h 原样（BOOLEAN=1字节）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct HIDP_VALUE_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public byte ReportID;
        public byte IsRange;
        public byte IsString;
        public byte IsRelative;
        public byte IsNull;
        public byte HasNull;
        public byte Reserved;
        public ushort BitSize;
        public ushort ReportCount;
        public ushort R0, R1, R2, R3, R4; // Reserved2[5]
        public uint UnitsExp;
        public uint Units;
        public int LogicalMin;
        public int LogicalMax;
        public int PhysicalMin;
        public int PhysicalMax;
        // union { Range / NotRange } —— 同取12字节
        public ushort UsageMin;
        public ushort UsageMax;
        public ushort StringMin;
        public ushort StringMax;
        public ushort DataIndexMin;
        public ushort DataIndexMax;
    }

    /// <summary>按钮能力（与 HIDP_VALUE_CAPS 同布局）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct HIDP_BUTTON_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public byte ReportID;
        public byte IsRange;
        public byte IsString;
        public byte IsRelative;
        public byte IsNull;
        public byte HasNull;
        public byte Reserved;
        public ushort BitSize;
        public ushort ReportCount;
        public ushort R0, R1, R2, R3, R4;
        public uint UnitsExp;
        public uint Units;
        public int LogicalMin;
        public int LogicalMax;
        public int PhysicalMin;
        public int PhysicalMax;
        public ushort UsageMin;
        public ushort UsageMax;
        public ushort StringMin;
        public ushort StringMax;
        public ushort DataIndexMin;
        public ushort DataIndexMax;
    }

    [DllImport("hid.dll")]
    public static extern uint HidPGetValueCaps(
        HidPReportType reportType, [Out] HIDP_VALUE_CAPS[] caps, ref uint capsLength, IntPtr preparsedData);

    [DllImport("hid.dll")]
    public static extern uint HidPGetButtonCaps(
        HidPReportType reportType, [Out] HIDP_BUTTON_CAPS[] caps, ref uint capsLength, IntPtr preparsedData);

    /// <summary>读字符串（UTF-16LE，NUL 结尾）。</summary>
    public static string? ReadString(Func<byte[], uint, bool> getter, int byteLength = 512)
    {
        var buf = new byte[byteLength];
        if (!getter(buf, (uint)buf.Length)) return null;
        string s = Encoding.Unicode.GetString(buf).TrimEnd('\0');
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }
}
