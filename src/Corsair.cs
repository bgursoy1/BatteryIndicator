// Corsair wireless headsets, mice and keyboards (VID 1B1C).
//  * Void / Void Pro / Void Elite / HS70 / HS80 family: output C9 64 -> [2] % (bit 7 = mic up),
//    [4] status (0 offline, 1-2 ok, 4-5 charging). From github.com/Sapd/HeadsetControl.
//  * Bragi devices (Virtuoso, Void V2, HS80 MAX, Slipstream mice / keyboards): GET property
//    02 <target> 02 <prop>; reply [1] source, [2] 02, [3] status (0 ok), [4..7] value LE.
//    Property 0F = battery 0..1000, 10 = charge state (1 charging, 3 full), 12 = paired product id.
//    Target 08 is the device / receiver itself, 09+ are devices paired to a receiver. Read-only GETs.
//    Slot routing from github.com/ckb-next/ckb-next (usb_bragi.c).
//  * Compx mice (Sabre V2 Pro): 17-byte report 08, cmd 03 online, cmd 04 battery (HeyOkay/HaloBattery notes).
// Ported from krisgfx9/Wireless-Device-Battery-Monitor (GPL-3.0).
using System;
using System.Collections.Generic;
using System.Linq;

namespace WirelessBattery
{
    public static class Corsair
    {
        const ushort Vid = 0x1B1C;
        static readonly ushort[] VoidPids = { 0x1B1C, 0x1B27, 0x0A14, 0x0A16, 0x0A17, 0x0A1D, 0x0A1A, 0x1B2A, 0x1B23,
                                              0x1B29, 0x0A55, 0x0A51, 0x0A52, 0x0A38, 0x0A4F, 0x0A2B, 0x0A75, 0x0A56 };
        static readonly ushort[] BragiPids = { 0x2A08, 0x2A02, 0x0A97, 0x0A64, 0x0A62, 0x0A3E, 0x0A3D, 0x2B00 };
        static readonly Dictionary<ushort, string> CompxModels = new Dictionary<ushort, string>
        {
            { 0x2B2A, "Corsair Sabre V2 Pro Ultralight" },
            { 0x2B34, "Corsair Sabre V2 Pro Wireless MG" },
        };

        static bool PollVoid(PollContext ctx, HidInfo c)
        {
            using (HidDevice d = HidDevice.Open(c))
            {
                if (d == null) return false;
                byte[] r = Util.WriteRead(d, new byte[] { 0xC9, 0x64 }, 1000, 5);
                if (r == null) return false;
                byte st = r[4];
                var s = new DeviceStatus
                {
                    Key = "corsair:" + Util.Hex4(c.Pid), Name = Util.CleanName(c.Product, "Corsair wireless headset"),
                    Kind = DeviceKind.Headset, Charging = st == 4 || st == 5
                };
                if (st == 0) { ctx.AddAsleep(s.Key, s.Name, s.Kind, Vid, c.Pid); return true; }
                if (st == 1 || st == 2 || s.Charging) s.Percent = Util.Clamp100(r[2] & 0x7F);
                ctx.Add(s, Vid, c.Pid);
                return true;
            }
        }

        // Two framings: "prefixed" (older Bragi) 02 <target> 02 <prop>, reply 02 <source> 02 <status> <value>;
        // "plain" (newer Slipstream receivers) 00 <target> 02 <prop>, reply <source> 02 <status> <value>.
        class Bragi : IDisposable
        {
            readonly HidDevice d;
            readonly bool numbered;
            int mode;   // 0 unknown, 1 prefixed, 2 plain
            public Bragi(HidInfo c) { d = HidDevice.Open(c); numbered = c.OutLen == 64; }
            public bool Ok { get { return d != null; } }
            public void Dispose() { if (d != null) d.Dispose(); }

            public bool Get(byte target, byte prop, out uint value)
            {
                value = 0;
                if (mode != 2 && Framed(false, target, prop, out value)) { mode = 1; return true; }
                if (mode == 1) return false;
                if (Framed(true, target, prop, out value)) { mode = 2; return true; }
                return false;
            }

            bool Framed(bool plain, byte target, byte prop, out uint value)
            {
                value = 0;
                byte[] req = plain ? new byte[] { 0x00, target, 0x02, prop }
                           : numbered ? new byte[] { 0x02, target, 0x02, prop } : new byte[] { 0x00, 0x02, target, 0x02, prop };
                d.Flush();
                if (!d.Write(req)) return false;
                byte source = (byte)(target & 0x07);
                int o = plain ? 0 : 1;
                byte[] r = Util.ReadUntil(d, x => x.Length >= o + 7 && x[o + 1] == 0x02 && x[o] == source, 300);
                if (r == null || r[o + 2] != 0) return false;
                value = (uint)(r[o + 3] | (r[o + 4] << 8) | (r[o + 5] << 16) | (r[o + 6] << 24));
                return true;
            }
        }

        static bool PollBragi(PollContext ctx, HidInfo c, ushort pid)
        {
            using (var b = new Bragi(c))
            {
                if (!b.Ok) return false;
                bool any = false;
                string product = c.Product ?? "";
                foreach (byte target in new byte[] { 0x09, 0x0A, 0x0B, 0x08 })
                {
                    if (target == 0x08 && any) break;
                    uint level;
                    bool ok = b.Get(target, 0x0F, out level);
                    for (int retry = 0; ok && (level == 0 || level > 1000) && retry < 2; retry++) ok = b.Get(target, 0x0F, out level);
                    if (!ok || level > 1000) continue;
                    var s = new DeviceStatus
                    {
                        Key = "corsair:" + Util.Hex4(pid) + ":" + target,
                        Name = product.Length > 0 ? Util.CleanName(product, "Corsair wireless device") : "Corsair wireless device",
                        Percent = Util.Clamp100(((int)level + 5) / 10)
                    };
                    s.Kind = Util.GuessKind(s.Name);
                    uint devPid;
                    if (target != 0x08 && b.Get(target, 0x12, out devPid))
                    {
                        if (devPid == 0x1B7E) { s.Name = "Corsair Dark Core RGB Pro SE"; s.Kind = DeviceKind.Mouse; }
                        else if ((devPid >> 8) == 0x0A)
                        {
                            s.Kind = DeviceKind.Headset;
                            if (product.Contains("Receiver")) s.Name = "Corsair wireless headset";
                        }
                    }
                    if (s.Kind == DeviceKind.Other && (pid >> 8) == 0x0A) s.Kind = DeviceKind.Headset;
                    if (s.Kind == DeviceKind.Other) s.Kind = Util.KindFromCollections(ctx.All, Vid, pid);
                    uint charge;
                    if (b.Get(target, 0x10, out charge)) s.Charging = charge == 1 || charge == 3;
                    ctx.Add(s, Vid, pid);
                    any = true;
                }
                return any;
            }
        }

        static byte CompxChecksum(byte[] b)
        {
            int sum = 0;
            for (int i = 0; i < 16; i++) sum += b[i];
            return (byte)(0x55 - sum);
        }

        static byte[] CompxQuery(HidDevice d, byte cmd)
        {
            var req = new byte[17];
            req[0] = 0x08; req[1] = cmd;
            req[16] = CompxChecksum(req);
            return d.Query(req, r => r.Length >= 17 && r[0] == 0x08 && r[1] == cmd && r[16] == CompxChecksum(r), 500);
        }

        static bool PollCompx(PollContext ctx, HidInfo c, ushort pid, string name)
        {
            using (HidDevice d = HidDevice.Open(c))
            {
                if (d == null) return false;
                string key = "corsair:" + Util.Hex4(pid);
                byte[] online = CompxQuery(d, 0x03);
                if (online != null && online[6] == 0) { ctx.AddAsleep(key, name, DeviceKind.Mouse, Vid, pid); return true; }
                byte[] bat = CompxQuery(d, 0x04);
                if (bat == null)
                {
                    if (online == null) return false;
                    ctx.AddAsleep(key, name, DeviceKind.Mouse, Vid, pid);
                    return true;
                }
                var s = new DeviceStatus { Key = key, Name = name, Kind = DeviceKind.Mouse, Charging = bat[7] != 0 };
                if (bat[6] <= 100) s.Percent = bat[6];
                ctx.Add(s, Vid, pid);
                return true;
            }
        }

        public static void Poll(PollContext ctx)
        {
            foreach (ushort pid in ctx.Products(Vid))
            {
                if (VoidPids.Contains(pid))
                {
                    foreach (HidInfo c in ctx.Find(Vid, pid, c => (c.UsagePage == 0xFFC5 || c.UsagePage == 0xFF00) && c.OutLen > 0))
                        if (PollVoid(ctx, c)) break;
                    continue;
                }
                string compxName;
                if (CompxModels.TryGetValue(pid, out compxName))
                {
                    foreach (HidInfo c in ctx.Find(Vid, pid, c => c.UsagePage == 0xFF02 && c.Usage == 0x0002 && c.OutLen >= 17 && c.InLen >= 17))
                        if (PollCompx(ctx, c, pid, compxName)) break;
                    continue;
                }
                bool known = BragiPids.Contains(pid);
                var colls = ctx.Find(Vid, pid, c =>
                {
                    bool sizes = (c.OutLen == 64 || c.OutLen == 65) && (c.InLen == 64 || c.InLen == 65);
                    return sizes && (c.UsagePage == 0xFF42 || (known && c.UsagePage >= 0xFF00) || (known && c.Iface == 4));
                });
                foreach (HidInfo c in colls)
                    if (PollBragi(ctx, c, pid)) break;
            }
        }
    }
}
