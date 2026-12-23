using System.Globalization;

namespace Maxxing.Services.Battery;

/// <summary>设备类型。</summary>
public enum DeviceKind { Other, Mouse, Headset, Keyboard, Gamepad, Phone, Microphone, Speaker }

/// <summary>一台设备里的独立电池（例如左耳、右耳、充电盒）。</summary>
public sealed class BatteryComponent
{
    public string Name = "";   // "Left" / "Right" / "Case" ...
    public int Percent = -1;
    public bool Charging;
    public bool Full;
}

/// <summary>一轮轮询里看到的一台电池设备。</summary>
public sealed class DeviceStatus
{
    public string Key = "";          // 跨轮询稳定的身份
    public string Name = "";         // 显示名
    public string Via = "";          // "2.4 GHz receiver" / "USB cable" / "Bluetooth" / "HID"
    public DeviceKind Kind = DeviceKind.Other;
    public int Percent = -1;         // 0..100，-1 表示当前没有读数
    public string Detail = "";       // 附加说明，如 "L 80%, R 75%, case 40%"
    public string LevelText = "";    // 只有粗略档位时使用（"Low" / "Full"）
    public string Note = "";
    public bool Charging;
    public bool Full;
    public bool Asleep;              // 接收器有应答但设备在休眠（保留上一次的读数）
    public bool Connected = true;
    public int Millivolts;
    public int GraceSec;
    public ushort Vid;
    public ushort Pid;               // 设备当前绑定的 HID 产品号；用于判断“设备已拔掉”还是“协议暂时没应答”
    public bool Unsupported;         // 看得到设备但读不到电量（只列入“不支持”）
    public List<BatteryComponent> Batteries = new();
    public bool HasCapacity;
    public uint DesignCapacityMwh;
    public uint FullChargeCapacityMwh;
    public string Driver = "";       // 由哪个驱动读出（Maxxing 自用，便于在界面上说明来源）
}

/// <summary>一轮轮询的上下文，驱动通过它找 HID 集合、读设备、登记结果。</summary>
public sealed class PollContext
{
    public List<HidCollection> Colls = new();
    public HashSet<(ushort Vid, ushort Pid)> Claimed = new();
    public HashSet<string> BtContainers = new(StringComparer.OrdinalIgnoreCase);
    public List<DeviceStatus> Out = new();
    /// <summary>历史里已有读数的设备 key（启动时的快照）。</summary>
    public HashSet<string> SeenKeys = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>本轮已经由某个驱动查看过的 (vid,pid)，自动探测阶段不再探测。</summary>
    public HashSet<(ushort Vid, ushort Pid)> LookedUp = new();
    /// <summary>当前正在执行的驱动名，Add 时写入 DeviceStatus.Driver。</summary>
    public string CurrentDriver = "";

    public bool SeenBefore(string key) => SeenKeys.Contains(key);
    public bool IsClaimed(ushort vid, ushort pid) => Claimed.Contains((vid, pid));
    public void Claim(ushort vid, ushort pid) => Claimed.Add((vid, pid));

    public void Add(DeviceStatus s, ushort vid, ushort pid)
    {
        if (s.Vid == 0) s.Vid = vid;
        if (s.Pid == 0) s.Pid = pid;
        if (string.IsNullOrEmpty(s.Driver)) s.Driver = CurrentDriver;
        Out.Add(s);
        Claim(vid, pid);
    }

    /// <summary>同型号多台设备时依次给出 base、base#2、base#3…，保证 key 稳定且不重复。</summary>
    public string StableKey(string baseKey)
    {
        bool Taken(string k) => Out.Any(s => s.Key == k && s.Connected);
        if (!Taken(baseKey)) return baseKey;
        for (int n = 2; ; n++)
        {
            string cand = baseKey + "#" + n;
            if (!Taken(cand)) return cand;
        }
    }

    public List<(ushort Vid, ushort Pid)> Products(ushort vid)
    {
        var set = new SortedSet<(ushort, ushort)>();
        foreach (var c in Colls)
            if (c.Vid == vid && !IsClaimed(c.Vid, c.Pid)) set.Add((c.Vid, c.Pid));
        return set.ToList();
    }

    public List<HidCollection> Find(ushort vid, ushort pid, Func<HidCollection, bool>? pred = null)
    {
        var r = new List<HidCollection>();
        foreach (var c in Colls)
            if (c.Vid == vid && c.Pid == pid && (pred == null || pred(c))) r.Add(c);
        if (r.Count > 0) LookedUp.Add((vid, pid));
        return r;
    }
}

/// <summary>HID 通用小工具。</summary>
public static class BatteryUtil
{
    public static string Hex4(ushort v) => v.ToString("X4", CultureInfo.InvariantCulture);
    public static string Hex4(int v) => ((ushort)v).ToString("X4", CultureInfo.InvariantCulture);

    public static int Clamp100(int v) => v < 0 ? 0 : (v > 100 ? 100 : v);

    public static int MapTo100(int v, int lo, int hi)
    {
        if (hi <= lo) return Clamp100(v);
        return Clamp100((int)((long)(v - lo) * 100 / (hi - lo)));
    }

    /// <summary>按电压表（从高到低）做分段线性插值，返回 0..100。</summary>
    public static int Interpolate(int mv, int[] mvTable, int[] pctTable)
    {
        int n = Math.Min(mvTable.Length, pctTable.Length);
        if (n == 0) return 0;
        if (mv >= mvTable[0]) return pctTable[0];
        for (int i = 1; i < n; i++)
        {
            if (mv >= mvTable[i])
            {
                int span = mvTable[i - 1] - mvTable[i];
                return pctTable[i] + (pctTable[i - 1] - pctTable[i]) * (mv - mvTable[i]) / (span != 0 ? span : 1);
            }
        }
        return pctTable[n - 1];
    }

    public static string HidProduct(HidCollection c) => (c.Product ?? "").Trim();

    public static bool HasWord(string lowerName, string word)
    {
        for (int at = lowerName.IndexOf(word, StringComparison.Ordinal); at >= 0; at = lowerName.IndexOf(word, at + 1, StringComparison.Ordinal))
        {
            bool startOk = at == 0 || !char.IsLetterOrDigit(lowerName[at - 1]);
            int end = at + word.Length;
            bool endOk = end == lowerName.Length || !char.IsLetterOrDigit(lowerName[end]);
            if (startOk && endOk) return true;
        }
        return false;
    }

    public static DeviceKind GuessKind(string name)
    {
        string n = (name ?? "").ToLowerInvariant();
        bool has(string s) => n.Contains(s, StringComparison.Ordinal);
        if (has("mouse") || has("mice") || has("trackball")) return DeviceKind.Mouse;
        if (has("keyboard") || has("keys")) return DeviceKind.Keyboard;
        if (has("controller") || has("gamepad") || has("xbox") || has("dualsense") || has("dualshock") || has("joy-con")) return DeviceKind.Gamepad;
        if (has("head") || has("buds") || has("pods") || has("ear") || has("wh-") || has("wf-") || has("audio") || has("speaker") || has("arctis") || has("cloud") || has("void") || has("virtuoso")) return DeviceKind.Headset;
        return DeviceKind.Other;
    }

    /// <summary>
    /// 按设备暴露的顶层集合推断类型。先看编号最小的接口（通常是主功能接口）：
    /// 带多媒体/鼠标副集合的复合键盘 MI_00 仍是键盘，不能因为后面还挂了个 01:0002 就被判成鼠标。
    /// 主接口不可用时再按 鼠标 &gt; 手柄 &gt; 键盘 兜底。
    /// </summary>
    public static DeviceKind KindFromCollections(List<HidCollection> all, ushort vid, ushort pid)
    {
        bool mouse = false, pad = false, kbd = false;
        int bestIface = int.MaxValue;
        var primary = DeviceKind.Other;
        foreach (var c in all)
        {
            if (c.Vid != vid || c.Pid != pid || c.UsagePage != 0x01) continue;
            mouse |= c.Usage == 0x02;
            pad |= c.Usage == 0x04 || c.Usage == 0x05;
            kbd |= c.Usage == 0x06;
            if (c.Iface >= 0 && c.Iface < bestIface && c.Usage is 0x02 or 0x04 or 0x05 or 0x06)
            {
                bestIface = c.Iface;
                primary = c.Usage == 0x02 ? DeviceKind.Mouse : c.Usage == 0x06 ? DeviceKind.Keyboard : DeviceKind.Gamepad;
            }
        }
        if (primary != DeviceKind.Other) return primary;
        if (mouse) return DeviceKind.Mouse;
        if (pad) return DeviceKind.Gamepad;
        if (kbd) return DeviceKind.Keyboard;
        return DeviceKind.Other;
    }
}
