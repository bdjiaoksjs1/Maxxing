namespace ClearLens.Services.Battery;

// NuPhy WH80（19F5:A011）USB 有线，硬件实测。协议出自 NuPhyIO SDK（drive.nuphy.io main.b3fb29e0.js）
// getBatteryState(0)：GetFunc 05、offset 0020、单字节；无编号 64 字节报告在 usage 0001:0000、interface 1。
// 请求 55 05 00 21 01 20 00 00，应答 AA 05 00 <校验和> 01 20 00 00 <电量>；
// 校验和为字节 4..63 之和的低 8 位；电量字节 bit7=充电，bit0..6=百分比（WH80 按 10% 步进上报）。

/// <summary>NuPhy WH80 有线键盘（19F5:A011）。</summary>
public static class Driver_Nuphy
{
    private const ushort kVid = 0x19F5, kPid = 0xA011;

    private static bool BatteryReply(byte[] r, ref int percent, ref bool charging)
    {
        if (r.Length != 64 || r[0] != 0xAA || r[1] != 0x05 || r[2] != 0 || r[4] != 1 ||
            r[5] != 0x20 || r[6] != 0 || r[7] != 0) return false;
        int sum = 0;
        for (int i = 4; i < r.Length; i++) sum += r[i];
        if ((sum & 0xFF) != r[3] || (r[8] & 0x7F) > 100) return false;
        percent = r[8] & 0x7F;
        charging = (r[8] & 0x80) != 0;
        return true;
    }

    // NuPhyIO getBatteryState 查询（自动探测与轮询共用同一逻辑）。
    private static bool TryQueryBattery(HidCollection collection, ref int percent, ref bool charging)
    {
        using var device = HidDev.Open(collection);
        if (device == null) return false;
        device.Flush();
        if (!device.Write(new byte[] { 0, 0x55, 0x05, 0, 0x21, 1, 0x20, 0, 0 }, 400)) return false;
        long deadline = Environment.TickCount64 + 400;
        for (;;)
        {
            int left = (int)(deadline - Environment.TickCount64);
            if (left <= 0) return false;
            var reply = device.Read(left);
            if (reply == null) return false;
            if (BatteryReply(reply, ref percent, ref charging)) return true;
        }
    }

    public static void Poll(PollContext ctx)
    {
        if (ctx.IsClaimed(kVid, kPid)) return;
        foreach (var c in ctx.Find(kVid, kPid, c => c.Iface == 1 && c.UsagePage == 1 && c.Usage == 0 &&
                     c.InLen == 65 && c.OutLen == 65))
        {
            using var d = HidDev.Open(c);
            if (d == null) continue;
            d.Flush();
            if (!d.Write(new byte[] { 0, 0x55, 0x05, 0, 0x21, 1, 0x20, 0, 0 }, 400)) continue;
            long end = Environment.TickCount64 + 400;
            for (;;)
            {
                int left = (int)(end - Environment.TickCount64);
                if (left <= 0) break;
                var r = d.Read(left);
                if (r == null) break;
                int percent = -1;
                bool charging = false;
                if (!BatteryReply(r, ref percent, ref charging)) continue;
                var s = new DeviceStatus
                {
                    Key = "nuphy:WH80",
                    Name = "NuPhy WH80",
                    Kind = DeviceKind.Keyboard,
                    Via = "USB cable",
                    Percent = percent,
                    Charging = charging,
                };
                ctx.Add(s, kVid, kPid);
                return;
            }
        }
    }
}

/// <summary>NuPhy Halo96 V2 定制电量固件（19F5:3247，2.4 GHz 接收器）。</summary>
public static class Driver_NuphyHalo96
{
    private const ushort kVendor = 0x19F5, kProduct = 0x3247;
    private const int kReadTimeoutMs = 250;
    private const long kSampleLifetimeMs = 35000; // 固件约每 15 秒发一帧。

    private enum Next { Start, ChargingStart, High, Low, Release }

    private struct BatterySample
    {
        public int Percent;
        public bool Charging;

        public BatterySample()
        {
            Percent = -1;
            Charging = false;
        }
    }

    // 定制 Halo96 V2 固件在连续的 Consumer Control 报告里依次发起始标记、两位数字与释放标记，
    // 可带充电前缀。协议与硬件证据见 docs/nuphy-halo96-v2.md。
    private sealed class BatteryFrame
    {
        private Next _next = Next.Start;
        private long _startedMs;
        private int _percent;
        private bool _charging;

        public BatterySample Consume(byte[] report, long nowMs)
        {
            if (report.Length < 3 || report[0] != 0x03) return new BatterySample();
            int usage = report[1] | (report[2] << 8);
            if (usage == 0x0F)
            {
                _next = Next.ChargingStart;
                _startedMs = nowMs;
            }
            else if (usage == 0x07)
            {
                _charging = _next == Next.ChargingStart && nowMs - _startedMs <= 500;
                _next = Next.High;
                _startedMs = nowMs;
            }
            else if (nowMs - _startedMs > 500)
            {
                _next = Next.Start;
            }
            else if (_next == Next.High && usage >= 0x08 && usage <= 0x0E)
            {
                _percent = (usage - 0x08) << 4;
                _next = Next.Low;
            }
            else if (_next == Next.Low && usage >= 0x10 && usage <= 0x1F)
            {
                _percent |= usage - 0x10;
                _next = Next.Release;
            }
            else
            {
                bool valid = _next == Next.Release && usage == 0 && _percent <= 100;
                _next = Next.Start;
                return valid ? new BatterySample { Percent = _percent, Charging = _charging } : new BatterySample();
            }
            return new BatterySample();
        }
    }

    // 后台线程按推送时序保留一帧电量，避免正常轮询等待下一次 15 秒广播（含原厂固件）。
    private sealed class Receiver
    {
        private readonly HidCollection _collection;
        private readonly ManualResetEvent _stop = new(false);
        private readonly object _lock = new();
        private Thread? _thread;
        private HidDev? _device;
        private BatteryFrame _frame = new();
        private BatterySample _sample;
        private long _receivedMs;

        public Receiver(HidCollection collection)
        {
            _collection = collection;
            _thread = new Thread(Listen) { IsBackground = true };
            _thread.Start();
        }

        public bool Running => _thread != null;

        public BatterySample Sample()
        {
            lock (_lock)
            {
                return Environment.TickCount64 - _receivedMs <= kSampleLifetimeMs ? _sample : new BatterySample();
            }
        }

        private void Listen() => ReadReports();

        private void UpdateSample(BatterySample sample, long now)
        {
            lock (_lock)
            {
                _sample = sample;
                _receivedMs = now;
            }
        }

        private void ReadReports()
        {
            while (!_stop.WaitOne(0))
            {
                if (_device == null || !_device.IsOpen)
                {
                    _device = HidDev.OpenReadOnly(_collection);
                    if (_device == null)
                    {
                        if (_stop.WaitOne(kReadTimeoutMs)) break;
                        continue;
                    }
                }

                long started = Environment.TickCount64;
                var report = _device.Read(kReadTimeoutMs);
                long now = Environment.TickCount64;
                if (report == null)
                {
                    // 快速失败意味着句柄可能被 USB 重连作废；普通读超时则保留流。
                    if (now - started < kReadTimeoutMs / 2)
                    {
                        _device.Close();
                        _frame = new BatteryFrame();
                        UpdateSample(new BatterySample(), now);
                        if (_stop.WaitOne(kReadTimeoutMs)) break;
                    }
                    continue;
                }
                var sample = _frame.Consume(report, now);
                if (sample.Percent >= 0) UpdateSample(sample, now);
            }
        }

        public void Dispose()
        {
            _stop.Set();
            if (_thread != null) { _thread.Join(); _thread = null; }
            _device?.Dispose();
            _stop.Dispose();
        }
    }

    private static readonly Dictionary<string, Receiver> gReceivers = new();

    public static void Poll(PollContext ctx)
    {
        var present = new HashSet<string>();
        foreach (var c in ctx.Find(kVendor, kProduct, c => c.Iface == 1 && c.UsagePage == 0x000C &&
                     c.Usage == 0x0001 && c.InLen == 3))
        {
            present.Add(c.Path);
            if (!gReceivers.TryGetValue(c.Path, out var receiver))
            {
                // 同接收器 VID/PID 下还有其它 NuPhy 型号。
                if (BatteryUtil.HidProduct(c) != "NuPhy Halo96 V2 Dongle") continue;
                receiver = new Receiver(c);
                if (!receiver.Running) continue;
                gReceivers[c.Path] = receiver;
            }

            var sample = receiver.Sample();
            if (sample.Percent < 0) continue;
            var status = new DeviceStatus
            {
                Key = "nuphy:" + c.Path,
                Name = "NuPhy Halo96 V2",
                Via = "2.4 GHz receiver",
                Kind = DeviceKind.Keyboard,
                Percent = sample.Percent,
                Charging = sample.Charging,
            };
            ctx.Add(status, kVendor, kProduct);
        }

        foreach (var key in gReceivers.Keys.Where(k => !present.Contains(k)).ToList())
        {
            gReceivers[key].Dispose();
            gReceivers.Remove(key);
        }
    }
}
