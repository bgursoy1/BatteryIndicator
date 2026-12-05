// Battery readers for the HyperX Cloud III Wireless headset and ATK wireless mice.
// Protocol facts (not code) come from public reverse-engineering notes:
//   HyperX Cloud III: github.com/Medprj/HyperXWM, github.com/Sapd/HeadsetControl
//   ATK / Kysona report 08: Linux drivers/hid/hid-kysona.c (Lode Willems)
//   ATK BITMOUSE (NearLink dongles): github.com/qwr79/mouse-battery
using System;
using System.Collections.Generic;
using System.Linq;

namespace WirelessBattery
{
    public enum DeviceKind { Headset, Mouse, Earbuds, Keyboard, Gamepad, Phone, Other }

    public class DeviceStatus
    {
        public string Key;          // stable id, one display item per key
        public string Name;
        public DeviceKind Kind;
        public int Percent = -1;    // -1 = unknown
        public bool Charging;
        public string Detail;       // extra tooltip line (AirPods: left / right / case)
        public bool Stale;          // last known value, the device is asleep or off right now
    }

    // NoDevice: receiver not plugged in. Off / Asleep: receiver present, device not answering. Ok: fresh reading.
    public enum LinkState { NoDevice, Off, Asleep, Ok }

    public class PollResult
    {
        public LinkState State;
        public DeviceStatus Status;   // set when State == Ok
        public string Key, Name;      // which device this is about (set whenever a receiver was found)
        public DeviceKind Kind;
    }

    public static class HyperX
    {
        const ushort Vid = 0x03F0;
        static readonly ushort[] Cloud3Pids = { 0x05B7, 0x0C9D };
        const string Key = "hyperx-cloud3", Name = "HyperX Cloud III Wireless";

        public static bool Owns(HidInfo c) { return c.Vid == Vid && Cloud3Pids.Contains(c.Pid); }

        public static PollResult Poll(List<HidInfo> all, Action<string> log)
        {
            var result = new PollResult { State = LinkState.NoDevice };
            foreach (HidInfo c in all.Where(c => c.Vid == Vid && Cloud3Pids.Contains(c.Pid) && c.OutLen == 62 && c.InLen == 62))
            {
                result = new PollResult { State = LinkState.Asleep, Key = Key, Name = Name, Kind = DeviceKind.Headset };
                using (HidDevice d = HidDevice.Open(c))
                {
                    if (d == null) { log("HyperX: cannot open " + c); continue; }
                    // Report 66 <cmd>; reply 66 <cmd> ...
                    Func<byte, byte[]> q = cmd => d.Query(new byte[] { 0x66, cmd },
                        r => r.Length >= 5 && r[0] == 0x66 && r[1] == cmd, 800);
                    byte[] link = q(0x82);   // [2] = headset connected to the dongle
                    if (link == null) { log("HyperX: no reply on " + c); continue; }
                    log("HyperX link reply: " + BitConverter.ToString(link, 0, 8));
                    if (link[2] == 0) { result.State = LinkState.Off; return result; }
                    var s = new DeviceStatus { Key = Key, Name = Name, Kind = DeviceKind.Headset };
                    byte[] bat = q(0x89);    // [2..3] = millivolts, [4] = percent
                    if (bat != null)
                    {
                        log("HyperX battery reply: " + BitConverter.ToString(bat, 0, 8));
                        if (bat[4] <= 100) s.Percent = bat[4];
                    }
                    if (s.Percent < 0) return result;   // linked but no reading: keep the last value
                    byte[] chg = q(0x8A);    // [2] = 1 while charging
                    if (chg != null) s.Charging = chg[2] == 1;
                    result.State = LinkState.Ok;
                    result.Status = s;
                    return result;
                }
            }
            return result;
        }
    }

    public static class Atk
    {
        const ushort Vid = 0x373B;
        // ATK headsets use a serial protocol; never send them mouse frames.
        static readonly ushort[] HeadsetPids = { 0x11CA, 0x11CB, 0x1203, 0x1204 };

        public static bool Owns(HidInfo c) { return c.Vid == Vid && !HeadsetPids.Contains(c.Pid); }

        public static PollResult Poll(List<HidInfo> all, Action<string> log)
        {
            var result = new PollResult { State = LinkState.NoDevice };
            foreach (ushort pid in all.Where(c => c.Vid == Vid && !HeadsetPids.Contains(c.Pid)).Select(c => c.Pid).Distinct())
            {
                var colls = all.Where(c => c.Vid == Vid && c.Pid == pid).ToList();
                PollResult r = PollBitmouse(colls, pid, log) ?? PollKysona(colls, pid, log);
                if (r == null) continue;   // not a mouse receiver (e.g. the RS7 Air keyboard)
                if (r.State == LinkState.Ok) return r;
                if (r.State > result.State) result = r;
            }
            return result;
        }

        static string NameFor(List<HidInfo> colls, ushort pid)
        {
            if (pid == 0x11D9) return "ATK Y9 Ultimate";   // its receiver calls itself "Wireless mouse 8k dongle-L"
            string p = colls.Select(c => c.Product).FirstOrDefault(n => !string.IsNullOrEmpty(n)) ?? "";
            foreach (string suffix in new[] { " Dongle", " Receiver", " 2.4G", " Wireless Receiver" })
                if (p.EndsWith(suffix)) p = p.Substring(0, p.Length - suffix.Length);
            return p.Length > 0 ? p : "ATK mouse";
        }

        static PollResult Found(List<HidInfo> colls, ushort pid, LinkState state)
        {
            return new PollResult { State = state, Key = string.Format("atk-{0:X4}", pid), Name = NameFor(colls, pid), Kind = DeviceKind.Mouse };
        }

        // Kysona protocol: 17-byte report 08 [08][cmd][0 x14][checksum], checksum = 0x55 - sum(bytes 0..15).
        //   cmd 03 -> [6] = 1 when the mouse is linked to the dongle
        //   cmd 04 -> [6] = percent, [7] = charging
        static byte Checksum(byte[] b)
        {
            int sum = 0;
            for (int i = 0; i < 16; i++) sum += b[i];
            return (byte)(0x55 - sum);
        }

        static byte[] KysonaQuery(HidDevice d, byte cmd)
        {
            var req = new byte[17];
            req[0] = 0x08;
            req[1] = cmd;
            req[16] = Checksum(req);
            return d.Query(req, r => r.Length >= 17 && r[0] == 0x08 && r[1] == cmd && r[16] == Checksum(r), 500);
        }

        static PollResult PollKysona(List<HidInfo> colls, ushort pid, Action<string> log)
        {
            // FF60:0061 is the QMK/VIA raw-HID channel of keyboards on ATK receivers (e.g. RS7 Air): never touch it.
            var candidates = colls.Where(c => c.UsagePage != 0xFF60)
                                  .Where(c => (c.OutLen == 17 && c.InLen == 17) || (c.UsagePage >= 0xFF00 && c.OutLen >= 17 && c.InLen >= 17))
                                  .OrderByDescending(c => c.UsagePage == 0xFF02 && c.Usage == 0x0002).ToList();
            foreach (HidInfo c in candidates)
            {
                using (HidDevice d = HidDevice.Open(c))
                {
                    if (d == null) { log("ATK: cannot open " + c); continue; }
                    byte[] online = KysonaQuery(d, 0x03);
                    if (online != null) log("ATK online reply: " + BitConverter.ToString(online));
                    if (online != null && online[6] == 0) return Found(colls, pid, LinkState.Off);   // asleep or switched off
                    byte[] bat = KysonaQuery(d, 0x04);
                    if (bat == null)
                    {
                        if (online == null) { log("ATK: no reply on " + c); continue; }
                        return Found(colls, pid, LinkState.Asleep);
                    }
                    log("ATK battery reply: " + BitConverter.ToString(bat));
                    if (bat[6] > 100) return Found(colls, pid, LinkState.Asleep);
                    PollResult r = Found(colls, pid, LinkState.Ok);
                    r.Status = new DeviceStatus { Key = r.Key, Name = r.Name, Kind = DeviceKind.Mouse, Percent = bat[6], Charging = bat[7] != 0 };
                    return r;
                }
            }
            return null;
        }

        // BITMOUSE protocol (NearLink dongles), 64-byte output report 08 on FF05:0001:
        //   [08][checksum][72][02][00][01][cmd][01][0 ...], checksum = sum(bytes 2..63) & 0xFF
        //   reply [08][72][status][seq][00][cmd][01][value]; status FF = error. cmd 07 = percent, 0F = charging.
        static int BitmouseQuery(HidDevice d, byte cmd)
        {
            var req = new byte[64];
            req[0] = 0x08; req[2] = 0x72; req[3] = 0x02; req[5] = 0x01; req[6] = cmd; req[7] = 0x01;
            int sum = 0;
            for (int i = 2; i < 64; i++) sum += req[i];
            req[1] = (byte)(sum & 0xFF);
            byte[] r = d.Query(req, x => x.Length >= 8 && x[0] == 0x08 && x[1] == 0x72 && x[5] == cmd, 700);
            if (r == null || r[2] == 0xFF) return -1;
            return r[7];
        }

        static PollResult PollBitmouse(List<HidInfo> colls, ushort pid, Action<string> log)
        {
            foreach (HidInfo c in colls.Where(c => c.UsagePage == 0xFF05 && c.Usage == 0x0001 && c.OutLen >= 64 && c.InLen >= 8))
            {
                using (HidDevice d = HidDevice.Open(c))
                {
                    if (d == null) { log("ATK: cannot open " + c); continue; }
                    int level = BitmouseQuery(d, 0x07);
                    log("ATK bitmouse level: " + level);
                    if (level < 1 || level > 100) return null;   // asleep, or not this protocol: let Kysona try
                    PollResult r = Found(colls, pid, LinkState.Ok);
                    r.Status = new DeviceStatus { Key = r.Key, Name = r.Name, Kind = DeviceKind.Mouse, Percent = level, Charging = BitmouseQuery(d, 0x0F) == 1 };
                    return r;
                }
            }
            return null;
        }
    }
}
