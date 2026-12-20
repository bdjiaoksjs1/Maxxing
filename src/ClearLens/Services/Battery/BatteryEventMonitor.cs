using System.Threading;

namespace ClearLens.Services.Battery;

/// <summary>
/// 常驻只读 HID 事件监听：对支持推送的设备集合保持打开（只读、不写任何报告），
/// 后台读输入报告并交给解码器；识别到“接收器槽位上的设备上线/离线”后请求一次刷新。
/// 适用于接收器常插、设备靠开关或休眠唤醒的无线外设，Windows 不会为无线链路变化发设备到达消息。
/// </summary>
public sealed class BatteryEventMonitor : IDisposable
{
    private sealed class Reader
    {
        public HidCollection Coll = null!;
        public HidDev Dev = null!;
    }

    private readonly object _sync = new();
    private Thread? _thread;
    private volatile bool _running;
    private AutoResetEvent? _wake;
    private Action<int>? _refresh;
    private List<Reader> _readers = new();
    private readonly Dictionary<string, (string Subject, bool Present)> _edges = new(StringComparer.OrdinalIgnoreCase);

    public bool IsRunning => _running;
    public long EventCount { get; private set; }
    public long RefreshRequestCount { get; private set; }

    public void Start(Action<int> onRefresh)
    {
        lock (_sync)
        {
            if (_running) return;
            _refresh = onRefresh;
            _running = true;
            _wake = new AutoResetEvent(false);
            _thread = new Thread(Loop) { IsBackground = true, Name = "BatteryEventMonitor" };
            _thread.Start();
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            if (!_running) return;
            _running = false;
            try { _wake?.Set(); } catch { }
        }
        try { _thread?.Join(1200); } catch { }
        CloseReaders();
        _thread = null;
        try { _wake?.Dispose(); } catch { }
        _wake = null;
    }

 /// <summary>设备集合发生变化（插拔/唤醒）后调用：重新枚举并打开新的只读监听句柄。</summary>
    public void DevicesChanged()
    {
        lock (_sync)
        {
            if (_running) { try { _wake?.Set(); } catch { } }
        }
    }

    private void Loop()
    {
        Reopen();
        while (_running)
        {
            bool reopen = false;
            try { reopen = _wake?.WaitOne(0) == true; } catch { }
            if (reopen)
            {
                Reopen();
                continue;
            }
            bool anyActivity = false;
            List<Reader> snapshot;
            lock (_sync) snapshot = _readers.ToList();
            foreach (var r in snapshot)
            {
                if (!_running) break;
                byte[]? frame = null;
                try { frame = r.Dev.Read(150); } catch { }
                if (frame == null || frame.Length == 0) continue;
                anyActivity = true;
                if (!Driver_LogitechEvents.Accepts(frame)) continue;
                var sig = Driver_LogitechEvents.Decode(frame);
                if (sig == null) continue;
                EventCount++;
                string key = r.Coll.Path + "|" + sig.Value.Subject;
                bool changed;
                lock (_sync)
                {
                    changed = !_edges.TryGetValue(key, out var old) || old.Present != sig.Value.Present;
                    if (changed) _edges[key] = (sig.Value.Subject, sig.Value.Present);
                }
                if (!changed) continue;
                RefreshRequestCount++;
                try { _refresh?.Invoke(1500); } catch { }
            }
            if (!anyActivity) Thread.Sleep(20);
        }
        CloseReaders();
    }

    private void Reopen()
    {
        CloseReaders();
        List<HidCollection> cols;
        try { cols = HidNative.Enumerate(); } catch { return; }
        var opened = new List<Reader>();
        foreach (var c in cols)
        {
            if (!Driver_LogitechEvents.Matches(c)) continue;
            var dev = HidDev.OpenReadOnly(c);
            if (dev == null) continue;
            opened.Add(new Reader { Coll = c, Dev = dev });
            if (opened.Count >= 30) break;
        }
        lock (_sync)
        {
            if (!_running)
            {
                foreach (var r in opened) { try { r.Dev.Dispose(); } catch { } }
                return;
            }
            _readers = opened;
        }
    }

    private void CloseReaders()
    {
        List<Reader> rs;
        lock (_sync)
        {
            rs = _readers;
            _readers = new List<Reader>();
        }
        foreach (var r in rs) { try { r.Dev.Dispose(); } catch { } }
    }

    public void Dispose() => Stop();
}
