// Razer wireless mice, keyboards and dongles (VID 1532), 90-byte feature report (report id 0):
//   [0] status  [1] transaction id  [2..3] remaining packets  [4] protocol  [5] data size
//   [6] command class  [7] command id  [8..87] arguments  [88] crc (xor of 2..87)  [89] reserved
// Battery: class 07 id 80 -> args[1] = 0..255. Charging: class 07 id 84 -> args[1] = 1.
// Reply status: 01 busy, 02 ok, 03 failed, 04 timeout (device off), 05 not supported.
// Protocol reference: github.com/openrazer/openrazer. Ported from krisgfx9/Wireless-Device-Battery-Monitor (GPL-3.0).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace WirelessBattery
{
    public static class Razer
    {
        const ushort Vid = 0x1532;
        enum Rz { Ok, Offline, Unsupported, NoReply }

        // Devices that answered before, so one that sleeps behind its receiver stays dimmed.
        static readonly Dictionary<ushort, DeviceStatus> seen = new Dictionary<ushort, DeviceStatus>();

        static byte KeyboardTid(ushort pid)
        {
            switch (pid)
            {
                case 0x025C: case 0x0271: case 0x0290: case 0x0296:
                case 0x02BA: case 0x02C9: case 0x02D2: case 0x02D5: return 0x9F;
                case 0x0258: case 0x0292: case 0x0298: case 0x02B9:
                case 0x02CD: case 0x02D4: case 0x02D7: return 0x1F;
                case 0x025A: return 0x3F;
                default: return 0;
            }
        }

        // Exact keyboard / mouse ids from OpenRazer (razerkbd_driver.h, razermouse_driver.h).
        static readonly ushort[] KeyboardPids = {
            0x010D, 0x010E, 0x010F, 0x0111, 0x0113, 0x0118, 0x011A, 0x011B, 0x011C, 0x0201, 0x0202, 0x0203, 0x0204, 0x0205,
            0x0207, 0x0208, 0x0209, 0x020F, 0x0210, 0x0211, 0x0214, 0x0216, 0x0217, 0x021A, 0x021E, 0x021F, 0x0220, 0x0221,
            0x0224, 0x0225, 0x0226, 0x0227, 0x0228, 0x022A, 0x022B, 0x022C, 0x022D, 0x022F, 0x0232, 0x0233, 0x0234, 0x0235,
            0x0237, 0x0239, 0x023A, 0x023B, 0x023F, 0x0240, 0x0241, 0x0243, 0x0244, 0x0245, 0x0246, 0x024A, 0x024B, 0x024C,
            0x024D, 0x024E, 0x0252, 0x0253, 0x0255, 0x0256, 0x0257, 0x0258, 0x0259, 0x025A, 0x025C, 0x025D, 0x025E, 0x0266,
            0x0268, 0x0269, 0x026A, 0x026B, 0x026C, 0x026D, 0x026E, 0x026F, 0x0270, 0x0271, 0x0276, 0x0279, 0x027A, 0x0282,
            0x0287, 0x028A, 0x028B, 0x028C, 0x028D, 0x028F, 0x0290, 0x0292, 0x0293, 0x0294, 0x0295, 0x0296, 0x0298, 0x029D,
            0x029E, 0x029F, 0x02A0, 0x02A1, 0x02A2, 0x02A3, 0x02A5, 0x02A6, 0x02A7, 0x02B0, 0x02B6, 0x02B8, 0x02B9, 0x02BA,
            0x02C5, 0x02C6, 0x02C7, 0x02C9, 0x02CD, 0x02CF, 0x02D2, 0x02D4, 0x02D5, 0x02D7, 0x02E0, 0x02E1, 0x02EA, 0x0A24 };
        static readonly ushort[] MousePids = {
            0x0013, 0x0015, 0x0016, 0x001F, 0x0020, 0x0024, 0x0025, 0x0029, 0x002E, 0x002F, 0x0032, 0x0034, 0x0036, 0x0037,
            0x0038, 0x0039, 0x003E, 0x003F, 0x0040, 0x0041, 0x0042, 0x0043, 0x0044, 0x0045, 0x0046, 0x0048, 0x004C, 0x004F,
            0x0050, 0x0053, 0x0054, 0x0059, 0x005A, 0x005B, 0x005C, 0x005E, 0x005F, 0x0060, 0x0062, 0x0064, 0x0065, 0x0067,
            0x006A, 0x006B, 0x006C, 0x006E, 0x006F, 0x0070, 0x0071, 0x0072, 0x0073, 0x0077, 0x0078, 0x007A, 0x007B, 0x007C,
            0x007D, 0x0080, 0x0083, 0x0084, 0x0085, 0x0086, 0x0088, 0x008A, 0x008C, 0x008D, 0x008F, 0x0090, 0x0091, 0x0094,
            0x0095, 0x0096, 0x0098, 0x0099, 0x009A, 0x009C, 0x009E, 0x009F, 0x00A1, 0x00A3, 0x00A5, 0x00A6, 0x00A7, 0x00A8,
            0x00AA, 0x00AB, 0x00AF, 0x00B0, 0x00B2, 0x00B3, 0x00B4, 0x00B6, 0x00B7, 0x00B8, 0x00B9, 0x00BE, 0x00BF, 0x00C0,
            0x00C1, 0x00C2, 0x00C3, 0x00C4, 0x00C5, 0x00C7, 0x00C8, 0x00CB, 0x00CC, 0x00CD, 0x00D0, 0x00D1, 0x00D3, 0x00D4,
            0x00D6, 0x00D7, 0x00DA, 0x00DB, 0x00DE, 0x00DF, 0x00E0, 0x00E5, 0x00E6 };

        static Rz Command(HidDevice d, byte tid, byte cls, byte id, byte size, out byte[] args)
        {
            args = null;
            var rep = new byte[91];   // [0] = report id 0, then the 90-byte report
            rep[2] = tid; rep[6] = size; rep[7] = cls; rep[8] = id;
            byte crc = 0;
            for (int i = 3; i < 89; i++) crc ^= rep[i];
            rep[89] = crc;
            bool send = true;
            Rz res = Rz.NoReply;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                if (send && !d.SetFeature(rep)) return Rz.NoReply;
                Thread.Sleep(KeyboardTid(d.Info.Pid) != 0 ? 5 : attempt == 0 ? 15 : 40);
                send = true;
                res = Rz.NoReply;
                byte[] resp = d.GetFeature(0);
                if (resp == null || resp.Length < 91) continue;
                byte rc = 0;
                for (int i = 3; i < 89; i++) rc ^= resp[i];
                // Synapse shares this mailbox: a reply to something else needs a fresh request.
                if (resp[2] != tid || resp[3] != 0 || resp[4] != 0 || resp[5] != 0 || resp[6] != size ||
                    resp[7] != cls || resp[8] != id || resp[89] != rc) continue;
                if (resp[1] == 0x01) { send = false; continue; }   // busy
                if (resp[1] == 0x02) { args = resp.Skip(9).Take(80).ToArray(); return Rz.Ok; }
                if (resp[1] == 0x04) { res = Rz.Offline; continue; }
                if (resp[1] == 0x05 || resp[1] == 0x03) return Rz.Unsupported;
            }
            return res;
        }

        static DeviceKind KindOf(PollContext ctx, ushort pid, string name)
        {
            if (KeyboardPids.Contains(pid)) return DeviceKind.Keyboard;
            if (MousePids.Contains(pid)) return DeviceKind.Mouse;
            return Util.Guess(ctx.All, Vid, pid, name);
        }

        public static void Poll(PollContext ctx)
        {
            foreach (ushort pid in ctx.Products(Vid))
            {
                foreach (HidInfo c in ctx.Find(Vid, pid, c => c.FeatLen == 91))
                {
                    using (HidDevice d = HidDevice.Open(c, true))
                    {
                        if (d == null) continue;
                        byte kt = KeyboardTid(pid);
                        byte[] tids = kt != 0 ? new[] { kt } : new byte[] { 0x1F, 0x3F, 0xFF, 0x08, 0x9F };
                        byte[] args = null;
                        byte tid = 0;
                        Rz res = Rz.NoReply;
                        bool sawOffline = false;
                        foreach (byte t in tids)
                        {
                            Rz r = Command(d, t, 0x07, 0x80, 0x02, out args);
                            if (r == Rz.Ok) { res = r; tid = t; break; }
                            sawOffline |= r == Rz.Offline;   // may also mean "wrong transaction id"
                        }
                        if (res != Rz.Ok && sawOffline) res = Rz.Offline;
                        if (res != Rz.Ok && res != Rz.Offline) continue;

                        // The Viper V2 Pro changes id between cable (00A5) and receiver (00A6): one entry.
                        ushort keyPid = pid == 0x00A5 ? (ushort)0x00A6 : pid;
                        if (res == Rz.Offline)
                        {
                            DeviceStatus was;
                            bool known;
                            lock (seen) known = seen.TryGetValue(keyPid, out was);
                            if (known) ctx.AddAsleep(was.Key, was.Name, was.Kind, Vid, pid);
                            else ctx.Claim(Vid, pid);
                            break;
                        }
                        string name = Util.CleanName(c.Product, "Razer device");
                        var s = new DeviceStatus
                        {
                            Key = "razer:" + Util.Hex4(keyPid), Name = name, Kind = KindOf(ctx, pid, name),
                            Percent = Util.Clamp100((args[1] * 100 + 127) / 255)
                        };
                        byte[] ch;
                        if (Command(d, tid, 0x07, 0x84, 0x02, out ch) == Rz.Ok) s.Charging = ch[1] == 1;
                        lock (seen) seen[keyPid] = s;
                        ctx.Add(s, Vid, pid);
                        break;
                    }
                }
            }
        }
    }
}
