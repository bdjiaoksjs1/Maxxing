using System.Runtime.InteropServices;

namespace Maxxing.Services.Battery;

/// <summary>
/// Windows.Gaming.Input（WinRT）原始 COM 封装：不依赖 NuGet 投影，直接激活
/// IRawGameControllerStatics 并调用 IGameControllerBatteryInfo.TryGetBatteryReport。
/// 适用于微软 Xbox 无线手柄、Xbox 模式的盖世小鸡 / 8BitDo 等会通过 WinRT 上报电量的手柄。
/// WinRT 元数据（Windows.Gaming.winmd）里这些接口的 IID 与方法顺序固定，所以这里手写 vtable。
/// </summary>
internal static class WgiBattery
{
    private static readonly Guid IID_IRawGameControllerStatics = new("EB8D0792-E95A-4B19-AFC7-0A59F8BF759E");
    private static readonly Guid IID_IRawGameController = new("7CAD6D91-A7E1-4F71-9A78-33E9C5DFEA62");
    private static readonly Guid IID_IRawGameController2 = new("43C0C035-BB73-4756-A787-3ED6BEA617BD");
    private static readonly Guid IID_IGameController = new("1BAF6522-5F64-42C5-8267-B9FE2215BFBD");
    private static readonly Guid IID_IGameControllerBatteryInfo = new("DCEEC681-3963-4DA6-955D-553F3B6F6161");
    private static readonly Guid IID_IBatteryReport = new("C9858C3A-4E13-420A-A8D0-24F18F395401");
    private static readonly Guid IID_IReferenceInt32 = new("548CEFBD-BC8A-5FA0-8DF2-957440FC8BF4");

    [DllImport("api-ms-win-core-winrt-l1-1-0.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string src, int len, out IntPtr hstring);
    [DllImport("api-ms-win-core-winrt-l1-1-0.dll")]
    private static extern int WindowsDeleteString(IntPtr hstring);
    [DllImport("api-ms-win-core-winrt-string-l1-1-0.dll")]
    private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint len);
    [DllImport("api-ms-win-core-winrt-l1-1-0.dll")]
    private static extern int RoGetActivationFactory(IntPtr classId, ref Guid iid, out IntPtr factory);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int QueryInterfaceFn(IntPtr self, ref Guid iid, out IntPtr ppv);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReleaseFn(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetPtrFn(IntPtr self, out IntPtr val);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetUIntFn(IntPtr self, out uint val);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetIntFn(IntPtr self, out int val);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetByteFn(IntPtr self, out byte val);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetAtFn(IntPtr self, uint index, out IntPtr item);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int TryGetBatteryReportFn(IntPtr self, out IntPtr report);

    private static T Vt<T>(IntPtr obj, int slot) where T : Delegate
    {
        IntPtr vtbl = Marshal.ReadIntPtr(obj);
        IntPtr fn = Marshal.ReadIntPtr(vtbl, slot * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer<T>(fn);
    }

    private static int Qi(IntPtr obj, Guid iid, out IntPtr ppv) => Vt<QueryInterfaceFn>(obj, 0)(obj, ref iid, out ppv);

    private static void Release(IntPtr obj)
    {
        if (obj != IntPtr.Zero) Vt<ReleaseFn>(obj, 2)(obj);
    }

    private static IntPtr Activate(string className, Guid iid)
    {
        if (WindowsCreateString(className, className.Length, out IntPtr hs) < 0) return IntPtr.Zero;
        try
        {
            return RoGetActivationFactory(hs, ref iid, out IntPtr factory) >= 0 ? factory : IntPtr.Zero;
        }
        finally
        {
            WindowsDeleteString(hs);
        }
    }

    private static string ReadHString(IntPtr h)
    {
        if (h == IntPtr.Zero) return "";
        IntPtr p = WindowsGetStringRawBuffer(h, out uint len);
        return p == IntPtr.Zero || len == 0 ? "" : Marshal.PtrToStringUni(p, (int)len) ?? "";
    }

    /// <summary>把 BatteryReport 的 剩余容量 / 满电容量 换算成 0..100。微软对多数手柄只给 100/70/40/10 的粗略容量。</summary>
    internal static int PercentFromCapacity(int remainingMwh, int fullMwh)
    {
        if (fullMwh <= 0 || remainingMwh < 0) return -1;
        double pct = remainingMwh * 100.0 / fullMwh;
        return Math.Clamp((int)Math.Round(pct, MidpointRounding.AwayFromZero), 0, 100);
    }

    private static bool ReadNullableInt(IntPtr report, int slot, out int value)
    {
        value = 0;
        if (Vt<GetPtrFn>(report, slot)(report, out IntPtr reference) < 0 || reference == IntPtr.Zero) return false;
        try
        {
            if (Qi(reference, IID_IReferenceInt32, out IntPtr iref) < 0 || iref == IntPtr.Zero) return false;
            try
            {
                return Vt<GetIntFn>(iref, 6)(iref, out value) >= 0;
            }
            finally { Release(iref); }
        }
        finally { Release(reference); }
    }

    private sealed class Reading
    {
        public ushort Vid;
        public ushort Pid;
        public string Name = "";
        public bool IsWireless;
        public int Percent = -1;
        public bool Charging;
        public uint DesignMwh;
        public uint FullMwh;
    }

    private static Reading? ReadOne(IntPtr item)
    {
        ushort vid = 0, pid = 0;
        if (Qi(item, IID_IRawGameController, out IntPtr raw) >= 0 && raw != IntPtr.Zero)
        {
            try
            {
                Vt<GetUIntFn>(raw, 10)(raw, out uint v);
                Vt<GetUIntFn>(raw, 9)(raw, out uint p);
                vid = (ushort)Math.Clamp(v, 0u, 0xFFFFu);
                pid = (ushort)Math.Clamp(p, 0u, 0xFFFFu);
            }
            finally { Release(raw); }
        }

        var r = new Reading { Vid = vid, Pid = pid };
        if (Qi(item, IID_IGameController, out IntPtr gc) >= 0 && gc != IntPtr.Zero)
        {
            try
            {
                if (Vt<GetByteFn>(gc, 13)(gc, out byte w) >= 0) r.IsWireless = w != 0;
            }
            finally { Release(gc); }
        }
        if (Qi(item, IID_IRawGameController2, out IntPtr raw2) >= 0 && raw2 != IntPtr.Zero)
        {
            try
            {
                if (Vt<GetPtrFn>(raw2, 8)(raw2, out IntPtr hs) >= 0 && hs != IntPtr.Zero)
                {
                    r.Name = ReadHString(hs).Trim();
                    WindowsDeleteString(hs);
                }
            }
            finally { Release(raw2); }
        }

        if (Qi(item, IID_IGameControllerBatteryInfo, out IntPtr bi) < 0 || bi == IntPtr.Zero) return null;
        try
        {
            if (Vt<TryGetBatteryReportFn>(bi, 6)(bi, out IntPtr rep) < 0 || rep == IntPtr.Zero) return null;
            try
            {
                if (Qi(rep, IID_IBatteryReport, out IntPtr br) < 0 || br == IntPtr.Zero) return null;
                try
                {
                    // IBatteryReport 方法顺序：ChargeRate(6) / Design(7) / Full(8) / Remaining(9) / Status(10)
                    int full = 0, remaining = 0;
                    ReadNullableInt(br, 8, out full);
                    ReadNullableInt(br, 9, out remaining);
                    int pct = PercentFromCapacity(remaining, full);
                    if (pct < 0) return null;

                    r.Percent = pct;
                    r.FullMwh = full > 0 ? (uint)full : 0;
                    if (ReadNullableInt(br, 7, out int design) && design > 0) r.DesignMwh = (uint)design;
                    int chargeRate = 0;
                    bool hasChargeRate = ReadNullableInt(br, 6, out chargeRate);
                    int status = 0;
                    bool hasStatus = Vt<GetIntFn>(br, 10)(br, out status) >= 0;
                    r.Charging = (hasStatus && status == 3) || (hasChargeRate && chargeRate > 0);
                    return r;
                }
                finally { Release(br); }
            }
            finally { Release(rep); }
        }
        finally { Release(bi); }
    }

    /// <summary>枚举全部 RawGameController 并返回带电量报告的手柄；没有设备或系统不支持时返回空列表。</summary>
    public static List<DeviceStatus> ReadAll()
    {
        var result = new List<DeviceStatus>();
        IntPtr statics = IntPtr.Zero;
        try
        {
            statics = Activate("Windows.Gaming.Input.RawGameController", IID_IRawGameControllerStatics);
            if (statics == IntPtr.Zero) return result;
            if (Vt<GetPtrFn>(statics, 10)(statics, out IntPtr vec) < 0 || vec == IntPtr.Zero) return result;
            try
            {
                if (Vt<GetUIntFn>(vec, 7)(vec, out uint count) < 0) return result;
                for (uint i = 0; i < count; i++)
                {
                    if (Vt<GetAtFn>(vec, 6)(vec, i, out IntPtr item) < 0 || item == IntPtr.Zero) continue;
                    try
                    {
                        Reading? rd = null;
                        try { rd = ReadOne(item); } catch { }
                        if (rd == null || rd.Percent < 0) continue;

                        string name = rd.Name;
                        if (name.Length == 0)
                        {
                            name = rd.Vid switch
                            {
                                0x045E => "Xbox Wireless Controller",
                                0x3537 => "GameSir Controller",
                                0x2DC8 => "8BitDo Controller",
                                _ => "Game Controller",
                            };
                        }
                        const ushort kVidXbox = 0x045E, kPidXboxBt = 0x02FD;
                        string via = !rd.IsWireless ? "USB cable"
                            : rd.Vid == kVidXbox && rd.Pid == kPidXboxBt ? "Bluetooth"
                            : "Xbox Wireless";
                        result.Add(new DeviceStatus
                        {
                            Key = "wgi:" + rd.Vid.ToString("X4") + ":" + rd.Pid.ToString("X4"),
                            Name = name,
                            Kind = DeviceKind.Gamepad,
                            Via = via,
                            Percent = rd.Percent,
                            Charging = rd.Charging,
                            Full = rd.Percent >= 100,
                            Connected = true,
                            HasCapacity = rd.DesignMwh > 0 && rd.FullMwh > 0,
                            DesignCapacityMwh = rd.DesignMwh,
                            FullChargeCapacityMwh = rd.FullMwh,
                            Vid = rd.Vid,
                            Driver = "Windows.Gaming.Input",
                        });
                    }
                    finally { Release(item); }
                }
            }
            finally { Release(vec); }
        }
        catch
        {
            // WinRT 不可用或设备热拔插导致枚举失败时，安静回退到 XInput / 其它驱动。
        }
        finally
        {
            Release(statics);
        }
        return result;
    }
}