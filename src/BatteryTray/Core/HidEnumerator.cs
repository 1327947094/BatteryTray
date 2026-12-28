using System.Runtime.InteropServices;
using BatteryTray.Native;

namespace BatteryTray.Core;

/// <summary>SetupAPI 枚举全部 HID 设备接口。</summary>
public static class HidEnumerator
{
    private const uint ERROR_NO_MORE_ITEMS = 259;

    public static List<HidInterfaceInfo> EnumerateAll() => EnumerateAll(out _, out _, out _);

    public static List<HidInterfaceInfo> EnumerateAll(out int interfaceCount, out int openedCount, out int lastError)
    {
        interfaceCount = 0;
        openedCount = 0;
        lastError = 0;
        var result = new List<HidInterfaceInfo>();
        SetupApiNative.HidD_GetHidGuid(out Guid hidGuid);
        IntPtr devInfo = SetupApiNative.SetupDiGetClassDevsW(ref hidGuid, null, IntPtr.Zero,
            SetupApiNative.DIGCF_PRESENT | SetupApiNative.DIGCF_DEVICEINTERFACE);
        if (devInfo == IntPtr.Zero || devInfo == new IntPtr(-1))
        {
            lastError = Marshal.GetLastWin32Error();
            return result;
        }

        try
        {
            var ifData = new SetupApiNative.SP_DEVICE_INTERFACE_DATA
            {
                cbSize = (uint)Marshal.SizeOf<SetupApiNative.SP_DEVICE_INTERFACE_DATA>()
            };

            for (uint index = 0; index < 4096; index++)
            {
                ifData.cbSize = (uint)Marshal.SizeOf<SetupApiNative.SP_DEVICE_INTERFACE_DATA>();
                if (!SetupApiNative.SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref hidGuid, index, ref ifData))
                {
                    lastError = Marshal.GetLastWin32Error();
                    if (lastError == ERROR_NO_MORE_ITEMS) break;
                    continue;
                }
                interfaceCount++;

                // 详情缓冲：x64 下 cbSize=8，路径紧跟在偏移 4
                IntPtr detail = Marshal.AllocHGlobal(4096);
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupApiNative.SetupDiGetDeviceInterfaceDetailW(devInfo, ref ifData, detail, 4096, out _, IntPtr.Zero))
                        continue;
                    string path = Marshal.PtrToStringUni(IntPtr.Add(detail, 4)) ?? "";
                    if (path.Length == 0) continue;

                    var info = OpenAndQuery(path);
                    if (info != null) { result.Add(info); openedCount++; }
                }
                finally
                {
                    Marshal.FreeHGlobal(detail);
                }
            }
        }
        finally
        {
            SetupApiNative.SetupDiDestroyDeviceInfoList(devInfo);
        }

        return result;
    }

    private static HidInterfaceInfo? OpenAndQuery(string path)
    {
        // 属性读取一律 access=0 打开（系统独占的键盘/鼠标顶层集合也允许）
        using var h = KernelNative.CreateFileW(path, 0, KernelNative.FILE_SHARE_READ | KernelNative.FILE_SHARE_WRITE,
            IntPtr.Zero, KernelNative.OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;

        var attrs = new HidNative.HIDD_ATTRIBUTES { Size = (uint)Marshal.SizeOf<HidNative.HIDD_ATTRIBUTES>() };
        if (!HidNative.HidD_GetAttributes(h, ref attrs)) return null;

        ushort usagePage = 0, usage = 0, inLen = 0, outLen = 0, featLen = 0;
        if (HidNative.HidD_GetPreparsedData(h, out IntPtr preparsed))
        {
            try
            {
                if (HidNative.HidP_GetCaps(preparsed, out HidNative.HIDP_CAPS caps) == HidNative.HIDP_STATUS_SUCCESS)
                {
                    usagePage = caps.UsagePage;
                    usage = caps.Usage;
                    inLen = caps.InputReportByteLength;
                    outLen = caps.OutputReportByteLength;
                    featLen = caps.FeatureReportByteLength;
                }
            }
            finally
            {
                HidNative.HidD_FreePreparsedData(preparsed);
            }
        }

        string? manufacturer = HidNative.ReadString((buf, len) => HidNative.HidD_GetManufacturerString(h, buf, len));
        string? product = HidNative.ReadString((buf, len) => HidNative.HidD_GetProductString(h, buf, len));
        string? serial = HidNative.ReadString((buf, len) => HidNative.HidD_GetSerialNumberString(h, buf, len));

        return new HidInterfaceInfo
        {
            DevicePath = path,
            VendorId = attrs.VendorId,
            ProductId = attrs.ProductId,
            Version = attrs.VersionNumber,
            UsagePage = usagePage,
            Usage = usage,
            InputReportByteLength = inLen,
            OutputReportByteLength = outLen,
            FeatureReportByteLength = featLen,
            Manufacturer = manufacturer,
            Product = product,
            Serial = serial,
        };
    }
}
