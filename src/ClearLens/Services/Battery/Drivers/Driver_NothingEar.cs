using System.Text;

namespace ClearLens.Services.Battery;

// Nothing / CMF 无线耳塞（Nothing Ear (3a)、Ear (a)、Ear (2)、Ear、CMF Buds 等）。
//
// 移植说明：Windows 经典蓝牙不暴露电量，C++ 中走 NT Link RFCOMM 服务（{aeac4a03-dff5-498f-843a-34487cf133eb}），
// 用只读 0xC007 电量命令查询；设备枚举走 SetupDi 的 BTHENUM 节点（PkIsConnected 连接属性 +
// DEVPKEY_Device_FriendlyName 友好名）。当前 HidCore/BatteryModels 只提供 HID 集合枚举与 HID 读写，
// 未暴露 RFCOMM socket / BTHENUM 设备实例枚举 API，故本轮传输层与枚举未接入；协议编解码
// （nothing_ear_protocol.h）、会话门控（bt_session_gate.h）与名称识别逻辑已逐条内联于本类私有成员，
// 待中心补传输层后即可在查询路径上调用。
//
// 协议来源：社区逆向的 Nothing/CMF 协议（radiance-project/ear-web、Vadim-Karpenko/ear-tray、pedrordgs/nothing-ear）。

/// <summary>Nothing / CMF Ear 耳塞（Bluetooth RFCOMM NT Link，传输层待中心补 API）。来源：BatteryHub nothing_ear.cpp / nothing_ear_protocol.h。</summary>
public static class Driver_NothingEar
{
    // ---- 协议常量（内联 nothing_ear_protocol.h）----

    private const ushort KCmdBattery = 0xC007;
    private const ushort KCmdBatteryPush = 0xE001;

    private sealed class Status
    {
        public int Left = -1;       // -1 = 未上报 / 未连接
        public int Right = -1;
        public int CaseLevel = -1;
        public bool LeftCharging;
        public bool RightCharging;
        public bool CaseCharging;
    }

    // CRC-16/MODBUS（init 0xFFFF，反射多项式 0xA001）。
    private static ushort Crc16Modbus(byte[] data, int start, int size)
    {
        ushort crc = 0xFFFF;
        for (int i = 0; i < size; i++)
        {
            crc ^= data[start + i];
            for (int b = 0; b < 8; b++)
                crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
        }
        return crc;
    }

    // 查询帧：55 60 01 [cmdLo][cmdHi] [payloadLen] 00 [seq] [payload...] [crcLo][crcHi]
    private static byte[] BuildBatteryQuery(byte seq = 1)
    {
        byte[] f = { 0x55, 0x60, 0x01, 0x07, 0xC0, 0x00, 0x00, seq, 0x00, 0x00 };
        ushort crc = Crc16Modbus(f, 0, 8);
        f[8] = (byte)(crc & 0xFF);
        f[9] = (byte)(crc >> 8);
        return f;
    }

    // 在 data[0..size) 里找状态帧。cmd 0xC007（或 0xE001 推送）：payload[0]=设备数 N，后跟 N 对 (id, status)。
    // id：0x02 左、0x03 右、0x04 盒；status：bit7 充电，bits0..6 档位（0..100）。
    private static bool FindStatus(byte[] data, int size, Status output)
    {
        bool found = false;
        int i = 0;
        while (data != null && i + 10 <= size)
        {
            if (data[i] != 0x55 || data[i + 1] != 0x60 || data[i + 2] != 0x01) { i++; continue; }
            int plen = data[i + 5];
            int total = 8 + plen + 2;
            if (i + total > size) { i++; continue; }
            ushort crc = (ushort)(data[i + 8 + plen] | (data[i + 9 + plen] << 8));
            if (Crc16Modbus(data, i, 8 + plen) != crc) { i += total - 1; continue; }
            ushort cmd = (ushort)(data[i + 3] | (data[i + 4] << 8));
            if (cmd != KCmdBattery && cmd != KCmdBatteryPush) { i += total - 1; continue; }

            int p = i + 8;
            if (plen < 1) { i += total - 1; continue; }
            int count = data[p];
            if (1 + count * 2 > plen) { i += total - 1; continue; }

            var s = new Status();
            bool any = false;
            for (int k = 0; k < count; k++)
            {
                byte id = data[p + 1 + k * 2];
                byte st = data[p + 2 + k * 2];
                int pct = st & 0x7F;
                bool chg = (st & 0x80) != 0;
                if (pct > 100) continue;
                if (id == 0x02) { s.Left = pct; s.LeftCharging = chg; any = true; }
                else if (id == 0x03) { s.Right = pct; s.RightCharging = chg; any = true; }
                else if (id == 0x04) { s.CaseLevel = pct; s.CaseCharging = chg; any = true; }
            }
            if (any) { output = s; found = true; }
            i += total - 1;
        }
        return found;
    }

    // ---- 蓝牙会话门控（内联 bt_session_gate.h）----
    private const long KMinGapMs = 5 * 60 * 1000;
    private const long KBackoffBaseMs = 5 * 60 * 1000;
    private const long KBackoffMaxMs = 30 * 60 * 1000;

    private sealed class Gate
    {
        private sealed class Entry
        {
            public long Next;
            public int Failures;
            public bool Have;
            public object? Last;
        }

        private readonly Dictionary<ulong, Entry> _devices = new();

        public bool MayOpen(ulong addr, long now) =>
            !_devices.TryGetValue(addr, out var e) || now >= e.Next;

        public void Succeeded(ulong addr, long now, object status)
        {
            var e = Ensure(addr);
            e.Failures = 0;
            e.Next = now + KMinGapMs;
            e.Have = true;
            e.Last = status;
        }

        public void Failed(ulong addr, long now)
        {
            var e = Ensure(addr);
            int shift = Math.Min(e.Failures, 3);
            e.Failures++;
            e.Next = now + Math.Min(KBackoffBaseMs << shift, KBackoffMaxMs);
            e.Have = false;
        }

        public object? Last(ulong addr) =>
            _devices.TryGetValue(addr, out var e) && e.Have ? e.Last : null;

        public void Keep(List<ulong> connected)
        {
            foreach (var k in _devices.Keys.ToList())
                if (!connected.Contains(k)) _devices.Remove(k);
        }

        private Entry Ensure(ulong addr)
        {
            if (!_devices.TryGetValue(addr, out var e)) { e = new Entry(); _devices[addr] = e; }
            return e;
        }
    }

    // {aeac4a03-dff5-498f-843a-34487cf133eb}
    private static readonly Guid KNtLink = new("aeac4a03-dff5-498f-843a-34487cf133eb");

    // ---- 设备识别纯逻辑（待传输层接入后使用）----

    private static bool LooksLikeNothingEar(string name)
    {
        string n = name.ToLowerInvariant();
        if (n.Contains("nothing", StringComparison.Ordinal) &&
            (n.Contains("ear", StringComparison.Ordinal) || n.Contains("buds", StringComparison.Ordinal)))
            return true;
        return n.Contains("ear (", StringComparison.Ordinal) || n.Contains("ear 3a", StringComparison.Ordinal) ||
               n.Contains("cmf buds", StringComparison.Ordinal);
    }

    private static string Pct(int v) => v >= 0 ? v + "%" : "-";

    // RFCOMM 传输层（socket / connect / select / recv / send）与 BTHENUM 已连接设备枚举
    // 待中心 HidCore 补 API；见类上方移植说明。
    public static void Poll(PollContext ctx)
    {
        // 传输层与枚举接入前保持安静失败。
    }
}
