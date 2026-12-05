// The app: polls the devices and shows them on the taskbar (falls back to tray icons on a vertical taskbar).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WirelessBattery
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            if (args.Contains("--probe"))
            {
                string text = Probe.Run();
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "probe.txt"), text);
                Console.Write(text);
                return;
            }
            bool first;
            using (var mutex = new Mutex(true, @"Local\WirelessBatteryTray", out first))
            {
                if (!first) return;   // already running
                if (args.Contains("--autostart-on")) TrayApp.SetAutostart(true);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayApp());
            }
        }
    }

    class TrayApp : ApplicationContext
    {
        const int PollSeconds = 20;
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "WirelessBattery";
        static readonly string StateFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "last-values.txt");

        readonly Form host = new Form { ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None, Size = new Size(1, 1) };
        readonly ContextMenuStrip menu;
        readonly TaskbarWidget widget = new TaskbarWidget();
        bool widgetMode;
        readonly System.Windows.Forms.Timer pollTimer = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer layoutTimer = new System.Windows.Forms.Timer();
        readonly SynchronizationContext ui;
        bool polling;
        List<DeviceStatus> shown = new List<DeviceStatus>();

        // Last fresh reading per device, kept while it sleeps (and across restarts).
        readonly Dictionary<string, DeviceStatus> lastKnown = new Dictionary<string, DeviceStatus>();

        // Fallback: one tray icon per device.
        readonly Dictionary<string, NotifyIcon> icons = new Dictionary<string, NotifyIcon>();
        readonly Dictionary<string, IntPtr> hicons = new Dictionary<string, IntPtr>();
        NotifyIcon idleIcon;

        public TrayApp()
        {
            ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
            IntPtr unused = host.Handle;   // a hidden window that owns the tooltip and the menu
            menu = BuildMenu();
            LoadState();
            widget.Clicked += ShowMenu;
            widgetMode = widget.Create(host.Handle, LightTaskbar());
            if (!widgetMode) EnsureIdleIcon();

            layoutTimer.Interval = 1000;   // follow the tray's width, Explorer restarts and theme changes
            layoutTimer.Tick += (s, e) => KeepWidget();
            layoutTimer.Start();

            AirPods.Start();
            pollTimer.Interval = PollSeconds * 1000;
            pollTimer.Tick += (s, e) => PollAsync();
            pollTimer.Start();
            Render();
            PollAsync();
        }

        ContextMenuStrip BuildMenu()
        {
            var m = new ContextMenuStrip();
            m.Items.Add("Şimdi yenile", null, (s, e) => PollAsync());
            var autostart = new ToolStripMenuItem("Windows ile başlat");
            autostart.Click += (s, e) => SetAutostart(!AutostartEnabled());
            m.Opening += (s, e) => autostart.Checked = AutostartEnabled();
            m.Items.Add(autostart);
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("Çıkış", null, (s, e) => ExitThread());
            return m;
        }

        void ShowMenu()
        {
            SetForegroundWindow(host.Handle);   // so the menu closes when clicking elsewhere
            menu.Show(Cursor.Position);
        }

        void KeepWidget()
        {
            if (widgetMode)
            {
                if (!widget.Alive)   // Explorer restarted: the taskbar (and our child window) is new
                {
                    widgetMode = widget.Create(host.Handle, LightTaskbar());
                    if (widgetMode) Render(); else { EnsureIdleIcon(); Render(); }
                    return;
                }
                widget.SetLightTheme(LightTaskbar());
                widget.Reposition();
            }
            else if (widget.Create(host.Handle, LightTaskbar()))   // taskbar became horizontal again
            {
                widgetMode = true;
                ClearTrayIcons();
                Render();
            }
        }

        // ---- polling ----

        void PollAsync()
        {
            if (polling) return;
            polling = true;
            Task.Run(() => Collect()).ContinueWith(t =>
            {
                List<DeviceStatus> list = t.IsFaulted ? null : t.Result;
                ui.Post(_ =>
                {
                    polling = false;
                    if (list == null) return;
                    shown = list;
                    Render();
                }, null);
            });
        }

        // Runs on a worker thread.
        List<DeviceStatus> Collect()
        {
            Action<string> log = s => { };
            var list = new List<DeviceStatus>();
            List<HidInfo> all = Hid.Enumerate();
            bool changed = false;
            AirPods.Start();
            List<DeviceStatus> airpods = AirPods.Poll(log);   // only while connected
            foreach (PollResult r in Drivers.PollAll(all, log, airpods))
            {
                if (r.State == LinkState.NoDevice) continue;   // receiver unplugged: hide
                DeviceStatus last;
                lock (lastKnown)
                {
                    if (r.State == LinkState.Ok)
                    {
                        lastKnown.TryGetValue(r.Key, out last);
                        changed |= last == null || last.Percent != r.Status.Percent || last.Charging != r.Status.Charging;
                        lastKnown[r.Key] = r.Status;
                        list.Add(r.Status);
                        continue;
                    }
                    lastKnown.TryGetValue(r.Key, out last);
                }
                // Asleep or switched off: keep showing the last reading, dimmed.
                list.Add(new DeviceStatus
                {
                    Key = r.Key, Name = r.Name, Kind = r.Kind, Stale = true,
                    Percent = last != null ? last.Percent : -1
                });
            }
            if (changed) SaveState();
            list.AddRange(airpods);
            return list;
        }

        void LoadState()
        {
            try
            {
                if (!File.Exists(StateFile)) return;
                foreach (string line in File.ReadAllLines(StateFile))
                {
                    string[] f = line.Split('|');
                    if (f.Length < 4) continue;
                    lastKnown[f[0]] = new DeviceStatus
                    {
                        Key = f[0], Name = f[1], Kind = (DeviceKind)Enum.Parse(typeof(DeviceKind), f[2]), Percent = int.Parse(f[3])
                    };
                }
            }
            catch (Exception) { }
        }

        void SaveState()
        {
            try
            {
                List<string> lines;
                lock (lastKnown) lines = lastKnown.Values.Select(d => string.Join("|", d.Key, d.Name, d.Kind, d.Percent)).ToList();
                File.WriteAllLines(StateFile, lines);
            }
            catch (Exception) { }
        }

        // ---- display ----

        static string Line(DeviceStatus d)
        {
            string s = d.Name + ": " + (d.Percent < 0 ? "bilinmiyor" : "%" + d.Percent);
            if (d.Stale) s += " (son okunan, cihaz uykuda)";
            else if (d.Charging) s += " (şarj oluyor)";
            if (!string.IsNullOrEmpty(d.Detail)) s += "\r\n    " + d.Detail;
            return s;
        }

        void Render()
        {
            // Headset first, then the mouse, keyboard, controllers, earbuds and the rest (like the order on the desk).
            DeviceKind[] order = { DeviceKind.Headset, DeviceKind.Mouse, DeviceKind.Keyboard, DeviceKind.Gamepad, DeviceKind.Earbuds, DeviceKind.Phone, DeviceKind.Other };
            List<DeviceStatus> list = shown.OrderBy(d => Array.IndexOf(order, d.Kind)).ToList();
            if (widgetMode)
            {
                var items = list.Select(d => new TaskbarWidget.Item { Kind = d.Kind, Percent = d.Percent, Charging = d.Charging && !d.Stale, Dim = d.Stale }).ToList();
                string tip = list.Count == 0 ? "Kablosuz Pil: kullanımda cihaz yok" : string.Join("\r\n", list.Select(Line));
                widget.SetItems(items, tip);
            }
            else ShowTrayIcons(list);
        }

        // ---- fallback tray icons ----

        void EnsureIdleIcon()
        {
            if (idleIcon != null) return;
            idleIcon = new NotifyIcon { Text = "Kablosuz Pil: kullanımda cihaz yok", ContextMenuStrip = menu };
            idleIcon.Icon = MakeIcon("idle", "–", Color.Gray);
        }

        void ClearTrayIcons()
        {
            foreach (string key in icons.Keys.ToList()) RemoveIcon(key);
            if (idleIcon != null) { idleIcon.Visible = false; idleIcon.Dispose(); idleIcon = null; }
            FreeIcon("idle");
        }

        void RemoveIcon(string key)
        {
            icons[key].Visible = false;
            icons[key].Dispose();
            icons.Remove(key);
            FreeIcon(key);
        }

        void ShowTrayIcons(List<DeviceStatus> list)
        {
            EnsureIdleIcon();
            foreach (string key in icons.Keys.Where(k => !list.Any(d => d.Key == k)).ToList()) RemoveIcon(key);
            foreach (DeviceStatus d in list)
            {
                NotifyIcon ni;
                if (!icons.TryGetValue(d.Key, out ni)) icons[d.Key] = ni = new NotifyIcon { ContextMenuStrip = menu };
                ni.Icon = MakeIcon(d.Key, d.Percent < 0 ? "?" : d.Percent.ToString(), ColorFor(d));
                string tip = Line(d);
                ni.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
                ni.Visible = true;
            }
            idleIcon.Visible = list.Count == 0;
        }

        static Color ColorFor(DeviceStatus d)
        {
            if (d.Stale) return Color.Gray;
            if (d.Charging) return Color.FromArgb(0x3C, 0xC8, 0x5A);
            if (d.Percent >= 0 && d.Percent <= 20) return Color.FromArgb(0xF0, 0x40, 0x40);
            return LightTaskbar() ? Color.Black : Color.White;
        }

        Icon MakeIcon(string key, string text, Color color)
        {
            int px = Math.Max(16, SystemInformation.SmallIconSize.Width);
            using (var bmp = new Bitmap(px, px))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                float em = px * (text.Length >= 3 ? 0.50f : 0.72f);
                using (var font = new Font("Segoe UI", em, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var brush = new SolidBrush(color))
                using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(text, font, brush, new RectangleF(-px * 0.1f, 0, px * 1.2f, px), fmt);
                IntPtr h = bmp.GetHicon();
                FreeIcon(key);
                hicons[key] = h;
                return Icon.FromHandle(h);
            }
        }

        void FreeIcon(string key)
        {
            IntPtr old;
            if (hicons.TryGetValue(key, out old)) { DestroyIcon(old); hicons.Remove(key); }
        }

        // ---- settings ----

        static bool LightTaskbar()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            {
                object v = k == null ? null : k.GetValue("SystemUsesLightTheme");
                return v is int && (int)v == 1;
            }
        }

        static string ExePath { get { return Application.ExecutablePath; } }

        static bool AutostartEnabled()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
            {
                string v = k == null ? null : k.GetValue(RunName) as string;
                return v != null && v.Trim('"').Equals(ExePath, StringComparison.OrdinalIgnoreCase);
            }
        }

        internal static void SetAutostart(bool on)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue(RunName, "\"" + ExePath + "\"");
                else k.DeleteValue(RunName, false);
            }
        }

        protected override void ExitThreadCore()
        {
            pollTimer.Stop();
            layoutTimer.Stop();
            AirPods.Stop();
            widget.Destroy();
            ClearTrayIcons();
            foreach (IntPtr h in hicons.Values) DestroyIcon(h);
            host.Dispose();
            base.ExitThreadCore();
        }

        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    }
}
