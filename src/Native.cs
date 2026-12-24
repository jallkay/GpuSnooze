// Windows API declarations. No logic beyond small wrappers.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace GpuSnooze
{
    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVINFO_DATA
    {
        public int cbSize;
        public Guid ClassGuid;
        public int DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct HIDD_ATTRIBUTES
    {
        public int Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct HIDP_CAPS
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

    [StructLayout(LayoutKind.Sequential)]
    struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
        public int dmICMMethod;
        public int dmICMIntent;
        public int dmMediaType;
        public int dmDitherType;
        public int dmReserved1;
        public int dmReserved2;
        public int dmPanningWidth;
        public int dmPanningHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RAWINPUTDEVICE
    {
        public ushort UsagePage;
        public ushort Usage;
        public int Flags;
        public IntPtr Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RAWINPUTHEADER
    {
        public int Type;
        public int Size;
        public IntPtr Device;
        public IntPtr WParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    static class Native
    {
        public const int DIGCF_PRESENT = 0x2;
        public const int DIGCF_DEVICEINTERFACE = 0x10;
        public const uint GENERIC_READ = 0x80000000;
        public const uint GENERIC_WRITE = 0x40000000;
        public const uint FILE_SHARE_READ = 0x1;
        public const uint FILE_SHARE_WRITE = 0x2;
        public const uint OPEN_EXISTING = 3;
        public const int HIDP_STATUS_SUCCESS = 0x00110000;
        public const int ENUM_CURRENT_SETTINGS = -1;
        public const int DM_PELSWIDTH = 0x80000;
        public const int DM_PELSHEIGHT = 0x100000;
        public const int DM_DISPLAYFREQUENCY = 0x400000;
        public const uint CDS_UPDATEREGISTRY = 0x1;
        public const int DISPLAY_DEVICE_ATTACHED_TO_DESKTOP = 0x1;

        // ---- HID (keyboard) ----
        [DllImport("hid.dll")]
        public static extern void HidD_GetHidGuid(out Guid hidGuid);

        [DllImport("hid.dll", SetLastError = true)]
        public static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buffer, int length);

        [DllImport("hid.dll", SetLastError = true)]
        public static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buffer, int length);

        [DllImport("hid.dll", SetLastError = true)]
        public static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr preparsed);

        [DllImport("hid.dll")]
        public static extern bool HidD_FreePreparsedData(IntPtr preparsed);

        [DllImport("hid.dll")]
        public static extern int HidP_GetCaps(IntPtr preparsed, out HIDP_CAPS caps);

        // ---- device lists ----
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, int flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, int memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr detail, int detailSize, out int requiredSize, IntPtr deviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiEnumDeviceInfo(IntPtr deviceInfoSet, int memberIndex, ref SP_DEVINFO_DATA deviceInfoData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetupDiGetDeviceInstanceId(IntPtr deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData, StringBuilder id, int idSize, out int requiredSize);

        [DllImport("setupapi.dll")]
        public static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        public static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        public static extern int CM_Get_DevNode_PropertyW(uint devInst, ref DEVPROPKEY key, out uint propertyType, byte[] buffer, ref uint bufferSize, uint flags);

        // ---- files and devices ----
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern SafeFileHandle CreateFile(string fileName, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] inBuffer, int inSize, byte[] outBuffer, int outSize, out int returned, IntPtr overlapped);

        // ---- power ----
        [DllImport("kernel32.dll")]
        public static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

        // ---- input ----
        [DllImport("user32.dll")]
        public static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, int count, int size);

        [DllImport("user32.dll")]
        public static extern int GetRawInputData(IntPtr rawInput, uint command, byte[] data, ref int size, int headerSize);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetRawInputDeviceInfo(IntPtr device, uint command, StringBuilder data, ref int size);

        // ---- displays ----
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool EnumDisplayDevices(string device, uint devNum, ref DISPLAY_DEVICE displayDevice, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool EnumDisplaySettings(string device, int modeNum, ref DEVMODE devMode);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int ChangeDisplaySettingsEx(string device, ref DEVMODE devMode, IntPtr hwnd, uint flags, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);

        [DllImport("user32.dll")]
        public static extern int QueryDisplayConfig(uint flags, ref uint numPaths, byte[] paths, ref uint numModes, byte[] modes, IntPtr topology);

        // ---- processes ----
        [DllImport("ntdll.dll")]
        public static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returnLength);

        // ---- misc ----
        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        // Process id of the window in front (0 if none).
        public static long ForegroundPid()
        {
            IntPtr h = GetForegroundWindow();
            if (h == IntPtr.Zero) return 0;
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            return pid;
        }

        // Windows Energy Saver (battery saver) is on right now.
        public static bool EnergySaverOn()
        {
            SYSTEM_POWER_STATUS ps;
            return GetSystemPowerStatus(out ps) && ps.SystemStatusFlag == 1;
        }

        // Milliseconds since the last key press, click, touch or mouse move anywhere in this session.
        public static uint IdleMs()
        {
            LASTINPUTINFO li = new LASTINPUTINFO();
            li.cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO));
            if (!GetLastInputInfo(ref li)) return 0;
            return unchecked((uint)Environment.TickCount - li.dwTime);
        }

        public static bool OnBattery(out int percent)
        {
            SYSTEM_POWER_STATUS ps;
            percent = -1;
            if (!GetSystemPowerStatus(out ps)) return false;
            if (ps.BatteryLifePercent <= 100) percent = ps.BatteryLifePercent;
            return ps.ACLineStatus == 0;
        }

        public static bool OnBattery()
        {
            int unused;
            return OnBattery(out unused);
        }

        // ---- added for GpuSnooze ----
        [StructLayout(LayoutKind.Sequential)]
        public struct DEV_BROADCAST_DEVICEINTERFACE
        {
            public int Size;
            public int DeviceType;
            public int Reserved;
            public Guid ClassGuid;
            public short Name;
        }

        [DllImport("kernel32.dll")]
        public static extern bool K32EnumProcesses([Out] int[] ids, int bytes, out int used);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr RegisterSuspendResumeNotification(IntPtr recipient, uint flags);

        [DllImport("user32.dll")]
        public static extern bool UnregisterSuspendResumeNotification(IntPtr handle);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid setting, uint flags);

        [DllImport("user32.dll")]
        public static extern bool UnregisterPowerSettingNotification(IntPtr handle);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr RegisterDeviceNotification(IntPtr recipient, ref DEV_BROADCAST_DEVICEINTERFACE filter, uint flags);

        [DllImport("user32.dll")]
        public static extern bool UnregisterDeviceNotification(IntPtr handle);

        [DllImport("user32.dll")]
        public static extern int DisplayConfigGetDeviceInfo(byte[] packet);

        [DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr icon);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hwnd);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref int size);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr OpenSCManager(string machine, string database, uint access);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool CloseServiceHandle(IntPtr handle);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "EnumServicesStatusExW")]
        static extern bool EnumServicesStatusEx(IntPtr manager, int infoLevel, uint type, uint state, IntPtr buffer, int size, out int needed, out int count, ref int resume, string group);

        // Full path of a process's exe, or null (some system processes don't allow it).
        public static string ProcessPath(long pid)
        {
            IntPtr h = OpenProcess(0x1000, false, (int)pid); // PROCESS_QUERY_LIMITED_INFORMATION
            if (h == IntPtr.Zero) return null;
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }

        [DllImport("user32.dll")]
        static extern int SetDisplayConfig(uint paths, IntPtr path, uint modes, IntPtr mode, uint flags);

        // Has Windows set the screens up again as it last had them. For a screen plugged in while the GPU was blocked.
        public static void RedetectScreens() { SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, 0x8F); } // SDC_APPLY, from Windows' own record

        // False for a program running as administrator or as someone else, which this one isn't allowed to close.
        public static bool MayClose(long pid)
        {
            IntPtr h = OpenProcess(1, false, (int)pid); // PROCESS_TERMINATE, only to see whether it's allowed
            if (h == IntPtr.Zero) return false;
            CloseHandle(h);
            return true;
        }

        // Running services by process id: short names, and display names. Needs no admin rights.
        public static Dictionary<long, List<string[]>> ServicesByPid()
        {
            Dictionary<long, List<string[]>> map = new Dictionary<long, List<string[]>>();
            IntPtr scm = OpenSCManager(null, null, 0x4); // SC_MANAGER_ENUMERATE_SERVICE
            if (scm == IntPtr.Zero) return map;
            IntPtr buf = IntPtr.Zero;
            try
            {
                int needed, count, resume = 0;
                EnumServicesStatusEx(scm, 0, 0x30, 1, IntPtr.Zero, 0, out needed, out count, ref resume, null);
                if (needed <= 0) return map;
                int size = needed + 8192;
                buf = Marshal.AllocHGlobal(size);
                resume = 0;
                if (!EnumServicesStatusEx(scm, 0, 0x30, 1, buf, size, out needed, out count, ref resume, null)) return map;
                int stride = IntPtr.Size == 8 ? 56 : 44; // ENUM_SERVICE_STATUS_PROCESS
                for (int i = 0; i < count; i++)
                {
                    IntPtr p = new IntPtr(buf.ToInt64() + (long)i * stride);
                    string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(p, 0));
                    string display = Marshal.PtrToStringUni(Marshal.ReadIntPtr(p, IntPtr.Size));
                    long pid = (uint)Marshal.ReadInt32(p, IntPtr.Size * 2 + 28);
                    if (pid == 0) continue;
                    List<string[]> list;
                    if (!map.TryGetValue(pid, out list)) { list = new List<string[]>(); map[pid] = list; }
                    list.Add(new string[] { name, display });
                }
            }
            finally
            {
                if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf);
                CloseServiceHandle(scm);
            }
            return map;
        }

        // A text property of a device from Plug and Play's own records, or null. Doesn't touch the device itself.
        public static string DeviceText(string instanceId, Guid fmtid, uint pid)
        {
            byte[] raw = DeviceProperty(instanceId, fmtid, pid, 2048);
            return raw == null ? null : Encoding.Unicode.GetString(raw).TrimEnd('\0');
        }

        public static byte[] DeviceProperty(string instanceId, Guid fmtid, uint pid, int maxSize)
        {
            uint dev;
            if (string.IsNullOrEmpty(instanceId) || CM_Locate_DevNodeW(out dev, instanceId, 0) != 0) return null;
            DEVPROPKEY key = new DEVPROPKEY();
            key.fmtid = fmtid;
            key.pid = pid;
            uint type, size = (uint)maxSize;
            byte[] buf = new byte[maxSize];
            if (CM_Get_DevNode_PropertyW(dev, ref key, out type, buf, ref size, 0) != 0) return null;
            byte[] result = new byte[size];
            Array.Copy(buf, result, size);
            return result;
        }

        public static string DeviceName(string instanceId)
        {
            return DeviceText(instanceId, new Guid("b725f130-47ef-101a-a5f1-02608c9eebac"), 10); // DEVPKEY_NAME
        }

        // The device's problem code (22 = disabled), or 0 if it has none; -1 if it can't be read.
        public static int DeviceProblem(string instanceId)
        {
            byte[] raw = DeviceProperty(instanceId, new Guid("4340a6c5-93fa-4706-972c-7b648008a5a7"), 3, 8); // DEVPKEY_Device_ProblemCode
            return raw == null || raw.Length < 4 ? -1 : BitConverter.ToInt32(raw, 0);
        }

        // Paths of every present device that offers the given device interface.
        public static List<string> DevicePaths(Guid interfaceGuid)
        {
            List<string> paths = new List<string>();
            IntPtr set = SetupDiGetClassDevs(ref interfaceGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == new IntPtr(-1)) return paths;
            try
            {
                for (int index = 0; ; index++)
                {
                    SP_DEVICE_INTERFACE_DATA data = new SP_DEVICE_INTERFACE_DATA();
                    data.cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref interfaceGuid, index, ref data)) break;
                    int required;
                    SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out required, IntPtr.Zero);
                    if (required <= 0) continue;
                    IntPtr detail = Marshal.AllocHGlobal(required);
                    try
                    {
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetail(set, ref data, detail, required, out required, IntPtr.Zero))
                        {
                            string p = Marshal.PtrToStringUni(new IntPtr(detail.ToInt64() + 4));
                            if (!string.IsNullOrEmpty(p)) paths.Add(p);
                        }
                    }
                    finally { Marshal.FreeHGlobal(detail); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return paths;
        }

        // Instance ids (such as PCI\VEN_10DE&...) of every present device in a device class.
        public static List<string> DeviceIds(Guid classGuid)
        {
            List<string> ids = new List<string>();
            IntPtr set = SetupDiGetClassDevs(ref classGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT);
            if (set == new IntPtr(-1)) return ids;
            try
            {
                for (int index = 0; ; index++)
                {
                    SP_DEVINFO_DATA info = new SP_DEVINFO_DATA();
                    info.cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                    if (!SetupDiEnumDeviceInfo(set, index, ref info)) break;
                    StringBuilder sb = new StringBuilder(512);
                    int required;
                    if (SetupDiGetDeviceInstanceId(set, ref info, sb, sb.Capacity, out required)) ids.Add(sb.ToString());
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return ids;
        }
    }
}
