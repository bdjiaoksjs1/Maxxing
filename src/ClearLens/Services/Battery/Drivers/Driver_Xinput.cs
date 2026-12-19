using System.Runtime.InteropServices;

namespace ClearLens.Services.Battery;

/// <summary>
/// Xbox 手柄（XInput 回退路径）。对应 xinput.cpp。
/// 枚举/匹配方式：XInput 按 1..4 号槽位查询，不依赖固定 VID:PID；
/// 可选的未文档化出口（ordinal 108，XInputGetCapabilitiesEx 扩展）用于回读手柄的 VID/PID，
/// 以跳过已被厂商驱动占用的设备，并判断是否为 Xbox 360 协议手柄。
/// 档位为粗略四档（Empty / Low / Medium / Full），以 LevelText 文字展示，百分比只填充电量条。
///
/// 说明：C++ 里还有一条 Windows.Gaming.Input（WinRT）精确电量路径 PollWgi，本沙盒未移植，原因见该私有方法注释。
/// </summary>
public static class Driver_Xinput
{
    private const uint ERROR_SUCCESS = 0;

    private const byte BATTERY_TYPE_DISCONNECTED = 0x00;
    private const byte BATTERY_TYPE_WIRED = 0x01;
    private const byte BATTERY_TYPE_UNKNOWN = 0xFF;

    private const byte BATTERY_DEVTYPE_GAMEPAD = 0x00;
    private const byte BATTERY_DEVTYPE_HEADSET = 0x01;

    private const uint LOAD_LIBRARY_SEARCH_SYSTEM32 = 0x00000800;

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_GAMEPAD
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_VIBRATION
    {
        public ushort wLeftMotorSpeed;
        public ushort wRightMotorSpeed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_CAPABILITIES
    {
        public byte Type;
        public byte SubType;
        public ushort Flags;
        public XINPUT_GAMEPAD Gamepad;
        public XINPUT_VIBRATION Vibration;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_STATE
    {
        public uint dwPacketNumber;
        public XINPUT_GAMEPAD Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_BATTERY_INFORMATION
    {
        public byte BatteryType;
        public byte BatteryLevel;
    }

    // 未文档化 xinput1_4 出口（ordinal 108）：capabilities 加上手柄的 USB 厂商/产品 ID。
    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_CAPS_EX
    {
        public XINPUT_CAPABILITIES caps;
        public ushort vid;
        public ushort pid;
        public ushort version;
        public ushort unk1;
        public uint unk2;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint GetBatteryFn(uint user, byte type, ref XINPUT_BATTERY_INFORMATION bi);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint GetStateFn(uint user, ref XINPUT_STATE state);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint GetCapsExFn(uint a, uint b, uint c, ref XINPUT_CAPS_EX cx);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryExW(string lpFileName, IntPtr hFile, uint dwFlags);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);
    [DllImport("kernel32.dll", EntryPoint = "GetProcAddress", SetLastError = true)]
    private static extern IntPtr GetProcAddressOrdinal(IntPtr hModule, IntPtr lpProcName);

    private sealed class XInputApi
    {
        public GetBatteryFn? Battery;
        public GetStateFn? State;
        public GetCapsExFn? CapsEx;
    }

    private static readonly XInputApi _api = LoadXInput();

    private static XInputApi LoadXInput()
    {
        var a = new XInputApi();
        foreach (string dll in new[] { "xinput1_4.dll", "xinput9_1_0.dll" })
        {
            IntPtr m = LoadLibraryExW(dll, IntPtr.Zero, LOAD_LIBRARY_SEARCH_SYSTEM32);
            if (m == IntPtr.Zero) continue;

            IntPtr pBattery = GetProcAddress(m, "XInputGetBatteryInformation");
            IntPtr pState = GetProcAddress(m, "XInputGetState");
            IntPtr pCaps = GetProcAddressOrdinal(m, (IntPtr)108);

            if (pBattery != IntPtr.Zero) a.Battery = Marshal.GetDelegateForFunctionPointer<GetBatteryFn>(pBattery);
            if (pState != IntPtr.Zero) a.State = Marshal.GetDelegateForFunctionPointer<GetStateFn>(pState);
            if (pCaps != IntPtr.Zero) a.CapsEx = Marshal.GetDelegateForFunctionPointer<GetCapsExFn>(pCaps);

            if (a.Battery != null && a.State != null) break;
        }
        return a;
    }

    // ---- coarse_level.h 内联 ----

    // Xbox 360 (XUSB) 手柄只知道四档电量。XInput 模式下的许多第三方手柄（Flydigi Dune Fox / Direwolf 3、
    // 8BitDo、GameSir）自报为有线 Xbox 360 手柄 045E:028E，或经 Xbox 360 无线接收器（045E:0719、02A1）接入。
    // 这些手柄在 Windows.Gaming.Input 的电量报告里没有测量值（一只 Flydigi 恒为 100%），留给 XInput 回退以文字显示档位。
    private static bool IsXusbPad(ushort vid, ushort pid) =>
        vid == 0x045E && (pid == 0x028E || pid == 0x0719 || pid == 0x02A1);

    // 哪些厂商的手柄经 Windows.Gaming.Input 上报真实电量：微软自家 Xbox One / Series 手柄、
    // Xbox（GIP）模式的 GameSir（如接收器上的 G7 Pro，3537:105E）、8BitDo 获 Xbox 授权的
    // Ultimate 3 Controller for Xbox（2DC8:2072，其接收器无 HID 接口）。
    private static bool WgiHasRealBattery(ushort vid, ushort pid)
    {
        if (vid == 0x2DC8) return pid == 0x2072;
        return (vid == 0x045E || vid == 0x3537) && !IsXusbPad(vid, pid);
    }

    // XInput BATTERY_LEVEL_EMPTY / LOW / MEDIUM / FULL（0..3）。
    private static (int percent, string text) FromXInput(byte level) => level switch
    {
        0 => (5, "Empty"),
        1 => (25, "Low"),
        2 => (60, "Medium"),
        _ => (100, "Full"),
    };

    /// <summary>
    /// Windows.Gaming.Input 精确电量读取（C++ PollWgi）未移植。
    /// net10.0-windows 默认不携带 Windows.Gaming.Input 的 WinRT 投影程序集，契约又禁止新增 NuGet 包，
    /// 因此无法在本类内直接调用 IRawGameControllerStatics / IBatteryReport。
    /// 后续二选一：在 HidCore 层补一套 WinRT 原始 COM（roapi.dll 激活工厂 + 手写 vtable）封装，
    /// 或引入 Microsoft.Windows.SDK.NET.Ref 投影包后按 C++ 逻辑接回。当前返回 0（无精确设备），thirdParty 计 0。
    /// </summary>
    private static int PollWgi(PollContext ctx, ref int thirdParty)
    {
        thirdParty = 0;
        return 0;
    }

    public static void Poll(PollContext ctx)
    {
        // 蓝牙上的 Xbox 手柄可能已带真实百分比列入。
        bool btXbox = false;
        foreach (var s in ctx.Out)
            btXbox |= s.Via == "Bluetooth" && s.Name.Contains("Xbox", StringComparison.Ordinal);

        int thirdParty = 0;
        int precise = btXbox ? 0 : PollWgi(ctx, ref thirdParty);
        // GameSir 手柄即使没插耳机也会用自家电量（"Full"）应答耳机查询；所有精确显示的手柄都是第三方时跳过耳机。
        bool skipHeadset = precise > 0 && thirdParty == precise;

        var api = _api;
        if (api.Battery == null || api.State == null) return;

        bool Query(uint user, byte type, ref XINPUT_BATTERY_INFORMATION bi)
        {
            bi = default;
            return api.Battery!(user, type, ref bi) == ERROR_SUCCESS &&
                   bi.BatteryType != BATTERY_TYPE_DISCONNECTED &&
                   bi.BatteryType != BATTERY_TYPE_WIRED;
        }

        for (uint user = 0; user < 4; user++)
        {
            // Xbox 无线接收器对空槽位也应答电量查询（一只手柄被报成四个 "Medium" 耳机），只看接入手柄的槽位。
            XINPUT_STATE state = default;
            if (api.State!(user, ref state) != ERROR_SUCCESS) continue;

            // 已有厂商驱动读取的手柄（如 GameSir Cyclone Pro 接收器，XInput 报为 "Full" 的 Xbox 360 手柄）跳过。
            XINPUT_CAPS_EX cx = default;
            bool knownPad = api.CapsEx != null && api.CapsEx(1, user, 0, ref cx) == ERROR_SUCCESS && cx.vid != 0;
            if (knownPad && ctx.IsClaimed(cx.vid, cx.pid)) continue;

            // Xbox 360 协议手柄（XInput 模式的第三方手柄）从不在精确名单里。
            bool coarseOnly = knownPad && !WgiHasRealBattery(cx.vid, cx.pid);

            XINPUT_BATTERY_INFORMATION pad = default;
            bool hasPad = Query(user, BATTERY_DEVTYPE_GAMEPAD, ref pad);

            foreach (byte type in new[] { BATTERY_DEVTYPE_GAMEPAD, BATTERY_DEVTYPE_HEADSET })
            {
                if (type == BATTERY_DEVTYPE_GAMEPAD && (btXbox || precise > 0) && !coarseOnly) continue;  // 已精确显示
                if (type == BATTERY_DEVTYPE_HEADSET && skipHeadset) continue;

                XINPUT_BATTERY_INFORMATION bi = default;
                if (type == BATTERY_DEVTYPE_GAMEPAD)
                {
                    if (!hasPad) continue;
                    bi = pad;
                }
                else
                {
                    if (!Query(user, type, ref bi)) continue;
                    // 没插耳机时，耳机查询仍可能返回未知类型。
                    if (bi.BatteryType == BATTERY_TYPE_UNKNOWN) continue;
                    // Xbox One / Series 手柄把自身电量回显给耳机查询（幻影耳机都读 "Medium"，与手柄相同）；
                    // 这些手柄的耳机由手柄供电，回显不是耳机。
                    if (hasPad && bi.BatteryType == pad.BatteryType && bi.BatteryLevel == pad.BatteryLevel) continue;
                }

                var s = new DeviceStatus
                {
                    Key = "xinput:" + user + ":" + type,
                    Name = type == BATTERY_DEVTYPE_GAMEPAD ? "Xbox controller " + (user + 1) : "Xbox headset",
                    Kind = type == BATTERY_DEVTYPE_GAMEPAD ? DeviceKind.Gamepad : DeviceKind.Headset,
                    Via = "Xbox Wireless"
                };
                var (pct, text) = FromXInput(bi.BatteryLevel);
                // 只有粗略档位：以文字（"Medium"）展示，百分比只填充电量条。
                s.Percent = pct;
                s.LevelText = text;
                ctx.Out.Add(s);
            }
        }
    }
}
