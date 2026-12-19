using System.Linq;
using ClearLens.Services.Battery;

namespace ClearLens.Models;

public enum PeripheralKind { Headset, Mouse, Keyboard, Controller, Speaker, Microphone, Phone, Other }

public sealed class BatterySample
{
    public DateTime Time { get; set; }
    public int Percent { get; set; }
    public bool Charging { get; set; }
}

/// <summary>左右耳、充电盒这类同设备下的分部件电量（驱动支持时才有）。</summary>
public sealed class BatteryComponentInfo
{
    public string Label { get; set; } = "";
    public int Percent { get; set; } = -1;
    public bool Charging { get; set; }
}

public sealed class PeripheralDevice
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>同品牌下重名设备自动加序号后的显示名。</summary>
    public string DisplayName { get; set; } = "";
    public PeripheralKind Kind { get; set; } = PeripheralKind.Other;
    public string Via { get; set; } = "";
    public int? Percent { get; set; }
    public bool Live { get; set; }
    public bool Charging { get; set; }
    public bool Full { get; set; }
    public bool Asleep { get; set; }
    public bool Connected { get; set; } = true;
    public bool Low { get; set; }
    public string Detail { get; set; } = "";
    public string Driver { get; set; } = "";
    public ushort Vid { get; set; }
    public string LastChargeText { get; set; } = "";
    public DateTime? UpdatedAt { get; set; }
    public DateTime? LastKnownAt { get; set; }
    public List<BatterySample> History { get; set; } = new();
    public List<BatteryComponentInfo> Components { get; set; } = new();

    // 分析结果（由 PeripheralBatteryService 填写，算不出来就留空，不编数字）
    public string EstimateText { get; set; } = "";
    public string DrainText { get; set; } = "";
    public string ChargeText { get; set; } = "";
    public string HealthText { get; set; } = "";
    public string HistoryNote { get; set; } = "";
    public double RuntimeHours { get; set; }
    public List<ChargingSession> ChargeSessions { get; set; } = new();

    public string KindLabel => Kind switch
    {
        PeripheralKind.Headset => "耳机",
        PeripheralKind.Mouse => "鼠标",
        PeripheralKind.Keyboard => "键盘",
        PeripheralKind.Controller => "手柄",
        PeripheralKind.Speaker => "音箱",
        PeripheralKind.Microphone => "麦克风",
        PeripheralKind.Phone => "手机",
        _ => "外设"
    };

    public string Title => string.IsNullOrEmpty(DisplayName) ? Name : DisplayName;

    public string PercentText => Percent.HasValue ? $"{Percent.Value}%" : "—";

    public int SafePercent => Math.Clamp(Percent ?? 0, 0, 100);

    public string StatusLabel => !Connected ? "未连接" : Asleep ? "休眠中" : Charging ? "充电中" : Percent.HasValue ? "实时" : "暂无读数";

    /// <summary>百分比旁边的说明，例如“休眠 · 最后读数”“充电中”。</summary>
    public string PercentCaption => !Connected ? "上次读到" : Asleep ? (LastKnownAt.HasValue ? "休眠 · 最后读数" : "休眠中，无读数")
        : Full ? "已充满" : Charging ? "充电中" : "当前电量";

    public string LastKnownText => LastKnownAt.HasValue ? $"最后已知 {PercentText} · {LastKnownAt.Value:MM-dd HH:mm}（休眠中）" : "";

    public string StatusLine
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Via)) parts.Add(Via);
            parts.Add(StatusLabel);
            if (!string.IsNullOrWhiteSpace(Detail)) parts.Add(Detail);
            return string.Join(" · ", parts);
        }
    }

    public string SourceLine
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Driver)) parts.Add(Driver);
            if (!string.IsNullOrWhiteSpace(Via)) parts.Add(Via);
            return string.Join(" · ", parts);
        }
    }

    public bool HasComponents => Components.Count > 0;
    public bool HasChargeSessions => ChargeSessions.Count > 0;

    public List<BatterySample> Last24h => History.Where(s => s.Time >= DateTime.Now.AddHours(-24)).OrderBy(s => s.Time).ToList();
    public List<BatterySample> Last7d => History.Where(s => s.Time >= DateTime.Now.AddDays(-7)).OrderBy(s => s.Time).ToList();
    public bool Has24hChart => Last24h.Count >= 2;
    public bool Has7dChart => Last7d.Count >= 2;

    public string HistorySummary24h => Summarize(Last24h, "24 小时");
    public string HistorySummary7d => Summarize(Last7d, "7 天");

    private static string Summarize(List<BatterySample> list, string label)
    {
        if (list.Count == 0) return $"暂无 {label}历史记录";
        if (list.Count == 1) return $"{label}内仅 1 条记录：{list[0].Percent}%";
        int min = list.Min(s => s.Percent);
        int max = list.Max(s => s.Percent);
        double avg = list.Average(s => s.Percent);
        return $"{label}：最高 {max}% · 最低 {min}% · 平均 {avg:0.#}% · {list.Count} 个采样点";
    }
}

public sealed class PeripheralSnapshot
{
    public DateTime ScanTime { get; set; } = DateTime.Now;
    public DateTime? DataUpdated { get; set; }
    public string SourceName { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public string SourceNote { get; set; } = "";
    public string ErrorNote { get; set; } = "";
    public int LowThreshold { get; set; } = 20;
    public List<PeripheralDevice> Devices { get; set; } = new();

    // 原生引擎本轮统计
    public long PollMs { get; set; }
    public int VendorDrivers { get; set; }
    public int TotalDrivers { get; set; }
    public int HidCollections { get; set; }
    public int HistoryPoints { get; set; }
    public bool ImportedLegacy { get; set; }

    public bool Available => Devices.Count > 0;
    public bool UsingBatteryHub => false;
    public bool ReadOnlySnapshot { get; set; }

    public List<PeripheralDevice> LowDevices => Devices
        .Where(d => d.Connected && !d.Charging && d.Percent is int p && p <= LowThreshold)
        .OrderBy(d => d.Percent)
        .ToList();
    public int LowCount => LowDevices.Count;
    public int OnlineCount => Devices.Count(d => d.Connected || d.Percent.HasValue);
    public int ChargingCount => Devices.Count(d => d.Connected && d.Charging);

    public string Summary
    {
        get
        {
            if (!Available) return "尚未发现外设电量数据";
            string head = $"{OnlineCount} 个设备 · 电量已同步";
            if (LowCount > 0) head += $" · {LowCount} 个电量偏低";
            else if (ChargingCount > 0) head += " · 正在充电";
            return head;
        }
    }
}