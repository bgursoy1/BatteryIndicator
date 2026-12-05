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
            log("HID collections (HyperX 03F0 / ATK 373B):");
            foreach (HidInfo c in all.Where(c => c.Vid == 0x03F0 || c.Vid == 0x373B).OrderBy(c => c.Vid).ThenBy(c => c.Pid))
                log("  " + c);
            log("");
            PollResult hx = HyperX.Poll(all, log);
            log("HyperX: " + hx.State + " " + Describe(hx.Status));
            PollResult atk = Atk.Poll(all, log);
            log("ATK: " + atk.State + " " + Describe(atk.Status));
            log("");
            log("AirPods (paired Apple audio devices):");
            foreach (AirPods.Paired p in AirPods.PairedDevices())
                log(string.Format("  {0} model={1:X4} connected={2}", p.Name, p.Model, p.Connected));
            AirPods.Start();
            Thread.Sleep(6000);
            foreach (DeviceStatus s in AirPods.Poll(log)) log("  " + Describe(s) + " | " + s.Detail);
            return sb.ToString();
        }

        static string Describe(DeviceStatus s)
        {
            if (s == null) return "(none)";
            return string.Format("{0}: {1}{2}", s.Name, s.Percent < 0 ? "?" : s.Percent + "%", s.Charging ? " (charging)" : "");
        }
    }
}
