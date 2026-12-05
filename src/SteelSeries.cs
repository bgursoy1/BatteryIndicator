// SteelSeries wireless headsets and mice (VID 1038).
// Headset protocols follow github.com/Sapd/HeadsetControl, mouse protocols github.com/flozz/rivalcfg.
// Ported from krisgfx9/Wireless-Device-Battery-Monitor (GPL-3.0).
using System;
using System.Collections.Generic;
using System.Linq;

namespace WirelessBattery
{
    public static class SteelSeries
    {
        const ushort Vid = 0x1038;

        // Result of one model reader: null = no answer; Off = receiver says the device is off.
        class Reading { public DeviceStatus Status; public bool Off; }

        static DeviceStatus Headset(ushort pid, string name)
        {
            return new DeviceStatus { Key = "steelseries:" + Util.Hex4(pid), Name = name, Kind = DeviceKind.Headset };
        }

        static Reading On(DeviceStatus s) { return new Reading { Status = s }; }
        static Reading OffR(DeviceStatus s) { return new Reading { Status = s, Off = true }; }

        // ---- headsets ----

        static Reading Arctis1(HidDevice d, ushort pid)   // 06 12 -> [2]==01 offline, [3] %
        {
            byte[] r = Util.WriteRead(d, new byte[] { 0x06, 0x12 }, 1000, 4);
            if (r == null) return null;
            var s = Headset(pid, "SteelSeries Arctis 1 Wireless");
            if (r[2] == 0x01) return OffR(s);
            s.Percent = Util.Clamp100(r[3]);
            return On(s);
        }

        static Reading Arctis7(HidDevice d, ushort pid)   // 06 18 -> [2] %
        {
            byte[] r = Util.WriteRead(d, new byte[] { 0x06, 0x18 }, 1000, 3);
            if (r == null) return null;
            var s = Headset(pid, pid == 0x1252 ? "SteelSeries Arctis Pro" : "SteelSeries Arctis 7");
            if (r[2] == 0) return OffR(s);
            s.Percent = Util.Clamp100(r[2]);
            return On(s);
        }

        static Reading Arctis9(HidDevice d, ushort pid)   // 00 20 -> [3] raw 0x64..0x9A, [4]==01 charging
        {
            byte[] r = Util.WriteRead(d, new byte[] { 0x00, 0x20 }, 1000, 5);
            if (r == null) return null;
            var s = Headset(pid, "SteelSeries Arctis 9");
            s.Percent = Util.MapTo100(r[3], 0x64, 0x9A);
            s.Charging = r[4] == 0x01;
            return On(s);
        }

        // Arctis Pro Wireless: 41 AA -> [0]==02 offline; 40 AA -> [0] level 0..4. Interface 0 does not
        // number its reports, so the command goes behind a 0 report id on Windows.
        static byte[] ProCmd(HidDevice d, byte cmd)
        {
            return Util.WriteRead(d, new byte[] { 0x00, cmd, 0xAA }, 1000, 1) ?? Util.WriteRead(d, new byte[] { cmd, 0xAA }, 1000, 1);
        }

        static Reading ArctisProWireless(HidDevice d, ushort pid)
        {
            byte[] r = ProCmd(d, 0x41);
            if (r == null) return null;
            var s = Headset(pid, "SteelSeries Arctis Pro Wireless");
            if (r[0] == 0x02) return OffR(s);
            r = ProCmd(d, 0x40);
            if (r != null && r[0] <= 4) s.Percent = Util.MapTo100(r[0], 0, 4);
            return On(s);
        }

        static Reading NovaProWireless(HidDevice d, ushort pid)   // 06 B0 -> [15] 01 offline / 02 charging, [6] level 0..8
        {
            byte[] r = Util.WriteRead(d, new byte[] { 0x06, 0xB0 }, 1000, 16);
            if (r == null) return null;
            var s = Headset(pid, "SteelSeries Arctis Nova Pro Wireless");
            if (r[15] == 0x01) return OffR(s);
            s.Charging = r[15] == 0x02;
            s.Percent = Util.MapTo100(r[6], 0, 8);
            return On(s);
        }

        static Reading NovaFamily(HidDevice d, ushort pid)   // 00 B0 -> status block, layout per model
        {
            byte[] r = Util.WriteRead(d, new byte[] { 0x00, 0xB0 }, 1000, 7);
            if (r == null) return null;
            DeviceStatus s;
            bool connected;
            if (new ushort[] { 0x220E, 0x2212, 0x2216, 0x2236 }.Contains(pid))
            {
                s = Headset(pid, "SteelSeries Arctis 7+");
                connected = r[1] != 0x01;
                s.Percent = Util.MapTo100(r[2], 0, 4);
                s.Charging = r[3] == 0x01;
            }
            else if (new ushort[] { 0x2269, 0x226D, 0x2232, 0x2253 }.Contains(pid))
            {
                s = Headset(pid, pid == 0x2232 || pid == 0x2253 ? "SteelSeries Arctis Nova 5" : "SteelSeries Arctis Nova 3P Wireless");
                connected = r[1] != 0x02;
                s.Percent = Util.Clamp100(r[3]);
                s.Charging = r[4] == 0x01;
            }
            else if (pid == 0x230A)   // GameBuds: the lower bud of those out of the case
            {
                s = Headset(pid, "SteelSeries Arctis GameBuds");
                int lvl = -1;
                if (r[3] == 0x03) lvl = r[5];
                if (r[4] == 0x03) lvl = lvl < 0 ? r[6] : Math.Min(lvl, (int)r[6]);
                connected = lvl >= 0;
                s.Percent = lvl >= 0 ? Util.Clamp100(lvl) : -1;
            }
            else   // Arctis Nova 7 / 7X / 7P and variants
            {
                bool discrete = new ushort[] { 0x2202, 0x2206, 0x220A, 0x223A, 0x227A, 0x22A4 }.Contains(pid);
                s = Headset(pid, "SteelSeries Arctis Nova 7");
                connected = r[3] != 0x00;
                s.Charging = r[3] == 0x01 || r[3] == 0x02;
                s.Percent = discrete ? Util.MapTo100(r[2], 0, 4) : Util.Clamp100(r[2]);
            }
            if (!connected) { s.Percent = -1; return OffR(s); }
            return On(s);
        }

        // ---- mice ----

        class Aerox { public ushort Pid, ReceiverPid; public string Name; public bool Wired, Percent; }
        static Aerox A(ushort pid, ushort rx, string name, bool wired, bool pct)
        {
            return new Aerox { Pid = pid, ReceiverPid = rx, Name = name, Wired = wired, Percent = pct };
        }
        static readonly Aerox[] AeroxModels = {
            A(0x1838, 0x1838, "SteelSeries Aerox 3 Wireless", false, false), A(0x183A, 0x1838, "SteelSeries Aerox 3 Wireless", true, false),
            A(0x1878, 0x1878, "SteelSeries Aerox 3 Wireless CS2", false, false), A(0x187A, 0x1878, "SteelSeries Aerox 3 Wireless CS2", true, false),
            A(0x1890, 0x1890, "SteelSeries Aerox 3 Wireless Gen 2", false, true), A(0x1892, 0x1890, "SteelSeries Aerox 3 Wireless Gen 2", true, true),
            A(0x1852, 0x1852, "SteelSeries Aerox 5 Wireless", false, false), A(0x1854, 0x1852, "SteelSeries Aerox 5 Wireless", true, false),
            A(0x185C, 0x185C, "SteelSeries Aerox 5 Wireless", false, false), A(0x185E, 0x185C, "SteelSeries Aerox 5 Wireless", true, false),
            A(0x1858, 0x1858, "SteelSeries Aerox 9 Wireless", false, false), A(0x185A, 0x1858, "SteelSeries Aerox 9 Wireless", true, false),
            A(0x1840, 0x1840, "SteelSeries Prime Wireless", false, false), A(0x1842, 0x1840, "SteelSeries Prime Wireless", true, false),
            A(0x1860, 0x1860, "SteelSeries Aerox 5 Wireless Diablo IV", false, false),
        };

        // SteelSeries GG talks on the same interface and the receiver answers only the latest command, so
        // the query is resent every 100 ms until its echo arrives (1 s in total). 40 FF = mouse unreachable.
        static byte[] QueryEcho(HidDevice d, byte cmd, int minLen, out bool unreachable)
        {
            unreachable = false;
            d.Flush();
            int end = Environment.TickCount + 1000, resend = Environment.TickCount;
            for (;;)
            {
                int now = Environment.TickCount;
                if (end - now <= 0) return null;
                if (now - resend >= 0)
                {
                    if (!d.Write(new byte[] { 0x00, cmd })) return null;
                    resend = now + 100;
                }
                int wait = Math.Min(resend, end) - now;
                if (wait <= 0) continue;
                byte[] r = d.ReadData(wait);
                if (r == null) continue;
                if (r.Length >= minLen && r[0] == cmd) return r;
                if (r.Length >= 2 && r[0] == 0x40 && r[1] == 0xFF) { unreachable = true; return null; }
            }
        }

        static Reading AeroxRead(HidDevice d, ushort pid)
        {
            Aerox m = AeroxModels.FirstOrDefault(a => a.Pid == pid);
            if (m == null) return null;
            var s = new DeviceStatus { Key = "steelseries:" + Util.Hex4(m.ReceiverPid), Name = m.Name, Kind = DeviceKind.Mouse };
            bool unreachable;
            byte[] r = QueryEcho(d, m.Wired ? (byte)0x92 : (byte)0xD2, m.Percent ? 3 : 2, out unreachable);
            if (r == null) return unreachable ? OffR(s) : null;
            if (m.Percent && r[1] > 0x02) return null;
            bool off = m.Percent ? (!m.Wired && r[1] == 0 && r[2] == 0) : (r[1] & 0x7F) == 0;
            if (off) return OffR(s);
            if (m.Percent)
            {
                s.Charging = r[1] != 0;
                if (r[2] <= 100) s.Percent = r[2];
            }
            else if ((r[1] & 0x7F) <= 21)
            {
                s.Percent = ((r[1] & 0x7F) - 1) * 5;
                s.Charging = (r[1] & 0x80) != 0;
            }
            return On(s);
        }

        static Reading Rival(HidDevice d, ushort pid)   // AA 01 -> [0] %, [2] charging
        {
            byte[] r = Util.WriteRead(d, new byte[] { 0x00, 0xAA, 0x01 }, 300, 3);
            if (r == null) return null;
            bool r650 = pid == 0x172B || pid == 0x1726;
            var s = new DeviceStatus
            {
                Key = "steelseries:" + (r650 ? "172B" : Util.Hex4(pid)), Kind = DeviceKind.Mouse,
                Name = r650 ? "SteelSeries Rival 650 Wireless" : pid == 0x1872 ? "SteelSeries Rival 3 Wireless Gen 2" : "SteelSeries Rival 3 Wireless",
                Percent = Util.Clamp100(r[0]), Charging = r[2] != 0
            };
            return On(s);
        }

        static Reading RivalPro(HidDevice d, ushort pid)   // 92 -> 92 00 <mouse %> ...
        {
            d.Flush();
            if (!d.Write(new byte[] { 0x00, 0x92 })) return null;
            byte[] r = Util.ReadUntil(d, x => x.Length >= 3 && x[0] == 0x92 && x[1] == 0x00, 500);
            if (r == null || r[2] > 100) return null;
            return On(new DeviceStatus { Key = "steelseries:" + Util.Hex4(pid), Name = "SteelSeries Rival Pro", Kind = DeviceKind.Mouse, Percent = r[2] });
        }

        class Model { public ushort[] Pids; public Func<HidInfo, bool> Accept; public Func<HidDevice, ushort, Reading> Read; }

        static bool PageFF43(HidInfo c) { return c.UsagePage == 0xFF43 && c.Usage == 0x0202; }
        static bool PageFFC0(HidInfo c) { return c.UsagePage == 0xFFC0 && c.Usage == 0x0001; }
        static Func<HidInfo, bool> Iface(int n) { return c => c.Iface == n && c.OutLen > 0; }

        static readonly Model[] Models = {
            new Model { Pids = new ushort[] { 0x12B3, 0x12B6, 0x12D7 }, Accept = PageFF43, Read = Arctis1 },
            new Model { Pids = new ushort[] { 0x1260, 0x12AD, 0x1252 }, Accept = PageFF43, Read = Arctis7 },
            new Model { Pids = new ushort[] { 0x12C2 }, Accept = Iface(0), Read = Arctis9 },
            new Model { Pids = new ushort[] { 0x1290 }, Accept = Iface(0), Read = ArctisProWireless },
            new Model { Pids = new ushort[] { 0x12E0, 0x225D }, Accept = Iface(4), Read = NovaProWireless },
            new Model { Pids = new ushort[] { 0x220E, 0x2212, 0x2216, 0x2236, 0x2269, 0x226D, 0x2232, 0x2253, 0x230A, 0x2202, 0x22A1,
                                              0x227E, 0x2206, 0x2258, 0x229E, 0x22AD, 0x223A, 0x22A9, 0x227A, 0x22A4, 0x22A5, 0x220A, 0x22A7 },
                        Accept = PageFFC0, Read = NovaFamily },
            new Model { Pids = AeroxModels.Select(a => a.Pid).ToArray(), Accept = Iface(3), Read = AeroxRead },
            new Model { Pids = new ushort[] { 0x1830, 0x1872 }, Accept = Iface(3), Read = Rival },
            new Model { Pids = new ushort[] { 0x172B, 0x1726 }, Accept = Iface(0), Read = Rival },
            new Model { Pids = new ushort[] { 0x1880 }, Accept = Iface(2), Read = RivalPro },
        };

        public static void Poll(PollContext ctx)
        {
            foreach (ushort pid in ctx.Products(Vid))
            {
                Model m = Models.FirstOrDefault(x => x.Pids.Contains(pid));
                if (m == null) continue;
                foreach (HidInfo c in ctx.Find(Vid, pid, m.Accept))
                {
                    Reading r;
                    using (HidDevice d = HidDevice.Open(c))
                    {
                        if (d == null) continue;
                        r = m.Read(d, pid);
                    }
                    if (r == null) continue;
                    if (r.Off) ctx.AddAsleep(r.Status.Key, r.Status.Name, r.Status.Kind, Vid, pid);
                    else ctx.Add(r.Status, Vid, pid);
                    break;
                }
            }
        }
    }
}
