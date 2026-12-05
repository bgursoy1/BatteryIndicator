// AirPods battery from Apple's BLE "proximity pairing" broadcast (the one iPhones use for their popup).
// Manufacturer data, company 0x004C, TLV type 07 length 19:
//   [2] 01 = paired mode   [3..4] model (LE, e.g. 0x2014 AirPods Pro 2)   [5] bit 5 = left bud is broadcasting
//   [6] low nibble = broadcasting bud, high nibble = other bud (0-10 = x10 %, 15 = unknown)
//   [7] high nibble: bit0 broadcasting bud charging, bit1 other bud charging, bit2 case charging; low nibble = case level
// Layout documented by OpenPods / AirPodsDesktop / librepods.
// Only shown while the AirPods are connected to this PC over Bluetooth; nearby AirPods of other people
// broadcast the same message, so the model must match the paired device and the strongest signal wins.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Storage.Streams;

namespace WirelessBattery
{
    public static class AirPods
    {
        public class Paired { public string Name; public ushort Model; public bool Connected; }

        class Advert
        {
            public ushort Model;
            public int Left = -1, Right = -1, Case = -1;
            public bool LeftChg, RightChg, CaseChg;
            public short Rssi;
            public DateTime Time;
            public Advert Copy() { return (Advert)MemberwiseClone(); }
        }

        static readonly object Lock = new object();
        static readonly Dictionary<ulong, Advert> Adverts = new Dictionary<ulong, Advert>();
        static BluetoothLEAdvertisementWatcher watcher;

        public static void Start()
        {
            try
            {
                if (watcher == null)
                {
                    watcher = new BluetoothLEAdvertisementWatcher();
                    watcher.ScanningMode = BluetoothLEScanningMode.Passive;
                    watcher.Received += OnReceived;
                }
                if (watcher.Status != BluetoothLEAdvertisementWatcherStatus.Started)
                    watcher.Start();   // also restarts after the Bluetooth radio was switched off and on
            }
            catch (Exception) { /* no Bluetooth radio: nothing to show */ }
        }

        public static void Stop()
        {
            try { if (watcher != null) watcher.Stop(); } catch (Exception) { }
        }

        static int Level(int nibble) { return nibble <= 10 ? nibble * 10 : -1; }

        static void OnReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
        {
            foreach (BluetoothLEManufacturerData md in args.Advertisement.GetManufacturerDataByCompanyId(0x004C))
            {
                var b = new byte[md.Data.Length];
                using (DataReader reader = DataReader.FromBuffer(md.Data)) reader.ReadBytes(b);
                for (int i = 0; i + 1 < b.Length; )   // walk the Apple TLV list
                {
                    int type = b[i], len = b[i + 1];
                    if (i + 2 + len > b.Length) break;
                    if (type == 0x07 && len == 0x19 && b[i + 2] == 0x01)
                    {
                        Advert a = Parse(b, i);
                        if (a != null)
                        {
                            a.Rssi = args.RawSignalStrengthInDBm;
                            a.Time = DateTime.UtcNow;
                            lock (Lock)
                            {
                                Adverts[args.BluetoothAddress] = a;
                                foreach (ulong old in Adverts.Where(kv => (a.Time - kv.Value.Time).TotalMinutes > 5).Select(kv => kv.Key).ToList())
                                    Adverts.Remove(old);   // addresses rotate
                            }
                        }
                    }
                    i += 2 + len;
                }
            }
        }

        static Advert Parse(byte[] b, int o)
        {
            var a = new Advert { Model = (ushort)(b[o + 3] | b[o + 4] << 8) };
            if ((a.Model & 0xFF00) != 0x2000) return null;
            bool leftBroadcasts = (b[o + 5] & 0x20) != 0;
            int cur = b[o + 6] & 0x0F, other = b[o + 6] >> 4, chg = b[o + 7] >> 4;
            a.Left = Level(leftBroadcasts ? cur : other);
            a.Right = Level(leftBroadcasts ? other : cur);
            a.LeftChg = a.Left >= 0 && (chg & (leftBroadcasts ? 1 : 2)) != 0;
            a.RightChg = a.Right >= 0 && (chg & (leftBroadcasts ? 2 : 1)) != 0;
            a.Case = Level(b[o + 7] & 0x0F);
            a.CaseChg = a.Case >= 0 && (chg & 4) != 0;
            return (a.Left >= 0 || a.Right >= 0 || a.Case >= 0) ? a : null;
        }

        // One entry per connected pair of AirPods that has broadcast recently.
        public static List<DeviceStatus> Poll(Action<string> log)
        {
            var result = new List<DeviceStatus>();
            foreach (Paired p in PairedDevices().Where(p => p.Connected))
            {
                Advert best = null;
                lock (Lock)
                {
                    var now = DateTime.UtcNow;
                    var recent = Adverts.Values.Where(a => (p.Model == 0 || a.Model == p.Model) && (now - a.Time).TotalSeconds < 120 && a.Rssi >= -90).ToList();
                    best = recent.OrderByDescending(a => a.Rssi).FirstOrDefault();
                    if (best != null)
                    {
                        // With one bud in the ear and the other in the case, each bud broadcasts on its own: merge them.
                        best = Clone(best);
                        foreach (Advert a in recent.Where(a => Math.Abs((a.Time - best.Time).TotalSeconds) < 15))
                        {
                            if (best.Left < 0 && a.Left >= 0) { best.Left = a.Left; best.LeftChg = a.LeftChg; }
                            if (best.Right < 0 && a.Right >= 0) { best.Right = a.Right; best.RightChg = a.RightChg; }
                            if (best.Case < 0 && a.Case >= 0) { best.Case = a.Case; best.CaseChg = a.CaseChg; }
                        }
                    }
                }
                if (best == null) { log("AirPods: " + p.Name + " connected but no broadcast seen yet"); continue; }
                var s = new DeviceStatus { Key = "airpods-" + p.Name, Name = p.Name, Kind = DeviceKind.Earbuds };
                // The number shown is the lower bud in use (not charging); if both charge, the lower charging one.
                var inUse = new List<int>();
                if (best.Left >= 0 && !best.LeftChg) inUse.Add(best.Left);
                if (best.Right >= 0 && !best.RightChg) inUse.Add(best.Right);
                if (inUse.Count > 0) s.Percent = inUse.Min();
                else
                {
                    var buds = new[] { best.Left, best.Right }.Where(v => v >= 0).ToList();
                    s.Percent = buds.Count > 0 ? buds.Min() : best.Case;
                    s.Charging = true;
                }
                s.Detail = string.Format("Sol {0}  Sağ {1}  Kutu {2}",
                    Pct(best.Left, best.LeftChg), Pct(best.Right, best.RightChg), Pct(best.Case, best.CaseChg));
                result.Add(s);
            }
            return result;
        }

        static Advert Clone(Advert a) { return a.Copy(); }

        static string Pct(int v, bool chg) { return v < 0 ? "?" : v + "%" + (chg ? "⚡" : ""); }

        // ---- paired Apple audio devices, from the Bluetooth device nodes ----

        public static List<Paired> PairedDevices()
        {
            var byContainer = new Dictionary<Guid, Paired>();
            var apple = new HashSet<Guid>();
            IntPtr set = SetupDiGetClassDevs(IntPtr.Zero, "BTHENUM", IntPtr.Zero, DIGCF_ALLCLASSES | DIGCF_PRESENT);
            if (set == new IntPtr(-1)) return new List<Paired>();
            try
            {
                var dd = new SP_DEVINFO_DATA();
                dd.cbSize = Marshal.SizeOf(dd);
                for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref dd); i++)
                {
                    var sb = new StringBuilder(512);
                    if (!SetupDiGetDeviceInstanceId(set, ref dd, sb, sb.Capacity, IntPtr.Zero)) continue;
                    string inst = sb.ToString().ToUpperInvariant();
                    byte[] cid = GetProp(set, ref dd, ContainerIdKey);
                    if (cid == null || cid.Length < 16) continue;
                    var container = new Guid(cid.Take(16).ToArray());
                    Paired p;
                    if (!byContainer.TryGetValue(container, out p)) byContainer[container] = p = new Paired();
                    int v = inst.IndexOf("_VID&0001004C", StringComparison.Ordinal);
                    if (v >= 0)
                    {
                        apple.Add(container);
                        int pi = inst.IndexOf("_PID&", v, StringComparison.Ordinal);
                        if (pi >= 0 && inst.Length >= pi + 9)
                        {
                            ushort model;
                            if (ushort.TryParse(inst.Substring(pi + 5, 4), System.Globalization.NumberStyles.HexNumber, null, out model)) p.Model = model;
                        }
                    }
                    if (inst.StartsWith(@"BTHENUM\DEV_"))
                    {
                        byte[] name = GetProp(set, ref dd, FriendlyNameKey);
                        if (name != null) p.Name = Encoding.Unicode.GetString(name).TrimEnd('\0');
                        byte[] conn = GetProp(set, ref dd, IsConnectedKey);
                        p.Connected = conn != null && conn.Length >= 1 && conn[0] != 0;
                    }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }

            var list = new List<Paired>();
            foreach (var kv in byContainer)
            {
                Paired p = kv.Value;
                if (string.IsNullOrEmpty(p.Name)) continue;
                string n = p.Name.ToUpperInvariant();
                bool appleAudio = apple.Contains(kv.Key) && (p.Model & 0xFF00) == 0x2000;
                if (appleAudio || (p.Model == 0 && (n.Contains("AIRPODS") || n.Contains("BEATS")))) list.Add(p);
            }
            return list;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        struct DEVPROPKEY { public Guid fmtid; public uint pid; }

        static readonly DEVPROPKEY ContainerIdKey = new DEVPROPKEY { fmtid = new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"), pid = 2 };
        static readonly DEVPROPKEY FriendlyNameKey = new DEVPROPKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
        static readonly DEVPROPKEY IsConnectedKey = new DEVPROPKEY { fmtid = new Guid("83da6326-97a6-4088-9453-a1923f573b29"), pid = 15 };

        const uint DIGCF_PRESENT = 0x02, DIGCF_ALLCLASSES = 0x04;

        static byte[] GetProp(IntPtr set, ref SP_DEVINFO_DATA dd, DEVPROPKEY key)
        {
            uint type, size;
            var buf = new byte[512];
            if (!SetupDiGetDeviceProperty(set, ref dd, ref key, out type, buf, (uint)buf.Length, out size, 0)) return null;
            return buf.Take((int)size).ToArray();
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SetupDiGetClassDevs(IntPtr classGuid, string enumerator, IntPtr parent, uint flags);
        [DllImport("setupapi.dll")]
        static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SP_DEVINFO_DATA dd);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
        static extern bool SetupDiGetDeviceInstanceId(IntPtr set, ref SP_DEVINFO_DATA dd, StringBuilder id, int size, IntPtr needed);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetDevicePropertyW")]
        static extern bool SetupDiGetDeviceProperty(IntPtr set, ref SP_DEVINFO_DATA dd, ref DEVPROPKEY key, out uint type, byte[] buf, uint size, out uint required, uint flags);
        [DllImport("setupapi.dll")]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    }
}
