using ClearLens.Models;

namespace ClearLens.Services.Battery;

// 解决三个老问题：
//   1. 刚开机时接收器先枚举出来、无线链路还没建立，固定 30 秒一轮会让设备空窗半分钟；
//   2. 电脑睡眠唤醒后设备要重新握手，第一轮常常读不到电量；
//   3. 用户插上新接收器/开机键鼠后，要等下一个 30 秒整点。
// 策略：启动后固定 3s / 7s / 15s 加密追查；唤醒或设备到达后按 3s / 5s / 10s / 15s 追查，
// 直到之前醒着/未读到电量的设备拿到结果；期间真实设备事件可提前唤醒本轮等待，但每步最多 4 次，
// 防止总线抖动导致死循环。
// 条目（Unsupported）排除在追查目标之外，否则一个永久无电量的 HID 设备会让每次热插拔都白追满 15 秒。
public enum BatteryRefreshMode { Idle, Startup, Resume, Arrival }

public sealed class BatteryRefreshMonitor
{
    private static readonly long[] StartupDelaysMs = { 3000, 7000, 15000 };
    private static readonly long[] FollowUpDelaysMs = { 3000, 5000, 10000, 15000 };
    private const int MaxEventWakesPerStep = 4;

    private BatteryRefreshMode _mode = BatteryRefreshMode.Idle;
    private int _step;
    private int _eventWakes;
    private HashSet<string> _keys = new(StringComparer.OrdinalIgnoreCase);

    public BatteryRefreshMode Mode => _mode;
    public int Step => _step;

    public static bool Pending(PeripheralDevice d) =>
        d.Connected && !d.Asleep && !d.Unsupported && !d.Percent.HasValue;

    public static bool ResumeDone(IReadOnlyList<PeripheralDevice> results, ISet<string> awakeBefore)
    {
        var back = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in results)
        {
            if (Pending(s)) return false;
            if (s.Connected) back.Add(s.Key);
        }
        foreach (string key in awakeBefore)
            if (!back.Contains(key)) return false;
        return true;
    }

    public static bool ArrivalDone(IReadOnlyList<PeripheralDevice> results, ISet<string> readyBefore)
    {
        bool fresh = false;
        foreach (var s in results)
        {
            if (Pending(s)) return false;
            if (s.Connected && s.Percent.HasValue && !readyBefore.Contains(s.Key)) fresh = true;
        }
        return fresh;
    }

    public void BeginStartup() => Begin(BatteryRefreshMode.Startup, Array.Empty<string>());

    public void BeginResume(IEnumerable<string> awakeBefore) => Begin(BatteryRefreshMode.Resume, awakeBefore);

    // 启动或唤醒的追查正在进行时，不被普通到达事件打断（那套节奏已经足够密）。
    public void BeginArrival(IEnumerable<string> readyBefore)
    {
        if (_mode == BatteryRefreshMode.Startup || _mode == BatteryRefreshMode.Resume) return;
        Begin(BatteryRefreshMode.Arrival, readyBefore);
    }

    public void Reset() => Begin(BatteryRefreshMode.Idle, Array.Empty<string>());

    private void Begin(BatteryRefreshMode mode, IEnumerable<string> keys)
    {
        _mode = mode;
        _step = 0;
        _eventWakes = 0;
        _keys = new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase);
    }

    public long DelayAfterPoll(IReadOnlyList<PeripheralDevice> results, long pollIntervalMs)
    {
        if (_mode == BatteryRefreshMode.Idle) return pollIntervalMs;
        bool done = (_mode == BatteryRefreshMode.Resume && ResumeDone(results, _keys)) ||
                    (_mode == BatteryRefreshMode.Arrival && ArrivalDone(results, _keys));
        bool startup = _mode == BatteryRefreshMode.Startup;
        int steps = startup ? StartupDelaysMs.Length : FollowUpDelaysMs.Length;
        if (done || _step >= steps)
        {
            Begin(BatteryRefreshMode.Idle, Array.Empty<string>());
            return pollIntervalMs;
        }
        long want = startup ? StartupDelaysMs[_step] : FollowUpDelaysMs[_step];
        return Math.Min(want, pollIntervalMs);
    }

    // 本轮等待结束：正常到点（timedOut=true）或在同一步里被 4 次设备事件提前唤醒，都进入下一步。
    public void OnWaitFinished(bool timedOut)
    {
        if (_mode == BatteryRefreshMode.Idle) return;
        if (timedOut || ++_eventWakes >= MaxEventWakesPerStep)
        {
            _step++;
            _eventWakes = 0;
        }
    }
}