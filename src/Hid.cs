// Minimal HID access through setupapi.dll / hid.dll / kernel32.dll (no extra libraries needed).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WirelessBattery
{
    // One HID top-level collection (Windows exposes each one as its own device path).
    public class HidInfo
    {
        public string Path;
        public ushort Vid, Pid;
        public ushort UsagePage, Usage;
        public int InLen, OutLen, FeatLen;   // report lengths, report-id byte included
        public int FeatureValueCaps, InputValueCaps;
        public int Iface = -1;               // USB interface number ("&mi_xx" in the path), -1 if none
        public string Product;

        public override string ToString()
        {
            return string.Format("{0:X4}:{1:X4} mi={2} page={3:X4} usage={4:X4} in={5} out={6} feat={7} \"{8}\"",
                Vid, Pid, Iface, UsagePage, Usage, InLen, OutLen, FeatLen, Product);
        }

        // The collections of one physical interface differ only in "&colNN" and the last "&NNNN" of the
        // instance part: \\?\hid#vid_046d&pid_c547&mi_02&col01#8&2a2b3c4d&0&0000#{guid}
        public string PhysicalKey
        {
            get
            {
                string p = Path.ToLowerInvariant();
                int a = p.IndexOf('#'), b = a < 0 ? -1 : p.IndexOf('#', a + 1), e = b < 0 ? -1 : p.IndexOf('#', b + 1);
                if (e < 0) return "";
                string hw = p.Substring(a + 1, b - a - 1), inst = p.Substring(b + 1, e - b - 1);
                int col = hw.IndexOf("&col", StringComparison.Ordinal);
                if (col >= 0) hw = hw.Remove(col, Math.Min(6, hw.Length - col));
                int amp = inst.LastIndexOf('&');
                if (amp >= 0) inst = inst.Substring(0, amp);
                return hw + "#" + inst;
            }
        }

        public bool IsBluetooth
        {
            get
            {
                string p = Path.ToLowerInvariant();
                return p.Contains("{00001812-") || p.Contains("{00001124-");   // HOGP / classic HID service
            }
        }
    }

    public static class Hid
    {
        public static List<HidInfo> Enumerate()
        {
            var list = new List<HidInfo>();
            Guid hidGuid;
            Native.HidD_GetHidGuid(out hidGuid);
            IntPtr set = Native.SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, Native.DIGCF_PRESENT | Native.DIGCF_DEVICEINTERFACE);
            if (set == Native.INVALID_HANDLE_VALUE) return list;
            try
            {
                var ifData = new Native.SP_DEVICE_INTERFACE_DATA();
                ifData.cbSize = Marshal.SizeOf(ifData);
                for (uint i = 0; Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref ifData); i++)
                {
                    string path = GetPath(set, ref ifData);
                    if (path == null) continue;
                    HidInfo info = Describe(path);
                    if (info != null) list.Add(info);
                }
            }
            finally { Native.SetupDiDestroyDeviceInfoList(set); }
            return list;
        }

        static string GetPath(IntPtr set, ref Native.SP_DEVICE_INTERFACE_DATA ifData)
        {
            uint needed;
            Native.SetupDiGetDeviceInterfaceDetail(set, ref ifData, IntPtr.Zero, 0, out needed, IntPtr.Zero);
            if (needed == 0) return null;
            IntPtr buf = Marshal.AllocHGlobal((int)needed);
            try
            {
                // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W: 8 on x64, 6 on x86.
                Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                if (!Native.SetupDiGetDeviceInterfaceDetail(set, ref ifData, buf, needed, out needed, IntPtr.Zero)) return null;
                return Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4));
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        static int ParseIface(string path)
        {
            string p = path.ToLowerInvariant();
            int i = p.IndexOf("&mi_", StringComparison.Ordinal);
            int v;
            if (i < 0 || i + 6 > p.Length || !int.TryParse(p.Substring(i + 4, 2), NumberStyles.HexNumber, null, out v)) return -1;
            return v;
        }

        // Opening with no access rights works even for keyboards and mice that Windows holds exclusively.
        static HidInfo Describe(string path)
        {
            using (SafeFileHandle h = Native.CreateFile(path, 0, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE,
                       IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero))
            {
                if (h.IsInvalid) return null;
                var attr = new Native.HIDD_ATTRIBUTES();
                attr.Size = Marshal.SizeOf(attr);
                if (!Native.HidD_GetAttributes(h, ref attr)) return null;
                IntPtr pre;
                if (!Native.HidD_GetPreparsedData(h, out pre)) return null;
                var caps = new Native.HIDP_CAPS();
                try { Native.HidP_GetCaps(pre, ref caps); }
                finally { Native.HidD_FreePreparsedData(pre); }
                var sb = new StringBuilder(256);
                string product = Native.HidD_GetProductString(h, sb, sb.Capacity * 2) ? sb.ToString() : "";
                return new HidInfo
                {
                    Path = path, Vid = attr.VendorID, Pid = attr.ProductID,
                    UsagePage = caps.UsagePage, Usage = caps.Usage,
                    InLen = caps.InputReportByteLength, OutLen = caps.OutputReportByteLength,
                    FeatLen = caps.FeatureReportByteLength,
                    FeatureValueCaps = caps.NumberFeatureValueCaps, InputValueCaps = caps.NumberInputValueCaps,
                    Iface = ParseIface(path), Product = product
                };
            }
        }
    }

    // An opened collection for writing output reports and reading input reports with a timeout,
    // and for feature reports.
    public sealed class HidDevice : IDisposable
    {
        readonly SafeFileHandle handle;
        readonly HidInfo info;
        readonly IntPtr ovl, evt, buf;
        const int OvlSize = 32;   // OVERLAPPED is 32 bytes on x64, 20 on x86
        const int BufSize = 1024;

        public HidInfo Info { get { return info; } }

        HidDevice(SafeFileHandle h, HidInfo info)
        {
            handle = h;
            this.info = info;
            evt = Native.CreateEvent(IntPtr.Zero, true, false, IntPtr.Zero);
            ovl = Marshal.AllocHGlobal(OvlSize);
            buf = Marshal.AllocHGlobal(BufSize);
        }

        // featureOnly: falls back to a handle without read/write rights, which still carries feature
        // reports on the mouse / keyboard collections Windows keeps for itself.
        public static HidDevice Open(HidInfo info, bool featureOnly = false)
        {
            SafeFileHandle h = Native.CreateFile(info.Path, Native.GENERIC_READ | Native.GENERIC_WRITE,
                Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (h.IsInvalid && featureOnly)
            {
                h.Dispose();
                h = Native.CreateFile(info.Path, 0, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE,
                    IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            }
            if (h.IsInvalid) { h.Dispose(); return null; }
            return new HidDevice(h, info);
        }

        void ResetOverlapped()
        {
            for (int i = 0; i < OvlSize; i += 4) Marshal.WriteInt32(ovl, i, 0);
            Native.ResetEvent(evt);
            // hEvent is the last pointer-sized field of OVERLAPPED.
            Marshal.WriteIntPtr(ovl, IntPtr.Size == 8 ? 24 : 16, evt);
        }

        // Drops input reports that arrived before our request.
        public void Flush() { Native.HidD_FlushQueue(handle); }

        // Writes an output report; `data` is padded with zeros to the collection's output length.
        public bool Write(byte[] data, int timeoutMs = 500)
        {
            int len = info.OutLen;
            if (len <= 0 || len > BufSize || data.Length > len) return false;
            var padded = new byte[len];
            Array.Copy(data, padded, data.Length);
            Marshal.Copy(padded, 0, buf, len);
            return Transfer(0, len, timeoutMs) == len;
        }

        // Reads one input report, or returns null after `timeoutMs`.
        public byte[] Read(int timeoutMs)
        {
            int len = info.InLen;
            if (len <= 0 || len > BufSize) return null;
            int got = Transfer(1, len, timeoutMs);
            if (got <= 0) return null;
            var r = new byte[got];
            Marshal.Copy(buf, r, 0, got);
            return r;
        }

        // Like Read, but drops the leading 0 of collections without numbered reports (as hidapi does),
        // so byte offsets match the protocol notes written against hidapi.
        public byte[] ReadData(int timeoutMs)
        {
            byte[] r = Read(timeoutMs);
            if (r == null || r.Length == 0 || r[0] != 0) return r;
            var s = new byte[r.Length - 1];
            Array.Copy(r, 1, s, 0, s.Length);
            return s;
        }

        // Reads feature report `id` (the reply includes the id byte), or null.
        public byte[] GetFeature(byte id, int timeoutMs = 500)
        {
            return GetReport(Native.IOCTL_HID_GET_FEATURE, info.FeatLen, id, timeoutMs);
        }

        // Asks the device for input report `id` without waiting for it to send one.
        public byte[] GetInputReport(byte id, int timeoutMs = 500)
        {
            return GetReport(Native.IOCTL_HID_GET_INPUT_REPORT, info.InLen, id, timeoutMs);
        }

        byte[] GetReport(uint ioctl, int len, byte id, int timeoutMs)
        {
            if (len <= 0 || len > BufSize) return null;
            var zero = new byte[len];
            zero[0] = id;
            Marshal.Copy(zero, 0, buf, len);
            int got = Transfer(ioctl, len, timeoutMs);
            if (got <= 0) return null;
            var r = new byte[got];
            Marshal.Copy(buf, r, 0, got);
            return r;
        }

        // Sends a feature report; `data` (report id first) is padded to the collection's feature length.
        public bool SetFeature(byte[] data)
        {
            int len = info.FeatLen;
            if (len <= 0 || data.Length > len) return false;
            var padded = new byte[len];
            Array.Copy(data, padded, data.Length);
            return Native.HidD_SetFeature(handle, padded, len);
        }

        // kind: 0 = WriteFile, 1 = ReadFile, otherwise a DeviceIoControl code using one buffer for in and out.
        int Transfer(uint kind, int len, int timeoutMs)
        {
            ResetOverlapped();
            uint done;
            bool ok = kind == 1 ? Native.ReadFile(handle, buf, (uint)len, IntPtr.Zero, ovl)
                    : kind == 0 ? Native.WriteFile(handle, buf, (uint)len, IntPtr.Zero, ovl)
                    : Native.DeviceIoControl(handle, kind, IntPtr.Zero, 0, buf, (uint)len, IntPtr.Zero, ovl);
            if (!ok && Marshal.GetLastWin32Error() != Native.ERROR_IO_PENDING) return -1;
            if (Native.WaitForSingleObject(evt, (uint)Math.Max(1, timeoutMs)) != 0)
            {
                Native.CancelIoEx(handle, ovl);
                Native.GetOverlappedResult(handle, ovl, out done, true);   // wait until the cancel lands
                return -1;
            }
            if (!Native.GetOverlappedResult(handle, ovl, out done, false)) return -1;
            return (int)done;
        }

        // Writes `request` and returns the first reply accepted by `match`, or null.
        public byte[] Query(byte[] request, Func<byte[], bool> match, int timeoutMs)
        {
            Flush();
            if (!Write(request)) return null;
            int end = Environment.TickCount + timeoutMs;
            for (;;)
            {
                int left = end - Environment.TickCount;
                if (left <= 0) return null;
                byte[] r = Read(left);
                if (r == null) return null;
                if (match(r)) return r;
            }
        }

        public void Dispose()
        {
            handle.Dispose();
            Native.CloseHandle(evt);
            Marshal.FreeHGlobal(ovl);
            Marshal.FreeHGlobal(buf);
        }
    }

    static class Native
    {
        public const uint DIGCF_PRESENT = 0x02, DIGCF_DEVICEINTERFACE = 0x10;
        public const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
        public const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;
        public const uint FILE_FLAG_OVERLAPPED = 0x40000000;
        public const uint IOCTL_HID_GET_FEATURE = 0xB0192, IOCTL_HID_GET_INPUT_REPORT = 0xB01A2;
        public const int ERROR_IO_PENDING = 997;
        public static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        public struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        public struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID; public ushort ProductID; public ushort VersionNumber; }

        [StructLayout(LayoutKind.Sequential)]
        public struct HIDP_CAPS
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
                NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices,
                NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        [DllImport("hid.dll")] public static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] public static extern bool HidD_GetAttributes(SafeFileHandle h, ref HIDD_ATTRIBUTES a);
        [DllImport("hid.dll")] public static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
        [DllImport("hid.dll")] public static extern bool HidD_FreePreparsedData(IntPtr p);
        [DllImport("hid.dll")] public static extern int HidP_GetCaps(IntPtr p, ref HIDP_CAPS caps);
        [DllImport("hid.dll", CharSet = CharSet.Unicode)] public static extern bool HidD_GetProductString(SafeFileHandle h, StringBuilder s, int bytes);
        [DllImport("hid.dll")] public static extern bool HidD_FlushQueue(SafeFileHandle h);
        [DllImport("hid.dll")] public static extern bool HidD_SetFeature(SafeFileHandle h, byte[] data, int len);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr enumerator, IntPtr parent, uint flags);
        [DllImport("setupapi.dll")]
        public static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid g, uint index, ref SP_DEVICE_INTERFACE_DATA d);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA d, IntPtr detail, uint size, out uint needed, IntPtr devInfo);
        [DllImport("setupapi.dll")] public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool ReadFile(SafeFileHandle h, IntPtr buf, uint len, IntPtr read, IntPtr ovl);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool WriteFile(SafeFileHandle h, IntPtr buf, uint len, IntPtr written, IntPtr ovl);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr inBuf, uint inLen, IntPtr outBuf, uint outLen, IntPtr returned, IntPtr ovl);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetOverlappedResult(SafeFileHandle h, IntPtr ovl, out uint done, bool wait);
        [DllImport("kernel32.dll")] public static extern bool CancelIoEx(SafeFileHandle h, IntPtr ovl);
        [DllImport("kernel32.dll")] public static extern IntPtr CreateEvent(IntPtr sa, bool manual, bool initial, IntPtr name);
        [DllImport("kernel32.dll")] public static extern bool ResetEvent(IntPtr h);
        [DllImport("kernel32.dll")] public static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
    }
}
