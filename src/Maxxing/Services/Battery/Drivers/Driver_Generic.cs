using System.Runtime.InteropServices;
using System.Text;

namespace Maxxing.Services.Battery;

/// <summary>
/// 通用回退驱动：
///   Driver_GenericHid      任何厂商：HID 标准电量用途（0x06:0x20 Battery Strength、0x85:0x65 Absolute State Of Charge）
///   Driver_Bluetooth       Windows 设备属性里的蓝牙电量（DEVPKEY_Bluetooth_BatteryLevel，与“设置”里显示的一致）
///   Driver_HidBatteryClass USB HID 电池类设备（GUID_DEVCLASS_BATTERY，IOCTL_BATTERY_QUERY_*）
/// </summary>
internal static class GenericNative
{
    public const uint DIGCF_PRESENT = 0x02, DIGCF_DEVICEINTERFACE = 0x10, DIGCF_ALLCLASSES = 0x04;

    [StructLayout(LayoutKind.Sequential)]
    public struct DevPropKey
    {
        public Guid Fmtid;
        public uint Pid;
        public DevPropKey(Guid g, uint p) { Fmtid = g; Pid = p; }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SP_DEVINFO_DATA
    {
        public int cbSize;
        public Guid ClassGuid;
        public int DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string? enumerator, IntPtr hwnd, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    public static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SP_DEVINFO_DATA dd);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SP_DEVINFO_DATA dd, StringBuilder buf, int size, out int required);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref SP_DEVINFO_DATA dd, ref DevPropKey key, out uint type, IntPtr buf, uint size, out uint required, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("setupapi.dll", SetLastError = true)]
    public static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr classGuid, IntPtr hwnd);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SetupDiOpenDeviceInterfaceW(IntPtr set, string path, uint flags, ref SP_DEVICE_INTERFACE_DATA ifd);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SP_DEVICE_INTERFACE_DATA ifd, IntPtr detail, int detailSize, out int required, ref SP_DEVINFO_DATA dd);
    [DllImport("cfgmgr32.dll")]
    public static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);

    public const uint DEVPROP_TYPE_STRING = 0x00000012;
    public const uint DEVPROP_TYPE_STRING_LIST = 0x00002012;
    public const uint DEVPROP_TYPE_UINT32 = 0x00000007;
    public const uint DEVPROP_TYPE_BOOLEAN = 0x00000011;
    public const uint DEVPROP_TYPE_BYTE = 0x00000003;
    public const uint DEVPROP_TYPE_GUID = 0x0000000D;

    public static readonly DevPropKey PkBtBattery = new(new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), 2);
    public static readonly DevPropKey PkIsConnected = new(new Guid("83DA6326-97A6-4088-9453-A1923F573B29"), 15);
    public static readonly DevPropKey PkClassOfDevice = new(new Guid("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A"), 10);
    public static readonly DevPropKey PkFriendlyName = new(new Guid("B725F130-47EF-101A-A5F1-02608C9EEBAC"), 14);
    public static readonly DevPropKey PkDeviceDesc = new(new Guid("B725F130-47EF-101A-A5F1-02608C9EEBAC"), 2);
    public static readonly DevPropKey PkContainerId = new(new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"), 2);
    public static readonly DevPropKey PkContainerCategory = new(new Guid("78C34FC8-104A-4ACA-9EA4-524D52996E57"), 91);
    public static readonly Guid GuidDevClassBattery = new("72631e54-78a4-11d0-bcf7-00aa00b7b32a");

    /// <summary>读一个设备属性到非托管缓冲；返回 null 或 (type, bytes)。</summary>
    public static byte[]? ReadProp(IntPtr set, ref SP_DEVINFO_DATA dd, DevPropKey key, out uint type)
    {
        IntPtr buf = Marshal.AllocHGlobal(2048);
        try
        {
            for (int i = 0; i < 2048; i += 8) Marshal.WriteInt64(buf, i, 0);
            if (!SetupDiGetDevicePropertyW(set, ref dd, ref key, out type, buf, 2048, out uint _, 0)) return null;
            int len = type switch
            {
                DEVPROP_TYPE_BYTE => 1,
                DEVPROP_TYPE_BOOLEAN => 1,
                DEVPROP_TYPE_UINT32 => 4,
                DEVPROP_TYPE_GUID => 16,
                _ => -1,
            };
            if (len > 0)
            {
                byte[] b = new byte[len];
                Marshal.Copy(buf, b, 0, len);
                return b;
            }
            if (type == DEVPROP_TYPE_STRING || type == DEVPROP_TYPE_STRING_LIST)
            {
                int n = 0;
                while (n < 1024) { if (Marshal.ReadInt16(buf, n * 2) == 0) break; n++; }
                byte[] b = new byte[n * 2];
                Marshal.Copy(buf, b, 0, n * 2);
                return b;
            }
            return null;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    public static string StrProp(IntPtr set, ref SP_DEVINFO_DATA dd, DevPropKey key)
    {
        var b = ReadProp(set, ref dd, key, out uint t);
        if (b == null || (t != DEVPROP_TYPE_STRING && t != DEVPROP_TYPE_STRING_LIST)) return "";
        string s = Encoding.Unicode.GetString(b);
        int z = s.IndexOf('\0');
        return z >= 0 ? s[..z] : s;
    }

    /// <summary>HID 接口路径所属物理设备的容器 ID（"{GUID}"），未知返回空串。</summary>
    public static string ContainerOf(string path)
    {
        IntPtr di = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
        if (di == IntPtr.Zero || di == new IntPtr(-1)) return "";
        try
        {
            var ifd = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            if (!SetupDiOpenDeviceInterfaceW(di, path, 0, ref ifd)) return "";
            var dd = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
            SetupDiGetDeviceInterfaceDetailW(di, ref ifd, IntPtr.Zero, 0, out _, ref dd);
            if (dd.DevInst == 0) return "";
            var b = ReadProp(di, ref dd, PkContainerId, out uint t);
            if (b == null || t != DEVPROP_TYPE_GUID) return "";
            return new Guid(b).ToString("B").ToUpperInvariant();
        }
        finally { SetupDiDestroyDeviceInfoList(di); }
    }

    public static List<string> BatteryInterfacePaths()
    {
        var paths = new List<string>();
        Guid g = GuidDevClassBattery;
        IntPtr di = SetupDiGetClassDevsGuid(ref g, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (di == IntPtr.Zero || di == new IntPtr(-1)) return paths;
        try
        {
            var ifd = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (uint i = 0; SetupDiEnumDeviceInterfaces(di, IntPtr.Zero, ref g, i, ref ifd); i++)
            {
                SetupDiGetDeviceInterfaceDetailPath(di, ref ifd, IntPtr.Zero, 0, out int need, IntPtr.Zero);
                if (need < 8) continue;
                IntPtr buf = Marshal.AllocHGlobal(need);
                try
                {
                    Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                    if (SetupDiGetDeviceInterfaceDetailPath(di, ref ifd, buf, need, out _, IntPtr.Zero))
                        paths.Add(Marshal.PtrToStringUni(buf + 4) ?? "");
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(di); }
        return paths;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiGetClassDevsW")]
    private static extern IntPtr SetupDiGetClassDevsGuid2(ref Guid classGuid, IntPtr enumerator, IntPtr hwnd, uint flags);
    private static IntPtr SetupDiGetClassDevsGuid(ref Guid g, uint flags) => SetupDiGetClassDevsGuid2(ref g, IntPtr.Zero, IntPtr.Zero, flags);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid interfaceClassGuid, uint index, ref SP_DEVICE_INTERFACE_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiGetDeviceInterfaceDetailW")]
    private static extern bool SetupDiGetDeviceInterfaceDetailPath(IntPtr set, ref SP_DEVICE_INTERFACE_DATA ifd, IntPtr detail, int detailSize, out int required, IntPtr devInfo);
}

/// <summary>USB HID 电池类设备（GUID_DEVCLASS_BATTERY），用文档化的电池 IOCTL 读。</summary>
public static class Driver_HidBatteryClass
{
    private readonly record struct Model(ushort Vid, ushort Pid, string Name, DeviceKind Kind);

    private static readonly Model[] kModels =
    {
        new(0x3654, 0x4A55, "QCY H3 Pro", DeviceKind.Headset),
    };

    private static bool IsOf(string path, ushort vid, ushort pid) =>
        path.ToLowerInvariant().Contains($"vid_{vid:x4}&pid_{pid:x4}", StringComparison.Ordinal);

    private static bool Read(string path, out int percent, out bool charging)
    {
        percent = -1; charging = false;
        IntPtr h = HidNative.CreateFileW(path, 0x80000000 | 0x40000000, 0x1 | 0x2, IntPtr.Zero, 3, 0x80 /* FILE_ATTRIBUTE_NORMAL */, IntPtr.Zero);
        if (h == new IntPtr(-1) || h == IntPtr.Zero) return false;
        try
        {
            byte[] wait = new byte[4];
            byte[] tagBuf = new byte[4];
            if (!DeviceIoControl(h, 0x294040 /* IOCTL_BATTERY_QUERY_TAG */, wait, 4, tagBuf, 4, out _, IntPtr.Zero)) return false;
            uint tag = BitConverter.ToUInt32(tagBuf, 0);
            if (tag == 0) return false;
            byte[] q = new byte[12];
            BitConverter.GetBytes(tag).CopyTo(q, 0);           // BatteryTag
            BitConverter.GetBytes(0).CopyTo(q, 4);              // InformationLevel = BatteryInformation
            byte[] info = new byte[36];
            if (!DeviceIoControl(h, 0x294044 /* IOCTL_BATTERY_QUERY_INFORMATION */, q, 12, info, 36, out _, IntPtr.Zero)) return false;
            byte[] ws = new byte[20];
            BitConverter.GetBytes(tag).CopyTo(ws, 0);
            byte[] st = new byte[16];
            if (!DeviceIoControl(h, 0x29404C /* IOCTL_BATTERY_QUERY_STATUS */, ws, 20, st, 16, out _, IntPtr.Zero)) return false;
            uint full = BitConverter.ToUInt32(info, 16);
            uint capacity = BitConverter.ToUInt32(st, 4);
            uint powerState = BitConverter.ToUInt32(st, 0);
            if (full == 0 || full == 0xFFFFFFFF || capacity == 0xFFFFFFFF) return false;
            ulong p = ((ulong)capacity * 100 + full / 2) / full;
            percent = (int)(p > 100 ? 100 : p);
            charging = (powerState & 0x04) != 0;
            return true;
        }
        finally { HidNative.CloseHandle(h); }
    }

    public static void Poll(PollContext ctx)
    {
        List<string>? paths = null;
        foreach (var m in kModels)
        {
            if (ctx.IsClaimed(m.Vid, m.Pid) || ctx.Find(m.Vid, m.Pid).Count == 0) continue;
            paths ??= GenericNative.BatteryInterfacePaths();
            foreach (var p in paths)
            {
                if (!IsOf(p, m.Vid, m.Pid) || !Read(p, out int percent, out bool charging)) continue;
                var s = new DeviceStatus
                {
                    Key = $"hidbatt:{m.Vid:X4}:{m.Pid:X4}",
                    Name = m.Name,
                    Kind = m.Kind,
                    Via = "USB cable",
                    Percent = percent,
                    Charging = charging,
                };
                ctx.Add(s, m.Vid, m.Pid);
                break;
            }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(IntPtr h, uint code, byte[] inBuf, int inLen, byte[] outBuf, int outLen, out int returned, IntPtr ov);
}

/// <summary>Windows 设备属性里的蓝牙电量（与系统“设置 → 蓝牙和设备”显示的是同一个值）。</summary>
public static class Driver_Bluetooth
{
    private static ulong BtAddress(string inst)
    {
        int p = inst.IndexOf("\\DEV_", StringComparison.Ordinal);
        if (p < 0) return 0;
        p += 5;
        if (p + 12 > inst.Length) return 0;
        ulong a = 0;
        for (int i = 0; i < 12; i++)
        {
            char c = inst[p + i];
            int v = c >= '0' && c <= '9' ? c - '0' : c >= 'A' && c <= 'F' ? c - 'A' + 10 : c >= 'a' && c <= 'f' ? c - 'a' + 10 : -1;
            if (v < 0) return 0;
            a = a << 4 | (ulong)v;
        }
        return a;
    }

    private static DeviceKind KindFromClassOfDevice(uint cod)
    {
        uint major = (cod >> 8) & 0x1F, minor = (cod >> 2) & 0x3F;
        if (major == 0x02) return DeviceKind.Phone;
        if (major == 0x04) return DeviceKind.Headset;
        if (major == 0x05)
        {
            if ((minor & 0x0F) == 0x01 || (minor & 0x0F) == 0x02) return DeviceKind.Gamepad;
            if ((minor >> 4) == 1) return DeviceKind.Keyboard;
            if ((minor >> 4) == 2) return DeviceKind.Mouse;
        }
        return DeviceKind.Other;
    }

    private static DeviceKind KindFromCategory(string c)
    {
        if (c == "Communication.Phone" || c.StartsWith("Communication.Phone.", StringComparison.Ordinal)) return DeviceKind.Phone;
        if (c == "Input.Keyboard") return DeviceKind.Keyboard;
        if (c == "Input.Mouse") return DeviceKind.Mouse;
        if (c == "Input.Gaming") return DeviceKind.Gamepad;
        if (c.StartsWith("Communication.Headset", StringComparison.Ordinal) || c == "Audio.Headphones") return DeviceKind.Headset;
        return DeviceKind.Other;
    }

    private static DeviceKind KindFromBleIds(ushort vid, ushort pid)
    {
        if (vid == 0x3151 && pid == 0x4013) return DeviceKind.Keyboard;
        if (vid == 0x19F5 && pid == 0x324A) return DeviceKind.Keyboard;
        if (vid == 0x0C45 && pid == 0xFEFE) return DeviceKind.Keyboard;
        return DeviceKind.Other;
    }

    private static DeviceKind KindFromDuplicateKeyboardCollections(List<HidCollection> all, ushort vid, ushort pid)
    {
        int keyboards = 0;
        foreach (var c in all)
        {
            if (c.Vid != vid || c.Pid != pid || c.UsagePage != 0x01) continue;
            if (c.Usage == 0x06 && ++keyboards >= 2) return DeviceKind.Keyboard;
        }
        return DeviceKind.Other;
    }

    private static string StripServiceSuffix(string n)
    {
        foreach (string suf in new[] { " Hands-Free AG", " Hands-Free", " Avrcp Transport", " Stereo", " Audio Gateway" })
            if (n.Length > suf.Length && n.EndsWith(suf, StringComparison.Ordinal)) return n[..^suf.Length];
        return n;
    }

    private static bool IsSameDeviceName(string vendorName, string btName)
    {
        if (vendorName.Length == 0 || btName.Length < vendorName.Length) return false;
        if (!string.Equals(vendorName, btName[..vendorName.Length], StringComparison.OrdinalIgnoreCase)) return false;
        return btName.Length == vendorName.Length || (btName.Length >= vendorName.Length + 3 && btName.Substring(vendorName.Length, 3) == " - ");
    }

    public static void Poll(PollContext ctx)
    {
        IntPtr di = GenericNative.SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, GenericNative.DIGCF_ALLCLASSES | GenericNative.DIGCF_PRESENT);
        if (di == IntPtr.Zero || di == new IntPtr(-1)) return;

        var containerName = new Dictionary<string, string>();
        var containerCod = new Dictionary<string, uint>();
        var containerCat = new Dictionary<string, string>();
        var containerConn = new Dictionary<string, bool>();
        var battery = new Dictionary<string, (int pct, string name, bool connected)>();

        try
        {
            var dd = new GenericNative.SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<GenericNative.SP_DEVINFO_DATA>() };
            var sb = new StringBuilder(512);
            for (uint i = 0; GenericNative.SetupDiEnumDeviceInfo(di, i, ref dd); i++)
            {
                sb.Clear();
                if (!GenericNative.SetupDiGetDeviceInstanceIdW(di, ref dd, sb, 512, out _)) continue;
                string inst = sb.ToString();
                if (!inst.StartsWith("BTHENUM\\", StringComparison.Ordinal) && !inst.StartsWith("BTHLE\\", StringComparison.Ordinal) && !inst.StartsWith("BTHLEDEVICE\\", StringComparison.Ordinal)) continue;

                string cid = inst;
                var cb = GenericNative.ReadProp(di, ref dd, GenericNative.PkContainerId, out uint ct);
                if (cb != null && ct == GenericNative.DEVPROP_TYPE_GUID) cid = new Guid(cb).ToString("B").ToUpperInvariant();

                string name = GenericNative.StrProp(di, ref dd, GenericNative.PkFriendlyName);
                if (name.Length == 0) name = GenericNative.StrProp(di, ref dd, GenericNative.PkDeviceDesc);
                if (inst.StartsWith("BTHENUM\\DEV_", StringComparison.Ordinal) || inst.StartsWith("BTHLE\\DEV_", StringComparison.Ordinal))
                {
                    containerName[cid] = name;
                    var codb = GenericNative.ReadProp(di, ref dd, GenericNative.PkClassOfDevice, out uint ct2);
                    if (codb != null && ct2 == GenericNative.DEVPROP_TYPE_UINT32) containerCod[cid] = BitConverter.ToUInt32(codb, 0);
                    string cat = GenericNative.StrProp(di, ref dd, GenericNative.PkContainerCategory);
                    if (cat.Length > 0) containerCat[cid] = cat;
                    var connb = GenericNative.ReadProp(di, ref dd, GenericNative.PkIsConnected, out uint ct3);
                    if (connb != null && ct3 == GenericNative.DEVPROP_TYPE_BOOLEAN)
                        containerConn[cid] = (containerConn.TryGetValue(cid, out bool prev) && prev) || connb[0] != 0;
                }

                var pb = GenericNative.ReadProp(di, ref dd, GenericNative.PkBtBattery, out uint pt);
                if (pb == null || pt != GenericNative.DEVPROP_TYPE_BYTE) continue;
                byte pct = pb[0];
                bool conn = true;
                var pconn = GenericNative.ReadProp(di, ref dd, GenericNative.PkIsConnected, out uint pct2);
                if (pconn != null && pct2 == GenericNative.DEVPROP_TYPE_BOOLEAN) conn = pconn[0] != 0;
                if (GenericNative.CM_Get_DevNode_Status(out uint st, out _, (uint)dd.DevInst, 0) == 0 && (st & 0x00000400) != 0) continue;
                if (pct > 100) continue;
                if (battery.TryGetValue(cid, out var prevB) && prevB.connected && !conn) continue;
                battery[cid] = (pct, StripServiceSuffix(name), conn);
            }
        }
        finally { GenericNative.SetupDiDestroyDeviceInfoList(di); }

        // 收集每个 HID 集合的容器与对应 (vid,pid)，并标记上面驱动已经报过的容器
        var reported = new HashSet<string>();
        var hidIds = new Dictionary<string, (ushort vid, ushort pid)>();
        foreach (var c in ctx.Colls)
        {
            string cont = GenericNative.ContainerOf(c.Path);
            if (cont.Length == 0) continue;
            hidIds[cont] = (c.Vid, c.Pid);
            if (ctx.IsClaimed(c.Vid, c.Pid)) reported.Add(cont);
        }

        foreach (var (cid, f) in battery)
        {
            if (reported.Contains(cid)) continue;
            bool online = containerConn.TryGetValue(cid, out bool cc) ? cc : f.connected;
            string name = containerName.TryGetValue(cid, out string? cn) && cn.Length > 0 ? cn : f.name;
            if (name.Length == 0) name = "Bluetooth device";
            var s = new DeviceStatus { Key = "bt:" + cid, Name = name };
            bool dup = false;
            foreach (var other in ctx.Out)
            {
                if (other.Key == s.Key) { dup = true; break; }
                if (!other.Key.StartsWith("bt:", StringComparison.Ordinal) && IsSameDeviceName(other.Name, s.Name)) { dup = true; break; }
            }
            if (dup) continue;
            s.Via = "Bluetooth";
            s.Connected = online;
            s.Percent = f.pct == 0 ? -1 : f.pct; // Windows 对没读到过的电量报 0
            s.Kind = containerCod.TryGetValue(cid, out uint cod) ? KindFromClassOfDevice(cod) : DeviceKind.Other;
            if (s.Kind == DeviceKind.Other && containerCat.TryGetValue(cid, out string? cat)) s.Kind = KindFromCategory(cat);
            if (hidIds.TryGetValue(cid, out var ids))
            {
                s.Vid = ids.vid;
                if (s.Kind == DeviceKind.Other) s.Kind = KindFromBleIds(ids.vid, ids.pid);
                if (s.Kind == DeviceKind.Other) s.Kind = BatteryUtil.KindFromCollections(ctx.Colls, ids.vid, ids.pid);
                if (s.Kind == DeviceKind.Mouse)
                {
                    var strong = KindFromDuplicateKeyboardCollections(ctx.Colls, ids.vid, ids.pid);
                    if (strong != DeviceKind.Other) s.Kind = strong;
                }
            }
            if (s.Kind == DeviceKind.Other) s.Kind = BatteryUtil.GuessKind(s.Name);
            if (s.Name.Equals("major iv", StringComparison.OrdinalIgnoreCase) || s.Name.Equals("marshall major iv", StringComparison.OrdinalIgnoreCase) ||
                s.Name.Equals("major 4", StringComparison.OrdinalIgnoreCase) || s.Name.Equals("marshall major 4", StringComparison.OrdinalIgnoreCase))
            {
                s.Name = "Marshall Major IV";
                s.Kind = DeviceKind.Headset;
            }
            ctx.Out.Add(s);
            ctx.BtContainers.Add(cid);
        }
    }
}

/// <summary>
/// 任何厂商的 HID 标准电量用途：Generic Device Controls 页 0x06 的 Battery Strength（0x20）与
/// Battery System 页 0x85 的 Absolute State Of Charge（0x65），在特性报告或输入报告里读取。
/// </summary>
public static class Driver_GenericHid
{
    private const int HidpInput = 0, HidpFeature = 2;
    private const uint HidpStatusSuccess = 0x00110000;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct HidValueCaps
    {
        public ushort UsagePage;
        public byte ReportId;
        public byte IsAlias;
        public ushort BitField;
        public ushort LinkCollection;
        public ushort LinkUsage;
        public ushort LinkUsagePage;
        public byte IsRange;
        public byte IsStringRange;
        public byte IsDesignatorRange;
        public byte IsAbsolute;
        public byte HasNull;
        public byte Reserved;
        public ushort BitSize;
        public ushort ReportCount;
        public ushort R2, R3, R4, R5, R6;
        public uint UnitsExp;
        public uint Units;
        public int LogicalMin;
        public int LogicalMax;
        public int PhysicalMin;
        public int PhysicalMax;
        // union: Range { UsageMin, UsageMax, ... } / NotRange { Usage, ... }
        public ushort UsageMin;
        public ushort UsageMax;
        public ushort U1, U2, U3, U4, U5, U6;
    }

    [DllImport("hid.dll")] private static extern uint HidP_MaxUsageListLength(int reportType, ushort usagePage, IntPtr pp);
    [DllImport("hid.dll")] private static extern int HidP_GetUsages(int reportType, ushort usagePage, ushort linkCollection, uint[] usageList, ref uint usageLength, IntPtr pp, byte[] report, uint reportLength);
    [DllImport("hid.dll")] private static extern int HidP_GetValueCaps(int reportType, IntPtr valueCaps, ref ushort length, IntPtr pp);
    [DllImport("hid.dll")] private static extern int HidP_GetUsageValue(int reportType, ushort usagePage, ushort linkCollection, ushort usage, out uint value, IntPtr pp, byte[] report, uint reportLength);
    [DllImport("hid.dll")] private static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr pp);
    [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(IntPtr pp);
    [DllImport("hid.dll")] private static extern bool HidD_GetFeature(IntPtr h, byte[] data, int len);
    [DllImport("hid.dll")] private static extern bool HidD_GetInputReport(IntPtr h, byte[] data, int len);

    private static bool IsBatteryUsage(ushort page, ushort usage) =>
        (page == 0x06 && usage == 0x20) || (page == 0x85 && usage == 0x65);

    private static void ReadHidCharge(int type, IntPtr pp, byte[] report, DeviceStatus s)
    {
        bool charging = false, full = false, ac = false, discharging = false;
        uint max = HidP_MaxUsageListLength(type, 0x85, pp);
        if (max > 0)
        {
            uint[] on = new uint[max];
            uint count = max;
            if ((uint)HidP_GetUsages(type, 0x85, 0, on, ref count, pp, report, (uint)report.Length) == HidpStatusSuccess)
            {
                for (int i = 0; i < count; i++)
                {
                    charging |= on[i] == 0x44;
                    discharging |= on[i] == 0x45;
                    full |= on[i] == 0x46;
                    ac |= on[i] == 0xD0;
                }
            }
        }
        ushort n = 0;
        HidP_GetValueCaps(type, IntPtr.Zero, ref n, pp);
        if (n > 0)
        {
            int size = Marshal.SizeOf<HidValueCaps>();
            for (int attempt = 0; attempt < 2; attempt++)
            {
                IntPtr buf = Marshal.AllocHGlobal(size * n);
                try
                {
                    ushort cnt = n;
                    if ((uint)HidP_GetValueCaps(type, buf, ref cnt, pp) != HidpStatusSuccess) break;
                    for (int i = 0; i < cnt; i++)
                    {
                        var v = Marshal.PtrToStructure<HidValueCaps>(buf + i * size);
                        ushort u = v.IsRange != 0 ? v.UsageMin : v.UsageMin; // 联合体首字段都是 UsageMin/Usage
                        if (v.UsagePage != 0x85 || (u != 0x44 && u != 0x45 && u != 0x46 && u != 0xD0)) continue;
                        if ((uint)HidP_GetUsageValue(type, 0x85, v.LinkCollection, u, out uint val, pp, report, (uint)report.Length) != HidpStatusSuccess || val == 0) continue;
                        charging |= u == 0x44;
                        discharging |= u == 0x45;
                        full |= u == 0x46;
                        ac |= u == 0xD0;
                    }
                    break;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }
        s.Full = full;
        s.Charging = charging || full || (ac && !discharging);
    }

    public static void Poll(PollContext ctx)
    {
        var digitizers = new HashSet<(ushort, ushort)>();
        foreach (var c in ctx.Colls)
            if (c.UsagePage == 0x0D) digitizers.Add((c.Vid, c.Pid));

        foreach (var c in ctx.Colls)
        {
            if (ctx.IsClaimed(c.Vid, c.Pid)) continue;
            if (c.UsagePage == 0x84 || c.UsagePage == 0x85) continue; // UPS / 电源
            if (digitizers.Contains((c.Vid, c.Pid))) continue;        // 数位板/手写屏
            if (c.NumberFeatureValueCaps == 0 && c.NumberInputValueCaps == 0) continue;
            if (ctx.BtContainers.Count > 0 && ctx.BtContainers.Contains(GenericNative.ContainerOf(c.Path))) continue;

            IntPtr h = HidNative.CreateFileW(c.Path, 0, 0x1 | 0x2, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h == new IntPtr(-1) || h == IntPtr.Zero) continue;
            try
            {
                if (!HidD_GetPreparsedData(h, out IntPtr pp)) continue;
                try
                {
                    int pct = -1;
                    var s = new DeviceStatus();
                    foreach (int type in new[] { HidpFeature, HidpInput })
                    {
                        int n = type == HidpFeature ? c.NumberFeatureValueCaps : c.NumberInputValueCaps;
                        int len = type == HidpFeature ? c.FeatLen : c.InLen;
                        if (n == 0 || len == 0) continue;
                        int size = Marshal.SizeOf<HidValueCaps>();
                        IntPtr buf = Marshal.AllocHGlobal(size * n);
                        try
                        {
                            ushort cnt = (ushort)n;
                            if ((uint)HidP_GetValueCaps(type, buf, ref cnt, pp) != HidpStatusSuccess) continue;
                            for (int i = 0; i < cnt && pct < 0; i++)
                            {
                                var v = Marshal.PtrToStructure<HidValueCaps>(buf + i * size);
                                ushort u = v.UsageMin;
                                if (!IsBatteryUsage(v.UsagePage, u)) continue;
                                byte[] rep = new byte[len];
                                rep[0] = v.ReportId;
                                bool got = type == HidpFeature ? HidD_GetFeature(h, rep, len) : HidD_GetInputReport(h, rep, len);
                                if (!got) continue;
                                if ((uint)HidP_GetUsageValue(type, v.UsagePage, v.LinkCollection, u, out uint val, pp, rep, (uint)len) != HidpStatusSuccess) continue;
                                bool percentQuirk = c.Vid == 0x05AC && val <= 100;
                                if (percentQuirk) pct = (int)val;
                                else if (v.LogicalMax > v.LogicalMin) pct = BatteryUtil.Clamp100((int)(((long)val - v.LogicalMin) * 100 / (v.LogicalMax - v.LogicalMin)));
                                else if (val <= 100) pct = (int)val;
                                if (pct >= 0) ReadHidCharge(type, pp, rep, s);
                            }
                        }
                        finally { Marshal.FreeHGlobal(buf); }
                        if (pct >= 0) break;
                    }
                    if (pct < 0) continue;
                    s.Name = BatteryUtil.HidProduct(c);
                    if (s.Name.Length == 0) s.Name = "Wireless device";
                    s.Key = "hid:" + BatteryUtil.Hex4(c.Vid) + ":" + BatteryUtil.Hex4(c.Pid);
                    s.Via = "HID";
                    s.Kind = BatteryUtil.KindFromCollections(ctx.Colls, c.Vid, c.Pid);
                    if (s.Kind == DeviceKind.Other) s.Kind = BatteryUtil.GuessKind(s.Name);
                    s.Percent = pct == 0 && !s.Charging ? -1 : BatteryUtil.Clamp100(pct);
                    ctx.Add(s, c.Vid, c.Pid);
                }
                finally { HidD_FreePreparsedData(pp); }
            }
            finally { HidNative.CloseHandle(h); }
        }
    }
}
