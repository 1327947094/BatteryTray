using System.Runtime.InteropServices;
using System.Text;

namespace BatteryTray.Native;

/// <summary>
/// 纯 P/Invoke(COM) 创建/读取 .lnk：
/// CoCreateInstance(CLSID_ShellLink) → IShellLinkW → QueryInterface(IPersistFile) → Load/Save。
/// vtable 下标按 Win32 原样（IUnknown 占 0-2）。
/// </summary>
public static class ShellLinkCom
{
    private static readonly Guid ClsidShellLink = Guid.Parse("00021401-0000-0000-C000-000000000046");
    private static readonly Guid IidIShellLinkW = Guid.Parse("000214F9-0000-0000-C000-000000000046");
    private static readonly Guid IidIPersistFile = Guid.Parse("0000010b-0000-0000-C000-000000000046");

    private const int CLSCTX_INPROC_SERVER = 0x1;
    private const int STGM_READ = 0x00000000;

    // vtable 下标
    private const int IDX_QueryInterface = 0;
    private const int IDX_Release = 2;
    private const int IDX_GetPath = 3;            // IShellLinkW
    private const int IDX_SetDescription = 7;
    private const int IDX_GetWorkingDirectory = 8;
    private const int IDX_SetWorkingDirectory = 9;
    private const int IDX_GetArguments = 10;
    private const int IDX_SetArguments = 11;
    private const int IDX_SetIconLocation = 17;
    private const int IDX_SetPath = 20;
    private const int IDX_Load = 5;               // IPersistFile
    private const int IDX_Save = 6;

    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(
        ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IntPtr ppv);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private delegate int QueryInterfaceDelegate(IntPtr thisPtr, ref Guid riid, out IntPtr ppv);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReleaseDelegate(IntPtr thisPtr);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private delegate int SetStringDelegate(IntPtr thisPtr, string value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private delegate int SetIconLocationDelegate(IntPtr thisPtr, string iconPath, int iconIndex);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private delegate int GetPathDelegate(IntPtr thisPtr, StringBuilder file, int cch, IntPtr pfd, int fFlags);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private delegate int LoadDelegate(IntPtr thisPtr, string fileName, int mode);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private delegate int SaveDelegate(IntPtr thisPtr, string fileName, [MarshalAs(UnmanagedType.Bool)] bool remember);

    private static T GetVtableMethod<T>(IntPtr comObj, int index) where T : class
    {
        IntPtr vtable = Marshal.ReadIntPtr(comObj);
        IntPtr fn = Marshal.ReadIntPtr(vtable, IntPtr.Size * index);
        return Marshal.GetDelegateForFunctionPointer<T>(fn);
    }

    /// <summary>创建快捷方式。参数缺省项不写。</summary>
    public static void Create(
        string lnkPath, string targetPath, string? arguments = null,
        string? workingDir = null, string? description = null, string? iconPath = null, int iconIndex = 0)
    {
        Guid clsid = ClsidShellLink, iid = IidIShellLinkW;
        int hr = CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, ref iid, out IntPtr pLink);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);

        IntPtr pPersist = IntPtr.Zero;
        try
        {
            var setPath = GetVtableMethod<SetStringDelegate>(pLink, IDX_SetPath);
            Check(setPath(pLink, targetPath));

            if (arguments != null)
                Check(GetVtableMethod<SetStringDelegate>(pLink, IDX_SetArguments)(pLink, arguments));
            if (workingDir != null)
                Check(GetVtableMethod<SetStringDelegate>(pLink, IDX_SetWorkingDirectory)(pLink, workingDir));
            if (description != null)
                Check(GetVtableMethod<SetStringDelegate>(pLink, IDX_SetDescription)(pLink, description));
            if (iconPath != null)
                Check(GetVtableMethod<SetIconLocationDelegate>(pLink, IDX_SetIconLocation)(pLink, iconPath, iconIndex));

            Guid iidPf = IidIPersistFile;
            var qi = GetVtableMethod<QueryInterfaceDelegate>(pLink, IDX_QueryInterface);
            Check(qi(pLink, ref iidPf, out pPersist));

            var save = GetVtableMethod<SaveDelegate>(pPersist, IDX_Save);
            Check(save(pPersist, lnkPath, true));
        }
        finally
        {
            if (pPersist != IntPtr.Zero)
                GetVtableMethod<ReleaseDelegate>(pPersist, IDX_Release)(pPersist);
            GetVtableMethod<ReleaseDelegate>(pLink, IDX_Release)(pLink);
        }
    }

    /// <summary>读取快捷方式目标路径（用于核对启动项指向）。</summary>
    public static string? GetTarget(string lnkPath)
    {
        Guid clsid = ClsidShellLink, iid = IidIShellLinkW;
        if (CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, ref iid, out IntPtr pLink) < 0)
            return null;

        IntPtr pPersist = IntPtr.Zero;
        try
        {
            Guid iidPf = IidIPersistFile;
            var qi = GetVtableMethod<QueryInterfaceDelegate>(pLink, IDX_QueryInterface);
            if (qi(pLink, ref iidPf, out pPersist) < 0) return null;

            var load = GetVtableMethod<LoadDelegate>(pPersist, IDX_Load);
            if (load(pPersist, lnkPath, STGM_READ) < 0) return null;

            var sb = new StringBuilder(1024);
            var getPath = GetVtableMethod<GetPathDelegate>(pLink, IDX_GetPath);
            if (getPath(pLink, sb, sb.Capacity, IntPtr.Zero, 0) < 0) return null;
            return sb.ToString();
        }
        finally
        {
            if (pPersist != IntPtr.Zero)
                GetVtableMethod<ReleaseDelegate>(pPersist, IDX_Release)(pPersist);
            GetVtableMethod<ReleaseDelegate>(pLink, IDX_Release)(pLink);
        }
    }

    private static void Check(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }
}
