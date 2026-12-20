using System.Diagnostics;

namespace ClearLens.Services.Battery;

public sealed class PollResult
{
    public List<DeviceStatus> Devices = new();
    public long ElapsedMs;
    public int VendorDrivers;
    public int TotalDrivers;
    public int CollectionCount;
    public HashSet<(ushort Vid, ushort Pid)> PresentProducts = new();
    public List<string> Errors = new();
}

/// <summary>
/// 轮询调度器：一次枚举本机 HID 集合，按既定顺序调用各厂商驱动，
/// 最后调用 Windows 标准电量页 / 蓝牙属性 / 通用 HID 回退；驱动报过的 vid:pid 会被 Claim，
/// 后续回退驱动不会重复报同一台设备；相同 key 只保留第一条。
/// </summary>
public static class BatteryEngine
{
    public sealed class DriverEntry
    {
        public string Name = "";
        public bool Vendor = true;
        public Action<PollContext> Poll = _ => { };
        public DriverEntry() { }
        public DriverEntry(string name, bool vendor, Action<PollContext> poll) { Name = name; Vendor = vendor; Poll = poll; }
    }

    private static readonly Lazy<List<DriverEntry>> Registry = new(BuildRegistry);

    public static List<DriverEntry> Drivers => Registry.Value;

/// <summary>厂商驱动（会 Claim 设备的私有协议驱动）。顺序固定：先各厂商专用驱动，再通用回退。</summary>
    private static void RegisterVendorDrivers(List<DriverEntry> list)
    {
        // —— 鼠标 / 键盘 / 耳机私有协议 ——
        list.Add(new("Glorious 协议", true, Driver_Glorious.Poll));
        list.Add(new("达尔优协议", true, Driver_Dareu.Poll));
        list.Add(new("ATK / HECATE 协议", true, Driver_AtkKeyboard.Poll));
        list.Add(new("Pulsar 协议", true, Driver_Pulsar.Poll));
        list.Add(new("Keychron 协议", true, Driver_Keychron.Poll));
        list.Add(new("I-CHIP 键盘协议", true, Driver_IChipKeyboard.Poll));
        list.Add(new("CHERRY 协议", true, Driver_Cherry.Poll));
        list.Add(new("NuPhy 协议", true, Driver_Nuphy.Poll));
        list.Add(new("Wobkey 协议", true, Driver_Wobkey.Poll));
        list.Add(new("NuPhy Halo96 协议", true, Driver_NuphyHalo96.Poll));
        list.Add(new("Lamzu 协议", true, Driver_Lamzu.Poll));
        list.Add(new("Endgame Gear 协议", true, Driver_Endgame.Poll));
        list.Add(new("VAXEE 协议", true, Driver_Vaxee.Poll));
        list.Add(new("WLmouse 协议", true, Driver_Wlmouse.Poll));
        list.Add(new("Finalmouse 协议", true, Driver_Finalmouse.Poll));
        list.Add(new("Scyrox 协议", true, Driver_Scyrox.Poll));
        list.Add(new("Ninjutso 协议", true, Driver_Ninjutso.Poll));
        list.Add(new("Akko 协议", true, Driver_Akko.Poll));
        list.Add(new("VGN 协议", true, Driver_Vgn.Poll));
        list.Add(new("VIA 接收器协议", true, Driver_ViaDongle.Poll));
        list.Add(new("索尼 INZONE 协议", true, Driver_SonyInzone.Poll));
        list.Add(new("PlayStation Link 耳机协议", true, Driver_PlayStationLink.Poll));
        list.Add(new("捷波朗协议", true, Driver_Jabra.Poll));
        list.Add(new("JBL 协议", true, Driver_Jbl.Poll));
        list.Add(new("华硕 ROG 协议", true, Driver_Rog.Poll));
        list.Add(new("卓威 ZOWIE 协议", true, Driver_Zowie.Poll));

        // —— 迈从 MCHOSE（与雷柏交错顺序）——
        list.Add(new("迈从鼠标协议", true, Driver_Mchose.Poll));
        list.Add(new("迈从 A5 协议", true, Driver_MchoseA5.Poll));
        list.Add(new("雷柏协议", true, Driver_Rapoo.Poll));
        list.Add(new("迈从 G3 协议", true, Driver_MchoseG3.Poll));
        list.Add(new("迈从新一代协议", true, Driver_MchoseModern.Poll));
        list.Add(new("迈从耳机协议（MC）", true, Driver_MchoseHeadset.Poll));
        list.Add(new("迈从 V9 Pro 一代协议", true, Driver_MchoseV9Pro.Poll));
        list.Add(new("迈从 V9 Turbo 协议", true, Driver_MchoseV9Turbo.Poll));
        list.Add(new("迈从键盘协议", true, Driver_MchoseKeyboard.Poll));

        list.Add(new("雷蛇协议", true, Driver_Razer.Poll));
        list.Add(new("极度未知 HyperX 协议", true, Driver_HyperX.Poll));
        list.Add(new("罗技协议", true, Driver_Logitech.Poll));
        list.Add(new("Astro 耳机协议", true, Driver_Astro.Poll));
        list.Add(new("赛睿 Elite 基站协议", true, Driver_SteelSeriesElite.Poll));
        list.Add(new("赛睿协议", true, Driver_SteelSeries.Poll));
        list.Add(new("冰豹 ROCCAT 协议", true, Driver_Roccat.Poll));
        list.Add(new("海盗船协议", true, Driver_Corsair.Poll));
        list.Add(new("酷冷至尊协议", true, Driver_CoolerMaster.Poll));
        list.Add(new("PlayStation 手柄协议", true, Driver_PlayStation.Poll));
        list.Add(new("Switch Pro 手柄协议", true, Driver_SwitchPro.Poll));
        list.Add(new("Steam 手柄协议", true, Driver_SteamController.Poll));
        list.Add(new("盖世小鸡协议", true, Driver_GameSir.Poll));
        list.Add(new("飞智协议", true, Driver_Flydigi.Poll));
        list.Add(new("盖世小鸡 SAPJoy 协议", true, Driver_GameSirSapJoy.Poll));
        list.Add(new("8BitDo 协议", true, Driver_EightBitDo.Poll));
        list.Add(new("北通协议", true, Driver_Beitong.Poll));
        list.Add(new("Nothing Ear 蓝牙协议", true, Driver_NothingEar.Poll));
        list.Add(new("索尼耳机蓝牙协议", true, Driver_SonyHeadphones.Poll));
        list.Add(new("Soundcore 蓝牙协议", true, Driver_Soundcore.Poll));
        list.Add(new("水月雨协议", true, Driver_Moondrop.Poll));
        list.Add(new("AULA / MCHOSE BY 无线键盘协议", true, Driver_AulaBy.Poll));
        list.Add(new("SONiX 无线键盘协议", true, Driver_Sonix.Poll));
        list.Add(new("ATK / VXE Bitmouse 协议", true, Driver_AtkBitmouse.Poll));
    }

    private static List<DriverEntry> BuildRegistry()
    {
        var list = new List<DriverEntry>();
        RegisterVendorDrivers(list);
        list.Add(new("XInput 手柄回退", false, Driver_Xinput.Poll));
// 通用回退放最后，顺序为：HidBatteryClass → Bluetooth → GenericHid → XInput
        list.Add(new("Windows 电池类驱动", false, Driver_HidBatteryClass.Poll));
        list.Add(new("蓝牙系统电量", false, Driver_Bluetooth.Poll));
        list.Add(new("标准 HID 电量页", false, Driver_GenericHid.Poll));
        list.Add(new("通用协议自动探测", false, Driver_AutoDetect.Poll));
        list.Add(new("通用外设识别", false, Driver_HidInventory.Poll));
        return list;
    }
    public static PollResult PollAll(HashSet<string> seenKeys)
    {
        var sw = Stopwatch.StartNew();
        var result = new PollResult();
        var ctx = new PollContext { SeenKeys = seenKeys ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase) };
        try { ctx.Colls = HidNative.Enumerate(); }
        catch (Exception ex) { result.Errors.Add("枚举 HID 失败：" + ex.Message); }
        result.CollectionCount = ctx.Colls.Count;
        foreach (var c in ctx.Colls)
            if (c.Vid != 0 && c.Pid != 0) result.PresentProducts.Add((c.Vid, c.Pid));

        foreach (var entry in Drivers)
        {
            result.TotalDrivers++;
            if (entry.Vendor) result.VendorDrivers++;
            ctx.CurrentDriver = entry.Name;
            try { entry.Poll(ctx); }
            catch (Exception ex) { result.Errors.Add(entry.Name + "：" + ex.Message); }
        }

        // 同 key 只保留一条（首个驱动优先），避免同一个设备被重复显示
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in ctx.Out)
        {
            if (string.IsNullOrEmpty(s.Key)) continue;
            if (seen.Add(s.Key)) result.Devices.Add(s);
        }
        sw.Stop();
        result.ElapsedMs = sw.ElapsedMilliseconds;
        return result;
    }
}