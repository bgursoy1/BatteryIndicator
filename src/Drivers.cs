// Shared plumbing for the vendor drivers: every driver looks at the enumerated HID collections, talks to
// the devices it recognises and adds what it finds. A driver claims a vendor / product id once it has
// handled it, so the generic fallbacks at the end of the chain do not report the same device twice.
//
// The vendor drivers are ports of the GPL-3.0 drivers of krisgfx9/Wireless-Device-Battery-Monitor
// (github.com/krisgfx9/Wireless-Device-Battery-Monitor), which credit the projects they learned the
// protocols from; those credits are repeated at the top of each file here.
using System;
using System.Collections.Generic;
using System.Linq;

namespace WirelessBattery
{
    public class PollContext
    {
        public readonly List<HidInfo> All;
        public readonly Action<string> Log;
        public readonly List<PollResult> Results = new List<PollResult>();
        readonly HashSet<uint> claimed = new HashSet<uint>();

        public PollContext(List<HidInfo> all, Action<string> log) { All = all; Log = log; }

        static uint Id(ushort vid, ushort pid) { return ((uint)vid << 16) | pid; }
        public bool IsClaimed(ushort vid, ushort pid) { return claimed.Contains(Id(vid, pid)); }
        public void Claim(ushort vid, ushort pid) { claimed.Add(Id(vid, pid)); }

        // A fresh reading. A second result with the same key (a device answering through its cable and its
        // receiver) only replaces an asleep one.
        public void Add(DeviceStatus s, ushort vid, ushort pid)
        {
            Claim(vid, pid);
            int i = Results.FindIndex(r => r.Key == s.Key);
            var res = new PollResult { State = LinkState.Ok, Status = s, Key = s.Key, Name = s.Name, Kind = s.Kind };
            if (i < 0) Results.Add(res);
            else if (Results[i].State != LinkState.Ok) Results[i] = res;
        }

        // The receiver is there but the device behind it does not answer: the app keeps its last level, dimmed.
        public void AddAsleep(string key, string name, DeviceKind kind, ushort vid, ushort pid)
        {
            Claim(vid, pid);
            if (Results.Any(r => r.Key == key)) return;
            Results.Add(new PollResult { State = LinkState.Asleep, Key = key, Name = name, Kind = kind });
        }

        public void AddResult(PollResult r, Func<HidInfo, bool> owned)
        {
            if (r == null || r.State == LinkState.NoDevice) return;
            foreach (HidInfo c in All.Where(owned)) Claim(c.Vid, c.Pid);
            Results.Add(r);
        }

        // Distinct product ids of a vendor that no driver has claimed yet.
        public List<ushort> Products(ushort vid)
        {
            return All.Where(c => c.Vid == vid && !IsClaimed(c.Vid, c.Pid)).Select(c => c.Pid).Distinct().OrderBy(p => p).ToList();
        }

        public List<HidInfo> Find(ushort vid, ushort pid, Func<HidInfo, bool> pred)
        {
            return All.Where(c => c.Vid == vid && c.Pid == pid && pred(c)).ToList();
        }

        public string ProductName(ushort vid, ushort pid)
        {
            return All.Where(c => c.Vid == vid && c.Pid == pid).Select(c => c.Product).FirstOrDefault(n => !string.IsNullOrEmpty(n)) ?? "";
        }
    }

    public static class Util
    {
        public static int Clamp100(int v) { return v < 0 ? 0 : v > 100 ? 100 : v; }

        public static int MapTo100(int v, int min, int max)
        {
            if (max <= min) return -1;
            return Clamp100((v - min) * 100 / (max - min));
        }

        // Piecewise linear lookup; `volts` is descending, `pct` the matching percentages.
        public static int Interpolate(int mv, int[] volts, int[] pct)
        {
            if (mv >= volts[0]) return pct[0];
            for (int i = 1; i < volts.Length; i++)
            {
                if (mv < volts[i]) continue;
                int dv = volts[i - 1] - volts[i];
                return dv == 0 ? pct[i] : pct[i] + (pct[i - 1] - pct[i]) * (mv - volts[i]) / dv;
            }
            return pct[pct.Length - 1];
        }

        public static string Hex4(int v) { return v.ToString("X4"); }

        // Long products names end in the receiver's description; the device is what matters.
        public static string CleanName(string n, string fallback)
        {
            n = (n ?? "").Trim();
            foreach (string suffix in new[] { " HyperSpeed Dongle", " Wireless Receiver", " USB Receiver", " Dongle", " Receiver", " (Wired)", " (Wireless)" })
                if (n.Length > suffix.Length && n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - suffix.Length);
            return n.Length > 0 ? n : fallback;
        }

        public static DeviceKind GuessKind(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            Func<string[], bool> has = words => words.Any(w => n.Contains(w));
            if (has(new[] { "controller", "gamepad", "dualsense", "dualshock", "joy-con", "xbox wireless" })) return DeviceKind.Gamepad;
            if (has(new[] { "headset", "headphone", "arctis", "cloud", "virtuoso", "blackshark", "barracuda", "kraken", "earbud", "buds", " hs", "void", "astro" })) return DeviceKind.Headset;
            if (has(new[] { "keyboard", "keys", "blackwidow", "huntsman", "deathstalker", "ornata", "craft", "k70", "k100", "k57", "k63", "apex" })) return DeviceKind.Keyboard;
            if (has(new[] { "mouse", "mice", "trackball", "trackpad", "viper", "deathadder", "basilisk", "naga", "orochi", "cobra", "aerox", "rival", "prime", "sabre", "harpoon", "dark core", "ironclaw", "m65", "lift", "mx master", "mx anywhere", "superlight" })) return DeviceKind.Mouse;
            if (has(new[] { "phone", "iphone", "galaxy s", "pixel" })) return DeviceKind.Phone;
            return DeviceKind.Other;
        }

        // From the collections Windows sees on the device: a gamepad, a keyboard (two keyboard collections
        // beat one mouse collection: keyboards with a knob have one), or a mouse.
        public static DeviceKind KindFromCollections(List<HidInfo> all, ushort vid, ushort pid)
        {
            var mine = all.Where(c => c.Vid == vid && c.Pid == pid && c.UsagePage == 0x01).ToList();
            if (mine.Any(c => c.Usage == 0x04 || c.Usage == 0x05)) return DeviceKind.Gamepad;
            int keyboards = mine.Count(c => c.Usage == 0x06);
            bool mouse = mine.Any(c => c.Usage == 0x02);
            if (keyboards >= 2 || (keyboards == 1 && !mouse)) return DeviceKind.Keyboard;
            if (mouse) return DeviceKind.Mouse;
            return DeviceKind.Other;
        }

        public static DeviceKind Guess(List<HidInfo> all, ushort vid, ushort pid, string name)
        {
            DeviceKind k = GuessKind(name);
            return k != DeviceKind.Other ? k : KindFromCollections(all, vid, pid);
        }

        // Reads input reports (zero report id dropped) until `match` accepts one or the time is up.
        public static byte[] ReadUntil(HidDevice d, Func<byte[], bool> match, int timeoutMs)
        {
            int end = Environment.TickCount + timeoutMs;
            for (;;)
            {
                int left = end - Environment.TickCount;
                if (left <= 0) return null;
                byte[] r = d.ReadData(left);
                if (r == null) return null;
                if (match(r)) return r;
            }
        }

        public static byte[] WriteRead(HidDevice d, byte[] req, int timeoutMs, int minLen)
        {
            d.Flush();
            if (!d.Write(req)) return null;
            return ReadUntil(d, r => r.Length >= minLen, timeoutMs);
        }
    }

    // Runs all drivers in order. HyperX and ATK first (the devices this app was written for), the
    // vendor drivers next, and the generic fallbacks (HID battery usage, Windows' Bluetooth level) last.
    public static class Drivers
    {
        public static List<PollResult> PollAll(List<HidInfo> all, Action<string> log, IEnumerable<DeviceStatus> earlier)
        {
            var ctx = new PollContext(all, log);
            Run(ctx, "HyperX", () => ctx.AddResult(HyperX.Poll(all, log), HyperX.Owns));
            Run(ctx, "ATK", () => ctx.AddResult(Atk.Poll(all, log), Atk.Owns));
            Run(ctx, "Logitech", () => Logitech.Poll(ctx));
            Run(ctx, "Razer", () => Razer.Poll(ctx));
            Run(ctx, "SteelSeries", () => SteelSeries.Poll(ctx));
            Run(ctx, "Corsair", () => Corsair.Poll(ctx));
            Run(ctx, "PlayStation", () => PlayStation.Poll(ctx));
            Run(ctx, "Xbox", () => Xbox.Poll(ctx));
            Run(ctx, "Generic HID", () => GenericHid.Poll(ctx));
            Run(ctx, "Bluetooth", () => Bluetooth.Poll(ctx, earlier));
            return ctx.Results;
        }

        // One misbehaving driver must not take the others down.
        static void Run(PollContext ctx, string name, Action a)
        {
            try { a(); }
            catch (Exception e) { ctx.Log(name + " driver failed: " + e.Message); }
        }
    }
}
