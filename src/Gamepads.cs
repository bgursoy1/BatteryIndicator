// Game controllers.
//  * Sony DualShock 4 / DualSense / DualSense Edge (VID 054C), USB or Bluetooth. The battery is in the
//    regular input report: DS4 USB report 01 byte 30, Bluetooth report 11 byte 32 (bits 0-3 level, bit 4
//    cable); DualSense USB report 01 byte 53, Bluetooth report 31 byte 54 (bits 0-3 level 0-10, bits 4-7
//    state). Over Bluetooth both send a reduced report until feature report 05 is read once, as games do.
//    Layout reference: Linux drivers/hid/hid-playstation.c.
//  * Xbox controllers: Windows.Gaming.Input battery report (remaining / full mWh) for every pad Windows
//    knows; XInput's coarse levels as a fallback.
// Ported from krisgfx9/Wireless-Device-Battery-Monitor (GPL-3.0).
using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Windows.Gaming.Input;

namespace WirelessBattery
{
    public static class PlayStation
    {
        const ushort Vid = 0x054C;
        static bool IsDs4(ushort pid) { return pid == 0x05C4 || pid == 0x09CC || pid == 0x0BA0; }
        static bool IsDualSense(ushort pid) { return pid == 0x0CE6 || pid == 0x0DF2; }

        public static void Poll(PollContext ctx)
        {
            foreach (HidInfo c in ctx.All.Where(c => c.Vid == Vid && (IsDs4(c.Pid) || IsDualSense(c.Pid)) && c.UsagePage == 0x01 && c.Usage == 0x05).ToList())
            {
                using (HidDevice d = HidDevice.Open(c))
                {
                    if (d == null) continue;
                    bool bt = c.InLen > 64;
                    if (bt) d.GetFeature(0x05);   // switches the controller to full reports
                    int pct = -1;
                    bool charging = false, found = false, empty = false;
                    int end = Environment.TickCount + 500;
                    while (!found && end - Environment.TickCount > 0)
                    {
                        byte[] r = d.Read(100);
                        if (r == null || r.Length < 10) continue;
                        if (IsDs4(c.Pid))
                        {
                            int at = r[0] == 0x01 ? 30 : r[0] == 0x11 ? 32 : 0;
                            if (at == 0 || r.Length <= at || (r[0] == 0x01 && bt)) continue;
                            int level = r[at] & 0x0F;
                            bool cable = (r[at] & 0x10) != 0;
                            if (c.Pid == 0x0BA0 && r[at] == 0) { empty = true; break; }   // wireless adapter, no pad
                            pct = cable ? (level >= 11 ? 100 : Util.Clamp100(level * 10)) : Util.Clamp100(level * 10 + 5);
                            charging = cable && level < 11;
                            found = true;
                        }
                        else
                        {
                            int at = r[0] == 0x01 ? 53 : r[0] == 0x31 ? 54 : 0;
                            if (at == 0 || r.Length <= at || (r[0] == 0x01 && bt)) continue;
                            int level = r[at] & 0x0F, state = r[at] >> 4;
                            pct = Util.Clamp100(level * 10 + 5);
                            charging = state == 0x1;
                            if (state == 0x2) { pct = 100; charging = true; }
                            found = true;
                        }
                    }
                    if (!found || empty) continue;
                    uint h = 2166136261u;
                    foreach (char ch in c.Path.ToLowerInvariant()) { h ^= ch; h *= 16777619u; }
                    ctx.Add(new DeviceStatus
                    {
                        Key = "ps:" + Util.Hex4(c.Pid) + ":" + h.ToString("X8"),
                        Name = IsDs4(c.Pid) ? "DualShock 4" : c.Pid == 0x0DF2 ? "DualSense Edge" : "DualSense",
                        Kind = DeviceKind.Gamepad, Percent = pct, Charging = charging
                    }, c.Vid, c.Pid);
                }
            }
        }
    }

    public static class Xbox
    {
        static bool wgiTried;

        // Microsoft, and GameSir in Xbox mode, report a real battery through Windows.Gaming.Input.
        static bool WgiVendor(ushort vid) { return vid == 0x045E || vid == 0x3537; }

        static int PollWgi(PollContext ctx)
        {
            var list = RawGameController.RawGameControllers;
            if (!wgiTried)
            {
                wgiTried = true;
                Thread.Sleep(300);   // the list fills in asynchronously after first use
                list = RawGameController.RawGameControllers;
            }
            int added = 0;
            for (int i = 0; i < list.Count; i++)
            {
                RawGameController raw = list[i];
                ushort vid = raw.HardwareVendorId, pid = raw.HardwareProductId;
                if (ctx.IsClaimed(vid, pid) || !WgiVendor(vid)) continue;
                var report = raw.TryGetBatteryReport();
                if (report == null) continue;
                int? rem = report.RemainingCapacityInMilliwattHours, full = report.FullChargeCapacityInMilliwattHours;
                if (!rem.HasValue || !full.HasValue || full.Value <= 0 ||
                    report.Status == Windows.System.Power.BatteryStatus.NotPresent) continue;
                string name = "Xbox controller";
                try { if (!string.IsNullOrEmpty(raw.DisplayName)) name = raw.DisplayName; } catch (Exception) { }
                if (vid == 0x3537) name = "GameSir controller";
                ctx.Add(new DeviceStatus
                {
                    Key = "xbox:" + Util.Hex4(pid) + ":" + i, Name = name, Kind = DeviceKind.Gamepad,
                    Percent = Util.Clamp100(rem.Value * 100 / full.Value),
                    Charging = report.Status == Windows.System.Power.BatteryStatus.Charging
                }, vid, pid);
                added++;
            }
            return added;
        }

        [StructLayout(LayoutKind.Sequential)] struct BatteryInfo { public byte Type, Level; }
        // XINPUT_CAPABILITIES (20 bytes) followed by the pad's USB vendor / product id.
        [StructLayout(LayoutKind.Explicit, Size = 32)]
        struct CapsEx { [FieldOffset(20)] public ushort Vid; [FieldOffset(22)] public ushort Pid; }

        [DllImport("xinput1_4.dll")] static extern int XInputGetState(int user, byte[] state);
        [DllImport("xinput1_4.dll")] static extern int XInputGetBatteryInformation(int user, byte devType, out BatteryInfo bi);
        [DllImport("xinput1_4.dll", EntryPoint = "#108")] static extern int XInputGetCapabilitiesEx(int one, int user, int flags, out CapsEx caps);

        static void PollXInput(PollContext ctx)
        {
            for (int user = 0; user < 4; user++)
            {
                // The Xbox Wireless adapter answers for empty slots too, so only look at connected pads.
                if (XInputGetState(user, new byte[16]) != 0) continue;
                try
                {
                    CapsEx cx;
                    if (XInputGetCapabilitiesEx(1, user, 0, out cx) == 0 && cx.Vid != 0 && ctx.IsClaimed(cx.Vid, cx.Pid)) continue;
                }
                catch (EntryPointNotFoundException) { }
                BatteryInfo bi;
                if (XInputGetBatteryInformation(user, 0, out bi) != 0 || bi.Type == 0 || bi.Type == 1 || bi.Type == 0xFF) continue;
                int[] pct = { 5, 25, 60, 100 };
                string[] text = { "boş", "düşük", "orta", "dolu" };
                int lvl = Math.Min(3, (int)bi.Level);
                ctx.Results.Add(new PollResult
                {
                    State = LinkState.Ok, Key = "xinput:" + user, Name = "Xbox controller " + (user + 1), Kind = DeviceKind.Gamepad,
                    Status = new DeviceStatus
                    {
                        Key = "xinput:" + user, Name = "Xbox controller " + (user + 1), Kind = DeviceKind.Gamepad,
                        Percent = pct[lvl], Detail = "Seviye: " + text[lvl] + " (XInput yalnızca 4 kademe verir)"
                    }
                });
            }
        }

        public static void Poll(PollContext ctx)
        {
            int precise = 0;
            try { precise = PollWgi(ctx); }
            catch (Exception e) { ctx.Log("Windows.Gaming.Input: " + e.Message); }
            if (precise == 0)
            {
                try { PollXInput(ctx); }
                catch (DllNotFoundException) { }
            }
        }
    }
}
