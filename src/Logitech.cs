// Logitech HID++ (VID 046D): Unifying / Bolt / Lightspeed receivers, wired or Bluetooth devices, G headsets.
// Features are discovered through the root feature, so no per-model table is needed.
//   Message: [report][device index][feature index][function << 4 | sw id][params...]
//   report 0x10 = short (7 bytes), 0x11 = long (20 bytes)
//   Battery features: 0x1004 unified battery, 0x1000 battery level, 0x1001 voltage, 0x1F20 ADC (headsets).
//   HID++ 1.0 devices: registers 0x0D and 0x07.
// Protocol references: Logitech HID++ 2.0 drafts, github.com/pwr-Solaar/Solaar, github.com/Sapd/HeadsetControl
// (headset voltage curves). Ported from krisgfx9/Wireless-Device-Battery-Monitor (GPL-3.0).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace WirelessBattery
{
    public static class Logitech
    {
        const ushort Vid = 0x046D;
        const byte SwId = 0x0D;

        // Receiver slots seen answering before, so a sleeping device stays on the taskbar, dimmed.
        class Seen { public string Key, Name; public DeviceKind Kind; }
        static readonly Dictionary<string, Seen> seen = new Dictionary<string, Seen>();

        class Hidpp : IDisposable
        {
            HidDevice s, l;
            public Hidpp(HidInfo shortC, HidInfo longC)
            {
                if (shortC != null) s = HidDevice.Open(shortC);
                if (longC != null) l = HidDevice.Open(longC);
            }
            public bool Ok { get { return s != null || l != null; } }
            public void Dispose() { if (s != null) s.Dispose(); if (l != null) l.Dispose(); }

            // 1 = reply (params in p), 0 = error reply (code in err), -1 = no answer.
            public int Request(byte idx, byte b2, byte b3, byte[] prm, out byte[] p, out byte err, bool forceShort = false, int timeoutMs = 500)
            {
                p = null; err = 0;
                bool useLong = l != null && !forceShort;
                if (!useLong && s == null) return -1;
                var msg = new byte[useLong ? 20 : 7];
                msg[0] = (byte)(useLong ? 0x11 : 0x10);
                msg[1] = idx; msg[2] = b2; msg[3] = b3;
                for (int i = 0; prm != null && i < prm.Length && 4 + i < msg.Length; i++) msg[4 + i] = prm[i];
                if (l != null) l.Flush();
                if (s != null) s.Flush();
                if (!(useLong ? l : s).Write(msg)) return -1;
                int end = Environment.TickCount + timeoutMs;
                while (end - Environment.TickCount > 0)
                {
                    foreach (HidDevice d in new[] { l, s })
                    {
                        if (d == null) continue;
                        byte[] r;
                        while (end - Environment.TickCount > 0 && (r = d.Read(15)) != null && r.Length >= 7)
                        {
                            if ((r[0] != 0x10 && r[0] != 0x11) || r[1] != idx) continue;
                            if (r[2] == b2 && r[3] == b3) { p = r.Skip(4).ToArray(); return 1; }
                            if ((r[2] == 0xFF || r[2] == 0x8F) && r[3] == b2 && r[4] == b3) { err = r[5]; return 0; }
                        }
                    }
                }
                return -1;
            }

            public bool Call(byte idx, byte feature, int fn, byte[] prm, out byte[] p)
            {
                byte err;
                return Request(idx, feature, (byte)((fn << 4) | SwId), prm, out p, out err) == 1;
            }

            public byte FeatureIndex(byte idx, ushort feature)
            {
                byte[] p;
                return Call(idx, 0x00, 0, new[] { (byte)(feature >> 8), (byte)feature }, out p) && p.Length > 0 ? p[0] : (byte)0;
            }
        }

        static int LiIonPercent(int mv)
        {
            return Util.Interpolate(mv, new[] { 4186, 4067, 3989, 3922, 3859, 3811, 3778, 3751, 3717, 3671, 3646, 3579, 3500 },
                                        new[] { 100, 90, 80, 70, 60, 50, 40, 30, 20, 10, 5, 2, 0 });
        }

        static readonly int[] Steps20 = { 100, 95, 90, 85, 80, 75, 70, 65, 60, 55, 50, 45, 40, 35, 30, 25, 20, 15, 10, 5, 0 };

        static int HeadsetPercent(ushort pid, int mv)
        {
            int[] six = { 100, 50, 30, 20, 5, 0 };
            switch (pid)
            {
                case 0x0A66: return Util.Interpolate(mv, new[] { 4200, 3850, 3790, 3750, 3680, 3330 }, six);   // G533
                case 0x0AC4: return Util.Interpolate(mv, new[] { 4175, 3817, 3766, 3730, 3664, 3310 }, six);   // G535
                case 0x0A5C: case 0x0A89: case 0x0A5B: case 0x0A87: case 0x0AFE:                              // G633 / G933 family
                    return Util.Interpolate(mv, new[] { 4100, 3950, 3850, 3750, 3650, 3500, 3300, 3150 }, new[] { 100, 80, 60, 40, 20, 10, 5, 0 });
                case 0x0AB5:                                                                                    // G733
                    return Util.Interpolate(mv, new[] { 4175, 4127, 4086, 4054, 4001, 3968, 3944, 3914, 3875, 3840, 3818,
                                                        3800, 3783, 3771, 3759, 3744, 3725, 3695, 3675, 3630, 3341 }, Steps20);
                case 0x0AAA: case 0x0ABA:                                                                       // PRO X Wireless
                    return Util.Interpolate(mv, new[] { 4102, 4046, 3993, 3950, 3915, 3877, 3838, 3809, 3789, 3772, 3758,
                                                        3747, 3736, 3722, 3707, 3687, 3661, 3644, 3548, 3426, 3293 }, Steps20);
                case 0x0AA7: case 0x0AFB: return Util.Interpolate(mv, new[] { 4150, 3830, 3780, 3740, 3670, 3320 }, six);   // G PRO
                default: return Util.Interpolate(mv, new[] { 4100, 3850, 3780, 3730, 3650, 3300 }, six);
            }
        }

        static DeviceKind KindFromType(byte t)
        {
            switch (t)
            {
                case 0x00: case 0x02: return DeviceKind.Keyboard;
                case 0x03: case 0x04: case 0x05: return DeviceKind.Mouse;
                case 0x08: return DeviceKind.Headset;
                case 0x0B: case 0x0C: return DeviceKind.Gamepad;
                default: return DeviceKind.Other;
            }
        }

        static bool ReadBattery20(Hidpp h, byte idx, ushort pid, DeviceStatus s)
        {
            byte[] p;
            byte f = h.FeatureIndex(idx, 0x1004);   // UNIFIED_BATTERY get_status
            if (f != 0 && h.Call(idx, f, 1, null, out p) && p.Length >= 3)
            {
                int soc = p[0], level = p[1], st = p[2];
                if (soc > 0 && soc <= 100) s.Percent = soc;
                else if (level != 0)
                {
                    s.Percent = (level & 8) != 0 ? 100 : (level & 4) != 0 ? 60 : (level & 2) != 0 ? 20 : 5;
                    s.Detail = "Seviye: " + ((level & 8) != 0 ? "dolu" : (level & 4) != 0 ? "iyi" : (level & 2) != 0 ? "düşük" : "kritik");
                }
                s.Charging = st == 1 || st == 2 || st == 3;
                return true;
            }
            f = h.FeatureIndex(idx, 0x1000);        // BATTERY_STATUS
            if (f != 0 && h.Call(idx, f, 0, null, out p) && p.Length >= 3)
            {
                int st = p[2];
                s.Charging = st >= 1 && st <= 4;
                s.Percent = p[0] <= 100 ? p[0] : -1;
                if (s.Percent == 0 && st == 3) s.Percent = 100;
                return true;
            }
            f = h.FeatureIndex(idx, 0x1001);        // BATTERY_VOLTAGE
            if (f != 0 && h.Call(idx, f, 0, null, out p) && p.Length >= 3)
            {
                int mv = (p[0] << 8) | p[1];
                s.Charging = (p[2] & 0x80) != 0;
                if (mv != 0) s.Percent = LiIonPercent(mv);
                return true;
            }
            f = h.FeatureIndex(idx, 0x1F20);        // ADC_MEASUREMENT (headsets)
            if (f != 0 && h.Call(idx, f, 0, null, out p) && p.Length >= 3)
            {
                int mv = (p[0] << 8) | p[1];
                s.Charging = p[2] == 0x03;
                if (mv != 0) s.Percent = HeadsetPercent(pid, mv);
                return true;
            }
            return false;
        }

        static void ReadNameAndType20(Hidpp h, byte idx, DeviceStatus s)
        {
            byte f = h.FeatureIndex(idx, 0x0005);   // DEVICE_NAME
            if (f == 0) return;
            byte[] p;
            if (h.Call(idx, f, 0, null, out p) && p.Length > 0)
            {
                int len = p[0];
                var name = new StringBuilder();
                while (name.Length < len)
                {
                    if (!h.Call(idx, f, 1, new[] { (byte)name.Length }, out p) || p.Length == 0) break;
                    int before = name.Length;
                    foreach (byte ch in p)
                    {
                        if (name.Length >= len || ch == 0) break;
                        name.Append((char)ch);
                    }
                    if (name.Length == before) break;
                }
                string n = name.ToString().Trim();
                if (n.Length > 0) s.Name = n.StartsWith("Logitech") || n.StartsWith("G ") || n.StartsWith("MX") ? n : "Logitech " + n;
            }
            if (h.Call(idx, f, 2, null, out p) && p.Length > 0) s.Kind = KindFromType(p[0]);
        }

        // DEVICE_INFORMATION unit id: one physical device keeps one key on its receiver and on its cable.
        static string ReadUnitId20(Hidpp h, byte idx)
        {
            byte f = h.FeatureIndex(idx, 0x0003);
            byte[] p;
            if (f == 0 || !h.Call(idx, f, 0, null, out p) || p.Length < 5) return "";
            if (p[1] == 0 && p[2] == 0 && p[3] == 0 && p[4] == 0) return "";
            return Util.Hex4((p[1] << 8) | p[2]) + Util.Hex4((p[3] << 8) | p[4]);
        }

        static bool ReadBattery10(Hidpp h, byte idx, DeviceStatus s)
        {
            byte[] p;
            byte err;
            if (h.Request(idx, 0x81, 0x0D, null, out p, out err, true) == 1 && p.Length >= 3 && p[0] != 0 && p[0] <= 100)
            {
                s.Percent = p[0];
                s.Charging = p[2] >= 0x21 && p[2] <= 0x26;
                return true;
            }
            if (h.Request(idx, 0x81, 0x07, null, out p, out err, true) == 1 && p.Length >= 2 && p[0] != 0)
            {
                int[] pct = { 0, 5, 10, 20, 35, 50, 75, 100 };
                s.Percent = pct[Math.Min(7, (int)p[0])];
                s.Charging = p[1] >= 0x21 && p[1] <= 0x26;
                return true;
            }
            return false;
        }

        static void PollDevice(PollContext ctx, ushort pid, HidInfo shortC, HidInfo longC, string suffix)
        {
            using (var h = new Hidpp(shortC, longC))
            {
                if (!h.Ok) return;
                HidInfo any = longC ?? shortC;
                string product = any.Product ?? "";
                bool isReceiver = product.Contains("Receiver");
                bool passthrough = pid == 0xC54F;   // PRO X SUPERSTRIKE dongle: the mouse is always index 1
                byte[] p;
                byte err;
                byte[] indices;
                if (passthrough) indices = new byte[] { 1 };
                else if (any.IsBluetooth ||
                         (!isReceiver && h.Request(0xFF, 0x00, 0x10 | SwId, new byte[] { 0, 0, 0x5A }, out p, out err, false, 400) == 1 && p.Length >= 3 && p[0] >= 2))
                    indices = new byte[] { 0xFF };
                else indices = new byte[] { 1, 2, 3, 4, 5, 6 };

                foreach (byte idx in indices)
                {
                    string slot = "logi:" + Util.Hex4(pid) + suffix + ":" + idx;
                    var s = new DeviceStatus
                    {
                        Key = slot,
                        Name = idx == 0xFF && product.Length > 0 ? product : "Logitech wireless device",
                        Kind = DeviceKind.Other
                    };
                    int r = h.Request(idx, 0x00, 0x10 | SwId, new byte[] { 0, 0, 0x5A }, out p, out err, false, idx == 0xFF ? 400 : 1000);
                    bool found = false;
                    if (r == 1 && p.Length >= 3 && p[0] >= 2)
                    {
                        ReadNameAndType20(h, idx, s);
                        found = ReadBattery20(h, idx, pid, s);
                        string unit = found ? ReadUnitId20(h, idx) : "";
                        if (unit.Length > 0) s.Key = "logi:unit:" + unit;
                        if (found && s.Kind == DeviceKind.Other && longC != null && longC.UsagePage == 0xFF43) s.Kind = DeviceKind.Headset;
                    }
                    else if (r == 0 && err == 0x01) found = ReadBattery10(h, idx, s);   // HID++ 1.0 device

                    if (found)
                    {
                        if (s.Kind == DeviceKind.Other) s.Kind = Util.GuessKind(s.Name);
                        if (passthrough && s.Kind == DeviceKind.Other) s.Kind = DeviceKind.Mouse;
                        ctx.Add(s, Vid, pid);
                        if (idx != 0xFF) lock (seen) seen[slot] = new Seen { Key = s.Key, Name = s.Name, Kind = s.Kind };
                        continue;
                    }
                    // A receiver slot that answered before: the device is asleep or switched off.
                    Seen was;
                    bool known;
                    lock (seen) known = seen.TryGetValue(slot, out was);
                    if (known) ctx.AddAsleep(was.Key, was.Name, was.Kind, Vid, pid);
                }
            }
        }

        public static void Poll(PollContext ctx)
        {
            foreach (ushort pid in ctx.Products(Vid))
            {
                bool passthrough = pid == 0xC54F;
                var shorts = ctx.Find(Vid, pid, c => c.OutLen == 7 &&
                    ((c.UsagePage == 0xFF00 && c.Usage == 0x0001) || (passthrough && c.UsagePage == 0xFF43 && c.Usage == 0x0301)));
                var longs = ctx.Find(Vid, pid, c => c.OutLen == 20 &&
                    ((c.UsagePage == 0xFF00 && c.Usage == 0x0002) || (c.UsagePage == 0xFF43 && (c.Usage == 0x0202 || (passthrough && c.Usage == 0x0302)))));
                // One group per physical device (two identical receivers are polled separately).
                var groups = shorts.Concat(longs).Select(c => c.PhysicalKey).Distinct().ToList();
                for (int g = 0; g < groups.Count; g++)
                {
                    HidInfo sc = shorts.FirstOrDefault(c => c.PhysicalKey == groups[g]);
                    HidInfo lc = longs.FirstOrDefault(c => c.PhysicalKey == groups[g]);
                    PollDevice(ctx, pid, sc, lc, g == 0 ? "" : "#" + (g + 1));
                }
            }
        }
    }
}
