// "WirelessBattery.exe --probe": lists HID collections of the supported vendors and runs every reader once,
// writing the result to probe.txt next to the exe. Useful when a device does not show up.
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace WirelessBattery
{
    public static class Probe
    {
        public static string Run()
        {
            var sb = new StringBuilder();
            Action<string> log = s => sb.AppendLine(s);
            var all = Hid.Enumerate();
            ushort[] vendors = { 0x03F0, 0x373B, 0x046D, 0x1532, 0x1038, 0x1B1C, 0x054C, 0x045E };
            log("HID collections (HyperX, ATK, Logitech, Razer, SteelSeries, Corsair, Sony, Microsoft):");
            foreach (HidInfo c in all.Where(c => vendors.Contains(c.Vid)).OrderBy(c => c.Vid).ThenBy(c => c.Pid))
                log("  " + c);
            log("");
            log("HID collections of other vendors with a value report (generic battery candidates):");
            foreach (HidInfo c in all.Where(c => !vendors.Contains(c.Vid) && (c.FeatureValueCaps > 0 || c.InputValueCaps > 0)).OrderBy(c => c.Vid).ThenBy(c => c.Pid))
                log("  " + c);
            log("");
            log("AirPods (paired Apple audio devices):");
            foreach (AirPods.Paired p in AirPods.PairedDevices())
                log(string.Format("  {0} model={1:X4} connected={2}", p.Name, p.Model, p.Connected));
            AirPods.Start();
            Thread.Sleep(6000);
            var airpods = AirPods.Poll(log);
            foreach (DeviceStatus s in airpods) log("  " + Describe(s) + " | " + s.Detail);
            log("");
            log("Drivers:");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var results = Drivers.PollAll(all, log, airpods);
            log("");
            log(string.Format("Results ({0} ms):", watch.ElapsedMilliseconds));
            foreach (PollResult r in results)
                log(string.Format("  [{0}] {1} ({2}, {3}) {4}", r.State, r.Name, r.Kind, r.Key, r.Status == null ? "" : Describe(r.Status) + (r.Status.Detail == null ? "" : " | " + r.Status.Detail)));
            return sb.ToString();
        }

        static string Describe(DeviceStatus s)
        {
            if (s == null) return "(none)";
            return string.Format("{0}: {1}{2}", s.Name, s.Percent < 0 ? "?" : s.Percent + "%", s.Charging ? " (charging)" : "");
        }
    }
}
