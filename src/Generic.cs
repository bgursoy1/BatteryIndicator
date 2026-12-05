// Fallbacks that work for any vendor:
//  * HID devices exposing a standard battery usage (Generic Device Controls "Battery Strength" 06:20,
//    Battery System "Absolute State Of Charge" 85:65) in a feature or input report.
//  * Bluetooth devices: Windows keeps the level it reads over HFP (classic) or the GATT Battery Service
//    (LE) in a device property, the same value Settings > Bluetooth & devices shows.
// Ported from krisgfx9/Wireless-Device-Battery-Monitor (GPL-3.0).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WirelessBattery
{
    public static class GenericHid
    {
        const int HIDP_STATUS_SUCCESS = 0x00110000;
        const int ValueCapsSize = 72;   // HIDP_VALUE_CAPS

        public static void Poll(PollContext ctx)
        {
            // Drawing tablets are never read: polling one for a battery report flipped a tablet's Y axis.
            var digitizers = new HashSet<uint>(ctx.All.Where(c => c.UsagePage == 0x0D).Select(c => ((uint)c.Vid << 16) | c.Pid));
            var done = new HashSet<uint>();
            foreach (HidInfo c in ctx.All)
            {
                uint id = ((uint)c.Vid << 16) | c.Pid;
                if (ctx.IsClaimed(c.Vid, c.Pid) || done.Contains(id) || digitizers.Contains(id)) continue;
                if (c.UsagePage == 0x84 || c.UsagePage == 0x85) continue;   // UPS / power supplies
                if (c.FeatureValueCaps == 0 && c.InputValueCaps == 0) continue;
                int pct = Read(c);
                if (pct < 0) continue;
                done.Add(id);
                string name = Util.CleanName(c.Product, "Kablosuz cihaz");
                ctx.Add(new DeviceStatus
                {
                    Key = "hid:" + Util.Hex4(c.Vid) + ":" + Util.Hex4(c.Pid), Name = name,
                    Kind = Util.Guess(ctx.All, c.Vid, c.Pid, name), Percent = pct
                }, c.Vid, c.Pid);
            }
        }

        static int Read(HidInfo c)
        {
            using (SafeFileHandle h = Native.CreateFile(c.Path, 0, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return -1;
                IntPtr pp;
                if (!Native.HidD_GetPreparsedData(h, out pp)) return -1;
                try
                {
                    foreach (int type in new[] { 2, 0 })   // HidP_Feature, HidP_Input
                    {
                        int n = type == 2 ? c.FeatureValueCaps : c.InputValueCaps;
                        int len = type == 2 ? c.FeatLen : c.InLen;
                        if (n == 0 || len == 0) continue;
                        IntPtr caps = Marshal.AllocHGlobal(n * ValueCapsSize);
                        try
                        {
                            ushort count = (ushort)n;
                            if (HidP_GetValueCaps(type, caps, ref count, pp) != HIDP_STATUS_SUCCESS) continue;
                            for (int i = 0; i < count; i++)
                            {
                                IntPtr v = new IntPtr(caps.ToInt64() + i * ValueCapsSize);
                                ushort page = (ushort)Marshal.ReadInt16(v, 0);
                                byte reportId = Marshal.ReadByte(v, 2);
                                ushort link = (ushort)Marshal.ReadInt16(v, 6);
                                int min = Marshal.ReadInt32(v, 40), max = Marshal.ReadInt32(v, 44);
                                ushort usage = (ushort)Marshal.ReadInt16(v, 56);   // Range.UsageMin or NotRange.Usage
                                if (!((page == 0x06 && usage == 0x20) || (page == 0x85 && usage == 0x65))) continue;
                                var buf = new byte[len];
                                buf[0] = reportId;
                                bool got = type == 2 ? HidD_GetFeature(h, buf, len) : HidD_GetInputReport(h, buf, len);
                                if (!got) continue;
                                uint val;
                                if (HidP_GetUsageValue(type, page, link, usage, out val, pp, buf, (uint)len) != HIDP_STATUS_SUCCESS) continue;
                                // Apple devices report a plain percentage while declaring 0-255 (Linux: HID_BATTERY_QUIRK_PERCENT).
                                if (c.Vid == 0x05AC && val <= 100) return (int)val;
                                if (max > min) return Util.Clamp100((int)(((long)val - min) * 100 / (max - min)));
                                if (val <= 100) return (int)val;
                            }
                        }
                        finally { Marshal.FreeHGlobal(caps); }
                    }
                }
                finally { Native.HidD_FreePreparsedData(pp); }
            }
            return -1;
        }

        [DllImport("hid.dll")] static extern int HidP_GetValueCaps(int type, IntPtr caps, ref ushort len, IntPtr pp);
        [DllImport("hid.dll")] static extern int HidP_GetUsageValue(int type, ushort page, ushort link, ushort usage, out uint value, IntPtr pp, byte[] report, uint len);
        [DllImport("hid.dll")] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll")] static extern bool HidD_GetInputReport(SafeFileHandle h, byte[] buf, int len);
    }

    public static class Bluetooth
    {
        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        struct DEVPROPKEY { public Guid fmtid; public uint pid; public DEVPROPKEY(string g, uint p) { fmtid = new Guid(g); pid = p; } }

        static readonly DEVPROPKEY BatteryKey = new DEVPROPKEY("104ea319-6ee2-4701-bd47-8ddbf425bbe5", 2);
        static readonly DEVPROPKEY IsConnectedKey = new DEVPROPKEY("83da6326-97a6-4088-9453-a1923f573b29", 15);
        static readonly DEVPROPKEY ClassOfDeviceKey = new DEVPROPKEY("2bd67d8b-8beb-48d5-87e0-6cda3428040a", 10);
        static readonly DEVPROPKEY ContainerIdKey = new DEVPROPKEY("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c", 2);
        static readonly DEVPROPKEY FriendlyNameKey = new DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 14);
        static readonly DEVPROPKEY DeviceDescKey = new DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 2);
        static readonly DEVPROPKEY CategoryKey = new DEVPROPKEY("78c34fc8-104a-4aca-9ea4-524d52996e57", 90);

        const uint DIGCF_PRESENT = 0x02, DIGCF_ALLCLASSES = 0x04;
        const uint DEVPROP_TYPE_BYTE = 0x03, DEVPROP_TYPE_UINT32 = 0x07, DEVPROP_TYPE_GUID = 0x0D, DEVPROP_TYPE_BOOLEAN = 0x11;
        const uint DEVPROP_TYPE_STRING = 0x12, DEVPROP_TYPE_STRING_LIST = 0x2012;
        const uint DN_HAS_PROBLEM = 0x400;

        class Found { public int Pct; public string Name; public bool Connected; }

        static byte[] Prop(IntPtr set, ref SP_DEVINFO_DATA dd, DEVPROPKEY key, out uint type)
        {
            var buf = new byte[512];
            uint req;
            if (!SetupDiGetDeviceProperty(set, ref dd, ref key, out type, buf, (uint)buf.Length, out req, 0)) return null;
            return buf.Take((int)req).ToArray();
        }

        static string StrProp(IntPtr set, ref SP_DEVINFO_DATA dd, DEVPROPKEY key)
        {
            uint t;
            byte[] b = Prop(set, ref dd, key, out t);
            if (b == null || (t != DEVPROP_TYPE_STRING && t != DEVPROP_TYPE_STRING_LIST)) return "";
            string s = System.Text.Encoding.Unicode.GetString(b);
            int z = s.IndexOf('\0');
            return z >= 0 ? s.Substring(0, z) : s;
        }

        static string ContainerOf(IntPtr set, ref SP_DEVINFO_DATA dd)
        {
            uint t;
            byte[] b = Prop(set, ref dd, ContainerIdKey, out t);
            return b != null && t == DEVPROP_TYPE_GUID && b.Length >= 16 ? new Guid(b.Take(16).ToArray()).ToString("B") : null;
        }

        // Container id of the physical device behind a HID path (cached: paths do not change while plugged in).
        static readonly Dictionary<string, string> hidContainers = new Dictionary<string, string>();
        public static string HidContainer(string path)
        {
            string cached;
            lock (hidContainers) if (hidContainers.TryGetValue(path, out cached)) return cached;
            string result = "";
            IntPtr set = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
            if (set != new IntPtr(-1))
            {
                try
                {
                    var ifd = new SP_DEVICE_INTERFACE_DATA();
                    ifd.cbSize = Marshal.SizeOf(ifd);
                    var dd = new SP_DEVINFO_DATA();
                    dd.cbSize = Marshal.SizeOf(dd);
                    uint needed;
                    if (SetupDiOpenDeviceInterface(set, path, 0, ref ifd))
                    {
                        SetupDiGetDeviceInterfaceDetail(set, ref ifd, IntPtr.Zero, 0, out needed, ref dd);
                        if (dd.DevInst != 0) result = ContainerOf(set, ref dd) ?? "";
                    }
                }
                finally { SetupDiDestroyDeviceInfoList(set); }
            }
            lock (hidContainers) hidContainers[path] = result;
            return result;
        }

        static DeviceKind KindFromClassOfDevice(uint cod)
        {
            uint major = (cod >> 8) & 0x1F, minor = (cod >> 2) & 0x3F;
            if (major == 0x02) return DeviceKind.Phone;
            if (major == 0x04) return DeviceKind.Headset;
            if (major == 0x05)
            {
                if ((minor & 0x0F) == 0x01 || (minor & 0x0F) == 0x02) return DeviceKind.Gamepad;
                if ((minor >> 4) == 1) return DeviceKind.Keyboard;
                if ((minor >> 4) == 2) return DeviceKind.Mouse;
            }
            return DeviceKind.Other;
        }

        static DeviceKind KindFromCategory(string c)
        {
            if (c.StartsWith("Communication.Phone")) return DeviceKind.Phone;
            if (c == "Input.Keyboard") return DeviceKind.Keyboard;
            if (c == "Input.Mouse") return DeviceKind.Mouse;
            if (c == "Input.Gaming") return DeviceKind.Gamepad;
            if (c.StartsWith("Communication.Headset") || c == "Audio.Headphones") return DeviceKind.Headset;
            return DeviceKind.Other;
        }

        static string StripServiceSuffix(string n)
        {
            foreach (string suf in new[] { " Hands-Free AG", " Hands-Free", " Avrcp Transport", " Stereo", " Audio Gateway" })
                if (n.Length > suf.Length && n.EndsWith(suf)) return n.Substring(0, n.Length - suf.Length);
            return n;
        }

        // `earlier`: devices already shown by other readers (AirPods), skipped here by name.
        public static void Poll(PollContext ctx, IEnumerable<DeviceStatus> earlier)
        {
            var names = new Dictionary<string, string>();
            var cods = new Dictionary<string, uint>();
            var cats = new Dictionary<string, string>();
            var conns = new Dictionary<string, bool>();
            var battery = new Dictionary<string, Found>();

            IntPtr set = SetupDiGetClassDevs(IntPtr.Zero, null, IntPtr.Zero, DIGCF_ALLCLASSES | DIGCF_PRESENT);
            if (set == new IntPtr(-1)) return;
            try
            {
                var dd = new SP_DEVINFO_DATA();
                dd.cbSize = Marshal.SizeOf(dd);
                var inst = new System.Text.StringBuilder(512);
                for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref dd); i++)
                {
                    uint req;
                    if (!SetupDiGetDeviceInstanceId(set, ref dd, inst, inst.Capacity, out req)) continue;
                    string id = inst.ToString();
                    if (!id.StartsWith(@"BTHENUM\") && !id.StartsWith(@"BTHLE\") && !id.StartsWith(@"BTHLEDEVICE\")) continue;
                    string cid = ContainerOf(set, ref dd) ?? id;
                    string name = StrProp(set, ref dd, FriendlyNameKey);
                    if (name.Length == 0) name = StrProp(set, ref dd, DeviceDescKey);
                    uint t;
                    byte[] b;
                    if (id.StartsWith(@"BTHENUM\DEV_") || id.StartsWith(@"BTHLE\DEV_"))   // the main node of the device
                    {
                        names[cid] = name;
                        b = Prop(set, ref dd, ClassOfDeviceKey, out t);
                        if (b != null && t == DEVPROP_TYPE_UINT32 && b.Length >= 4) cods[cid] = BitConverter.ToUInt32(b, 0);
                        string cat = StrProp(set, ref dd, CategoryKey);
                        if (cat.Length > 0) cats[cid] = cat;
                        b = Prop(set, ref dd, IsConnectedKey, out t);
                        if (b != null && t == DEVPROP_TYPE_BOOLEAN && b.Length >= 1)
                        {
                            bool was;
                            conns.TryGetValue(cid, out was);
                            conns[cid] = was || b[0] != 0;   // classic and LE nodes can share one container
                        }
                    }
                    b = Prop(set, ref dd, BatteryKey, out t);
                    if (b == null || t != DEVPROP_TYPE_BYTE || b.Length < 1 || b[0] > 100) continue;
                    // The service node's own flag is only a fallback: headphones keep the level on the
                    // Hands-Free node, which reads disconnected while audio runs over A2DP.
                    bool conn = true;
                    byte[] cb = Prop(set, ref dd, IsConnectedKey, out t);
                    if (cb != null && t == DEVPROP_TYPE_BOOLEAN && cb.Length >= 1) conn = cb[0] != 0;
                    uint st, prob;
                    if (CM_Get_DevNode_Status(out st, out prob, dd.DevInst, 0) == 0 && (st & DN_HAS_PROBLEM) != 0) continue;
                    Found prev;
                    if (battery.TryGetValue(cid, out prev) && prev.Connected && !conn) continue;   // prefer a live node
                    battery[cid] = new Found { Pct = b[0], Name = StripServiceSuffix(name), Connected = conn };
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            if (battery.Count == 0) return;

            // Physical devices a driver above already reported over a HID interface on the same link.
            var reported = new HashSet<string>();
            var hidIds = new Dictionary<string, HidInfo>();
            foreach (HidInfo c in ctx.All)
            {
                string cont = HidContainer(c.Path);
                if (cont.Length == 0) continue;
                hidIds[cont] = c;
                if (ctx.IsClaimed(c.Vid, c.Pid)) reported.Add(cont);
            }
            var shownNames = new HashSet<string>(ctx.Results.Select(r => r.Name ?? "").Concat(earlier.Select(e => e.Name ?? "")), StringComparer.OrdinalIgnoreCase);

            foreach (var kv in battery)
            {
                string cid = kv.Key;
                Found f = kv.Value;
                if (reported.Contains(cid)) continue;
                bool connected;
                if (conns.TryGetValue(cid, out connected) ? !connected : !f.Connected) continue;
                string name;
                if (!names.TryGetValue(cid, out name) || string.IsNullOrEmpty(name)) name = f.Name;
                if (string.IsNullOrEmpty(name)) name = "Bluetooth cihazı";
                if (shownNames.Contains(name) || name.IndexOf("AirPods", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                uint cod;
                DeviceKind kind = cods.TryGetValue(cid, out cod) ? KindFromClassOfDevice(cod) : DeviceKind.Other;
                string cat;
                if (kind == DeviceKind.Other && cats.TryGetValue(cid, out cat)) kind = KindFromCategory(cat);
                HidInfo hid;
                if (hidIds.TryGetValue(cid, out hid))
                {
                    // LE devices have no class of device; their HID collections tell a mouse from a keyboard.
                    DeviceKind fromHid = Util.KindFromCollections(ctx.All, hid.Vid, hid.Pid);
                    if (kind == DeviceKind.Other || (kind == DeviceKind.Mouse && fromHid == DeviceKind.Keyboard)) kind = fromHid;
                }
                if (kind == DeviceKind.Other) kind = Util.GuessKind(name);
                string key = "bt:" + cid;
                ctx.Results.Add(new PollResult
                {
                    State = LinkState.Ok, Key = key, Name = name, Kind = kind,
                    Status = new DeviceStatus { Key = key, Name = name, Kind = kind, Percent = f.Pct, Detail = "Bluetooth (Windows'un okuduğu seviye)" }
                });
            }
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SetupDiGetClassDevs(IntPtr classGuid, string enumerator, IntPtr parent, uint flags);
        [DllImport("setupapi.dll")]
        static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr classGuid, IntPtr parent);
        [DllImport("setupapi.dll")]
        static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SP_DEVINFO_DATA dd);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
        static extern bool SetupDiGetDeviceInstanceId(IntPtr set, ref SP_DEVINFO_DATA dd, System.Text.StringBuilder id, int size, out uint required);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, EntryPoint = "SetupDiGetDevicePropertyW")]
        static extern bool SetupDiGetDeviceProperty(IntPtr set, ref SP_DEVINFO_DATA dd, ref DEVPROPKEY key, out uint type, byte[] buf, uint size, out uint required, uint flags);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
        static extern bool SetupDiOpenDeviceInterface(IntPtr set, string path, uint flags, ref SP_DEVICE_INTERFACE_DATA ifd);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
        static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA ifd, IntPtr detail, uint size, out uint needed, ref SP_DEVINFO_DATA dd);
        [DllImport("setupapi.dll")]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("cfgmgr32.dll")]
        static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);
    }
}
