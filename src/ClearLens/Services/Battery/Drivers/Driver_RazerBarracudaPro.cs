namespace ClearLens.Services.Battery;

// Razer Barracuda Pro（1532:053A）2.4 GHz 接收器，Razer "PA" 协议族，帧布局取自
// Razer Synapse 刷新电量页的 USB 抓取记录。参考 公开资料
// (公开资料 providers/barracuda.py, MIT；真机验证过 Barracuda Pro)。
//   查询: [01][80][08]['P']['A'][08][08][03][cmd]            64 字节，报告号 01
//   远程: [01][80][07]['P']['A'][0E][08][02][E1][1 开 / 0 关] - 像 Synapse 一样只在一次查询时开启再关闭，
//         不写入耳机
//   应答: [01][80][len]['P']['I'][08][..][13] = 命令回显，[14] = 01/02，[15] = 长度，[16..] = 数据
//   cmd 21 = 电量百分比，cmd 2A = 充电。
public static partial class Driver_Razer
{
    private sealed class Driver_RazerBarracudaPro
    {
        private const ushort kVid = 0x1532, kPid = 0x053A;

        private static byte[] Query(byte cmd)
        {
            byte[] b = new byte[64];
            byte[] head = { 0x01, 0x80, 0x08, 0x50, 0x41, 0x08, 0x08, 0x03, cmd };
            Array.Copy(head, 0, b, 0, head.Length);
            return b;
        }

        private static byte[] Remote(bool on)
        {
            byte[] b = new byte[64];
            byte[] head = { 0x01, 0x80, 0x07, 0x50, 0x41, 0x0E, 0x08, 0x02, 0xE1, (byte)(on ? 1 : 0) };
            Array.Copy(head, 0, b, 0, head.Length);
            return b;
        }

        private static void Drain(HidDev d)
        {
            for (int i = 0; i < 8 && d.Read(20) != null; i++) { }
        }

        // 应答数据首字节；无应答返回 -1。
        private static int Ask(HidDev d, byte cmd)
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                Drain(d);
                if (!d.Write(Query(cmd))) return -1;
                for (int i = 0; i < 6; i++)
                {
                    var r = d.Read(150);
                    if (r == null || r.Length < 17) continue;
                    if (r[13] == cmd && (r[14] == 0x01 || r[14] == 0x02) && r[15] > 0 && r[15] <= 32) return r[16];
                }
            }
            return -1;
        }

        public static void Poll(PollContext ctx)
        {
            if (ctx.IsClaimed(kVid, kPid)) return;
            var colls = ctx.Find(kVid, kPid, c => c.UsagePage == 0xFF00 && c.OutLen >= 64);
            if (colls.Count == 0) return;
            using var d = HidDev.Open(colls[0]);
            if (d == null) return;

            var s = new DeviceStatus
            {
                Key = "barracuda:053A",
                Name = "Razer Barracuda Pro",
                Kind = DeviceKind.Headset,
                Via = "2.4 GHz receiver",
            };

            bool remote = false;
            for (int attempt = 0; attempt < 3 && !remote; attempt++)
            {
                Drain(d);
                remote = d.Write(Remote(true));
                if (!remote) Thread.Sleep(150 * (attempt + 1));
            }

            int level = -1, charging = -1;
            if (remote)
            {
                Thread.Sleep(50);
                level = Ask(d, 0x21);
                if (level >= 0) charging = Ask(d, 0x2A);
                Drain(d);
                d.Write(Remote(false));
            }

            if (level < 0 || level > 100)
            {
                s.Connected = false;  // 接收器在，耳机关机或超出范围
            }
            else
            {
                s.Percent = level;
                s.Charging = charging > 0;
            }
            ctx.Add(s, kVid, kPid);
        }
    }
}
