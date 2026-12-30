using System.Runtime.InteropServices;
using BatteryTray.Native;

namespace BatteryTray.Core;

/// <summary>SetupAPI 枚举全部 HID 设备接口。</summary>
public static class HidEnumerator
{
    private const int ERROR_NO_MORE_ITEMS = 259;
    private const int ERROR_INSUFFICIENT_BUFFER = 122;

    /// <summary>全量枚举（含字符串，调试/--list-hid 用）。</summary>
    public static List<HidInterfaceInfo> EnumerateAll() => EnumerateAll(out _, out _, out _);

    public static List<HidInterfaceInfo> EnumerateAll(out int interfaceCount, out int openedCount, out int lastError,
        Action<string, int>? onFailure = null)
        => EnumerateCore(null, includeStrings: true, out interfaceCount, out openedCount, out lastError, onFailure);

    /// <summary>
    /// 正常电量路径：只保留目标 VID/PID 的接口，非目标设备不读 caps，
    /// 且默认不读 manufacturer/product/serial 字符串（省 HID 字符串请求）。
    /// </summary>
    public static List<HidInterfaceInfo> EnumerateForDevices(
        IReadOnlyCollection<DeviceSpec> specs, bool includeStrings = false)
        => EnumerateCore((vid, pid) => specs.Any(s => s.Matches(vid, pid)),
            includeStrings, out _, out _, out _);

    /// <summary>按单个 VID/PID 过滤（推送监听等），默认不读字符串。</summary>
    public static List<HidInterfaceInfo> EnumerateForDevice(
        ushort vid, ushort pid, bool includeStrings = false)
        => EnumerateCore((v, p) => v == vid && p == pid,
            includeStrings, out _, out _, out _);

    private static List<HidInterfaceInfo> EnumerateCore(
        Func<ushort, ushort, bool>? isTarget, bool includeStrings,
        out int interfaceCount, out int openedCount, out int lastError,
        Action<string, int>? onFailure = null)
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

        IntPtr detail = IntPtr.Zero;
        try
        {
            // 枚举内复用详情缓冲区，较长路径按 SetupAPI 返回的字节数扩容。
            uint capacity = 4096;
            detail = Marshal.AllocHGlobal((int)capacity);
            var ifData = new SetupApiNative.SP_DEVICE_INTERFACE_DATA
            {
                cbSize = (uint)Marshal.SizeOf<SetupApiNative.SP_DEVICE_INTERFACE_DATA>()
            };

            for (uint index = 0; index < 4096; index++)
            {
                ifData.cbSize = (uint)Marshal.SizeOf<SetupApiNative.SP_DEVICE_INTERFACE_DATA>();
                if (!SetupApiNative.SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref hidGuid, index, ref ifData))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == ERROR_NO_MORE_ITEMS) break;
                    lastError = error;
                    onFailure?.Invoke("枚举接口", error);
                    continue;
                }
                interfaceCount++;

                Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                if (!SetupApiNative.SetupDiGetDeviceInterfaceDetailW(devInfo, ref ifData, detail, capacity, out uint required, IntPtr.Zero))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error != ERROR_INSUFFICIENT_BUFFER || required <= capacity)
                    {
                        onFailure?.Invoke("读取路径", error);
                        continue;
                    }
                    detail = Marshal.ReAllocHGlobal(detail, checked((int)required));
                    capacity = required;
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupApiNative.SetupDiGetDeviceInterfaceDetailW(devInfo, ref ifData, detail, capacity, out _, IntPtr.Zero))
                    {
                        onFailure?.Invoke("重读路径", Marshal.GetLastWin32Error());
                        continue;
                    }
                }
                string path = Marshal.PtrToStringUni(IntPtr.Add(detail, 4)) ?? "";
                if (path.Length == 0) continue;
                var info = OpenAndQuery(path, isTarget, includeStrings, onFailure);
                if (info != null) { result.Add(info); openedCount++; }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(detail);
            SetupApiNative.SetupDiDestroyDeviceInfoList(devInfo);
        }

        return result;
    }

    private static HidInterfaceInfo? OpenAndQuery(
        string path, Func<ushort, ushort, bool>? isTarget, bool includeStrings, Action<string, int>? onFailure)
    {
        // 属性读取一律 access=0 打开（系统独占的键盘/鼠标顶层集合也允许）
        using var h = KernelNative.CreateFileW(path, 0, KernelNative.FILE_SHARE_READ | KernelNative.FILE_SHARE_WRITE,
            IntPtr.Zero, KernelNative.OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid)
        {
            onFailure?.Invoke("打开设备", Marshal.GetLastWin32Error());
            return null;
        }

        var attrs = new HidNative.HIDD_ATTRIBUTES { Size = (uint)Marshal.SizeOf<HidNative.HIDD_ATTRIBUTES>() };
        if (!HidNative.HidD_GetAttributes(h, ref attrs))
        {
            onFailure?.Invoke("读取属性", Marshal.GetLastWin32Error());
            return null;
        }
        // 非目标设备：跳过 caps 与字符串读取，也不纳入结果
        if (isTarget != null && !isTarget(attrs.VendorId, attrs.ProductId)) return null;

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

        string? manufacturer = includeStrings
            ? HidNative.ReadString((buf, len) => HidNative.HidD_GetManufacturerString(h, buf, len)) : null;
        string? product = includeStrings
            ? HidNative.ReadString((buf, len) => HidNative.HidD_GetProductString(h, buf, len)) : null;
        string? serial = includeStrings
            ? HidNative.ReadString((buf, len) => HidNative.HidD_GetSerialNumberString(h, buf, len)) : null;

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
