// A strip drawn on the taskbar itself, just left of the notification area (outside the ^ overflow):
// a device glyph from Segoe Fluent Icons followed by the percentage in Segoe UI Variable, like the system clock.
// Technique: a per-pixel-alpha layered child window of Explorer's Shell_TrayWnd, positioned next to TrayNotifyWnd.
// Layered *child* windows need the Windows 8+ compatibility entry in app.manifest.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WirelessBattery
{
    public sealed class TaskbarWidget : NativeWindow
    {
        public class Item
        {
            public DeviceKind Kind;
            public int Percent = -1;
            public bool Charging, Dim;
        }

        public event Action Clicked;

        IntPtr taskbar, tip, owner;
        List<Item> items = new List<Item>();
        string tipText = "";
        bool light, hover;
        int width, height, lastDpi;
        RECT lastTray, lastBar;
        int lastLeft = int.MinValue, lastWidth = -1;

        // ---- lifetime ----

        public bool Create(IntPtr ownerWnd, bool lightTheme)
        {
            Destroy();
            owner = ownerWnd;
            light = lightTheme;
            IntPtr bar = FindWindow("Shell_TrayWnd", null);
            if (bar == IntPtr.Zero || FindWindowEx(bar, IntPtr.Zero, "TrayNotifyWnd", null) == IntPtr.Zero) return false;
            RECT tb;
            GetWindowRect(bar, out tb);
            if (tb.Bottom - tb.Top > tb.Right - tb.Left) return false;   // vertical taskbar: caller falls back to tray icons
            taskbar = bar;
            var cp = new CreateParams
            {
                Caption = "", Parent = taskbar, X = 0, Y = 0, Width = 1, Height = 1,
                Style = WS_CHILD | WS_CLIPSIBLINGS, ExStyle = WS_EX_LAYERED | WS_EX_NOACTIVATE
            };
            try { CreateHandle(cp); }
            catch (Exception) { taskbar = IntPtr.Zero; return false; }
            if (Handle == IntPtr.Zero) { taskbar = IntPtr.Zero; return false; }
            CreateTooltip();
            lastDpi = Dpi();
            Paint();
            lastWidth = -1;
            Reposition();
            ShowWindow(Handle, SW_SHOWNOACTIVATE);
            return true;
        }

        public void Destroy()
        {
            if (tip != IntPtr.Zero) { DestroyWindow(tip); tip = IntPtr.Zero; }
            if (Handle != IntPtr.Zero) DestroyHandle();
            taskbar = IntPtr.Zero;
            hover = false;
            tipText = "";
        }

        public bool Alive { get { return Handle != IntPtr.Zero && IsWindow(Handle) && taskbar != IntPtr.Zero && IsWindow(taskbar); } }

        public void SetItems(List<Item> newItems, string tooltip)
        {
            items = newItems;
            if (tooltip != tipText) { tipText = tooltip; UpdateTooltip(); }
            Paint();
            Reposition();
        }

        public void SetLightTheme(bool on)
        {
            if (on == light) return;
            light = on;
            ApplyTipTheme();
            Paint();
        }

        int Dpi()
        {
            int d = taskbar != IntPtr.Zero ? (int)GetDpiForWindow(taskbar) : 0;
            return d > 0 ? d : 96;
        }

        int Px(int v) { return (v * Dpi() + 48) / 96; }

        // ---- tooltip ----

        void CreateTooltip()
        {
            tip = CreateWindowEx(WS_EX_TOPMOST, "tooltips_class32", null, WS_POPUP | TTS_ALWAYSTIP | TTS_NOPREFIX,
                0, 0, 0, 0, owner, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (tip == IntPtr.Zero) return;
            ApplyTipTheme();
            TOOLINFO ti = ToolInfo();
            ti.lpszText = Marshal.StringToHGlobalUni("Kablosuz Pil");
            SendMessage(tip, TTM_ADDTOOLW, IntPtr.Zero, ref ti);
            Marshal.FreeHGlobal(ti.lpszText);
            SendMessage(tip, TTM_SETMAXTIPWIDTH, IntPtr.Zero, new IntPtr(600));
        }

        TOOLINFO ToolInfo()
        {
            var ti = new TOOLINFO();
            ti.cbSize = Marshal.SizeOf(typeof(TOOLINFO));
            ti.uFlags = TTF_IDISHWND | TTF_SUBCLASS;
            ti.hwnd = owner;
            ti.uId = Handle;
            return ti;
        }

        void UpdateTooltip()
        {
            if (tip == IntPtr.Zero) return;
            TOOLINFO ti = ToolInfo();
            ti.lpszText = Marshal.StringToHGlobalUni(tipText.Length > 0 ? tipText : "Kablosuz Pil");
            SendMessage(tip, TTM_UPDATETIPTEXTW, IntPtr.Zero, ref ti);
            Marshal.FreeHGlobal(ti.lpszText);
        }

        void ApplyTipTheme()
        {
            if (tip == IntPtr.Zero) return;
            try { SetWindowTheme(tip, light ? "Explorer" : "DarkMode_Explorer", null); } catch (Exception) { }
            SendMessage(tip, WM_THEMECHANGED, IntPtr.Zero, IntPtr.Zero);
        }

        // ---- drawing ----

        const char GlyphHeadset = '', GlyphMouse = '', GlyphBolt = '', GlyphNone = '';

        // Segoe Fluent Icons: KeyboardClassic, Game, CellPhone, Devices.
        const char GlyphKeyboard = '', GlyphGamepad = '', GlyphPhone = '', GlyphOther = '';

        static char GlyphFor(DeviceKind k)
        {
            switch (k)
            {
                case DeviceKind.Mouse: return GlyphMouse;
                case DeviceKind.Headset: return GlyphHeadset;
                case DeviceKind.Keyboard: return GlyphKeyboard;
                case DeviceKind.Gamepad: return GlyphGamepad;
                case DeviceKind.Phone: return GlyphPhone;
                default: return GlyphOther;
            }
        }

        class Mask { public int W, H; public byte[] A = new byte[0]; }

        class Piece { public Mask M; public int R, G, B, Alpha, GapAfter; }

        // Creates a GDI font, falling back when the face is not installed (GDI would silently substitute another).
        static IntPtr MakeFont(int px, string face, string fallback, int fallbackPx)
        {
            foreach (string f in new[] { face, fallback })
            {
                int h = f == fallback && fallbackPx > 0 ? fallbackPx : px;
                IntPtr font = CreateFont(-h, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5 /* CLEARTYPE_QUALITY */, 0, f);
                IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
                IntPtr old = SelectObject(dc, font);
                var got = new System.Text.StringBuilder(64);
                GetTextFace(dc, got.Capacity, got);
                SelectObject(dc, old);
                DeleteDC(dc);
                if (string.Equals(got.ToString(), f, StringComparison.OrdinalIgnoreCase) || f == fallback) return font;
                DeleteObject(font);
            }
            return IntPtr.Zero;
        }

        // Grayscale coverage of a string rendered by GDI (ClearType), cropped to its ink.
        static Mask RenderMask(string s, IntPtr font, bool darkOnLight)
        {
            var m = new Mask();
            IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
            IntPtr oldFont = SelectObject(dc, font);
            SIZE sz;
            GetTextExtentPoint32(dc, s, s.Length, out sz);
            int W = sz.cx + 8, H = sz.cy + 8;
            var bi = new BITMAPINFOHEADER { biSize = 40, biWidth = W, biHeight = -H, biPlanes = 1, biBitCount = 32 };
            IntPtr bits;
            IntPtr bmp = CreateDIBSection(dc, ref bi, 0, out bits, IntPtr.Zero, 0);
            IntPtr oldBmp = SelectObject(dc, bmp);
            var p = new int[W * H];
            if (darkOnLight) for (int i = 0; i < p.Length; i++) p[i] = -1;
            Marshal.Copy(p, 0, bits, p.Length);
            SetBkMode(dc, 1 /* TRANSPARENT */);
            SetTextColor(dc, darkOnLight ? 0x000000 : 0xFFFFFF);
            TextOut(dc, 4, 4, s, s.Length);
            GdiFlush();
            Marshal.Copy(bits, p, 0, p.Length);
            Func<int, int> cover = v =>
            {
                int c = ((v & 0xFF) + ((v >> 8) & 0xFF) + ((v >> 16) & 0xFF)) / 3;
                return darkOnLight ? 255 - c : c;
            };
            int x0 = W, y0 = H, x1 = -1, y1 = -1;
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                    if (cover(p[y * W + x]) > 0)
                    {
                        x0 = Math.Min(x0, x); x1 = Math.Max(x1, x);
                        y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
                    }
            if (x1 >= 0)
            {
                m.W = x1 - x0 + 1;
                m.H = y1 - y0 + 1;
                m.A = new byte[m.W * m.H];
                for (int y = 0; y < m.H; y++)
                    for (int x = 0; x < m.W; x++) m.A[y * m.W + x] = (byte)cover(p[(y0 + y) * W + x0 + x]);
            }
            SelectObject(dc, oldBmp);
            SelectObject(dc, oldFont);
            DeleteObject(bmp);
            DeleteDC(dc);
            return m;
        }

        // Segoe Fluent Icons has no earbuds case, so it is drawn here in the same outline style:
        // a landscape case with very round corners, the lid seam and the status light, on the 16 px grid
        // (1 px strokes) of the font's glyphs, scaled to the taskbar's DPI.
        Mask RenderAirPodsCase()
        {
            float s = Dpi() / 96f;
            int size = (int)Math.Ceiling(18 * s);
            using (var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            using (var pen = new Pen(Color.White, 1.0f * s))
            using (var body = new System.Drawing.Drawing2D.GraphicsPath())
            using (var led = new SolidBrush(Color.White))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                float x = 1.5f * s, y = 3.5f * s, w = 13f * s, h = 10f * s, d = 8f * s;   // d = corner diameter
                body.AddArc(x, y, d, d, 180, 90);
                body.AddArc(x + w - d, y, d, d, 270, 90);
                body.AddArc(x + w - d, y + h - d, d, d, 0, 90);
                body.AddArc(x, y + h - d, d, d, 90, 90);
                body.CloseFigure();
                g.DrawPath(pen, body);
                g.SetClip(body);   // the lid seam runs edge to edge inside the case
                g.DrawLine(pen, 0, 6.5f * s, size, 6.5f * s);
                g.ResetClip();
                float r = 0.9f * s;
                g.FillEllipse(led, 8f * s - r, 9.5f * s - r, 2 * r, 2 * r);

                var m = new Mask();
                int x0 = size, y0 = size, x1 = -1, y1 = -1;
                for (int yy = 0; yy < size; yy++)
                    for (int xx = 0; xx < size; xx++)
                        if (bmp.GetPixel(xx, yy).A > 0)
                        {
                            x0 = Math.Min(x0, xx); x1 = Math.Max(x1, xx);
                            y0 = Math.Min(y0, yy); y1 = Math.Max(y1, yy);
                        }
                if (x1 < 0) return m;
                m.W = x1 - x0 + 1;
                m.H = y1 - y0 + 1;
                m.A = new byte[m.W * m.H];
                for (int yy = 0; yy < m.H; yy++)
                    for (int xx = 0; xx < m.W; xx++) m.A[yy * m.W + xx] = bmp.GetPixel(x0 + xx, y0 + yy).A;
                return m;
            }
        }

        List<Piece> Layout(out int w)
        {
            int[] fg = light ? new[] { 0, 0, 0 } : new[] { 255, 255, 255 };
            int[] red = light ? new[] { 196, 30, 40 } : new[] { 255, 90, 90 };
            int[] blue = light ? new[] { 0, 120, 212 } : new[] { 96, 205, 255 };
            IntPtr icons = MakeFont(Px(16), "Segoe Fluent Icons", "Segoe MDL2 Assets", 0);
            IntPtr bolt = MakeFont(Px(11), "Segoe Fluent Icons", "Segoe MDL2 Assets", 0);
            IntPtr text = MakeFont(Px(13), "Segoe UI Variable Text", "Segoe UI", Px(12));
            var outList = new List<Piece>();
            Func<string, IntPtr, int[], int, int, Piece> piece = (s, f, c, a, gap) =>
                new Piece { M = RenderMask(s, f, light), R = c[0], G = c[1], B = c[2], Alpha = a, GapAfter = gap };

            if (items.Count == 0) outList.Add(piece(GlyphNone.ToString(), icons, fg, 110, 0));
            for (int i = 0; i < items.Count; i++)
            {
                Item it = items[i];
                int a = it.Dim ? 120 : 255;
                if (it.Kind == DeviceKind.Earbuds)
                    outList.Add(new Piece { M = RenderAirPodsCase(), R = fg[0], G = fg[1], B = fg[2], Alpha = a, GapAfter = Px(5) });
                else
                    outList.Add(piece(GlyphFor(it.Kind).ToString(), icons, fg, a, Px(5)));
                bool low = it.Percent >= 0 && it.Percent <= 20 && !it.Charging;
                string t = it.Percent >= 0 ? it.Percent + "%" : "?";
                outList.Add(piece(t, text, low ? red : fg, a, it.Charging ? Px(2) : 0));
                if (it.Charging) outList.Add(piece(GlyphBolt.ToString(), bolt, blue, a, 0));
                outList[outList.Count - 1].GapAfter = i + 1 < items.Count ? Px(14) : 0;
            }
            DeleteObject(icons);
            DeleteObject(bolt);
            DeleteObject(text);
            w = Px(8) * 2;
            foreach (Piece p in outList) w += p.M.W + p.GapAfter;
            return outList;
        }

        void Paint()
        {
            if (!Alive) return;
            RECT bar;
            GetClientRect(taskbar, out bar);
            int H = bar.Bottom - bar.Top, W;
            List<Piece> pieces = Layout(out W);
            if (W <= 0 || H <= 0) return;
            var px = new uint[W * H];
            for (int i = 0; i < px.Length; i++) px[i] = 0x01000000;   // almost transparent: the whole strip takes clicks

            if (hover)   // rounded highlight like the tray icons have
            {
                int inset = Px(4), r = Px(4);
                for (int y = inset; y < H - inset; y++)
                    for (int x = 0; x < W; x++)
                    {
                        int dx = x < r ? r - x : (x >= W - r ? x - (W - r - 1) : 0);
                        int dy = y < inset + r ? inset + r - y : (y >= H - inset - r ? y - (H - inset - r - 1) : 0);
                        if (dx * dx + dy * dy <= r * r) Blend(px, W, H, x, y, light ? 0 : 255, light ? 0 : 255, light ? 0 : 255, light ? 20 : 26);
                    }
            }

            int cx = Px(8);
            foreach (Piece p in pieces)
            {
                int top = (H - p.M.H) / 2;
                for (int j = 0; j < p.M.H; j++)
                    for (int i = 0; i < p.M.W; i++)
                        Blend(px, W, H, cx + i, top + j, p.R, p.G, p.B, p.M.A[j * p.M.W + i] * p.Alpha / 255);
                cx += p.M.W + p.GapAfter;
            }

            IntPtr screen = GetDC(IntPtr.Zero);
            IntPtr mem = CreateCompatibleDC(screen);
            var bi = new BITMAPINFOHEADER { biSize = 40, biWidth = W, biHeight = -H, biPlanes = 1, biBitCount = 32 };
            IntPtr bits;
            IntPtr bmp = CreateDIBSection(mem, ref bi, 0, out bits, IntPtr.Zero, 0);
            var signed = new int[px.Length];
            Buffer.BlockCopy(px, 0, signed, 0, px.Length * 4);
            Marshal.Copy(signed, 0, bits, signed.Length);
            IntPtr old = SelectObject(mem, bmp);
            var size = new SIZE { cx = W, cy = H };
            var src = new POINT();
            var bf = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
            UpdateLayeredWindow(Handle, screen, IntPtr.Zero, ref size, mem, ref src, 0, ref bf, 2 /* ULW_ALPHA */);
            SelectObject(mem, old);
            DeleteObject(bmp);
            DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
            width = W;
            height = H;
            lastWidth = -1;   // size may have changed: position again
        }

        // Source-over blend into premultiplied BGRA.
        static void Blend(uint[] px, int w, int h, int x, int y, int r, int g, int b, int a)
        {
            if (x < 0 || y < 0 || x >= w || y >= h || a <= 0) return;
            uint d = px[y * w + x];
            int inv = 255 - a;
            int da = (int)(d >> 24), dr = (int)((d >> 16) & 255), dg = (int)((d >> 8) & 255), db = (int)(d & 255);
            int oa = a + da * inv / 255;
            int or = r * a / 255 + dr * inv / 255;
            int og = g * a / 255 + dg * inv / 255;
            int ob = b * a / 255 + db * inv / 255;
            px[y * w + x] = ((uint)oa << 24) | ((uint)or << 16) | ((uint)og << 8) | (uint)ob;
        }

        // ---- position: right next to the notification area ----

        public void Reposition()
        {
            if (!Alive) return;
            if (Dpi() != lastDpi) { lastDpi = Dpi(); Paint(); }
            IntPtr tray = FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
            if (tray == IntPtr.Zero) return;
            RECT tr, bar;
            GetWindowRect(tray, out tr);
            GetWindowRect(taskbar, out bar);
            var p = new POINT { X = tr.Left, Y = bar.Top };
            ScreenToClient(taskbar, ref p);
            int left = p.X - width - Px(2);
            bool covered = GetWindow(Handle, GW_HWNDPREV) != IntPtr.Zero;   // keep above the taskbar's own content
            if (!covered && tr.Equals(lastTray) && bar.Equals(lastBar) && lastWidth == width && lastLeft == left) return;
            lastTray = tr;
            lastBar = bar;
            lastWidth = width;
            lastLeft = left;
            SetWindowPos(Handle, HWND_TOP, left, 0, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        }

        // ---- input ----

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case WM_MOUSEMOVE:
                    if (!hover)
                    {
                        hover = true;
                        var t = new TRACKMOUSEEVENT { cbSize = Marshal.SizeOf(typeof(TRACKMOUSEEVENT)), dwFlags = TME_LEAVE, hwndTrack = Handle };
                        TrackMouseEvent(ref t);
                        Paint();
                        Reposition();
                    }
                    m.Result = IntPtr.Zero;
                    return;
                case WM_MOUSELEAVE:
                    hover = false;
                    Paint();
                    Reposition();
                    m.Result = IntPtr.Zero;
                    return;
                case WM_LBUTTONUP:
                case WM_RBUTTONUP:
                    if (Clicked != null) Clicked();
                    m.Result = IntPtr.Zero;
                    return;
                case WM_MOUSEACTIVATE:
                    m.Result = new IntPtr(3);   // MA_NOACTIVATE
                    return;
            }
            base.WndProc(ref m);
        }

        // ---- Win32 ----

        const int WS_CHILD = 0x40000000, WS_CLIPSIBLINGS = 0x04000000, WS_POPUP = unchecked((int)0x80000000);
        const int WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOPMOST = 0x8;
        const int TTS_ALWAYSTIP = 0x01, TTS_NOPREFIX = 0x02, TTF_IDISHWND = 0x01, TTF_SUBCLASS = 0x10;
        const int WM_USER = 0x400, TTM_ADDTOOLW = WM_USER + 50, TTM_UPDATETIPTEXTW = WM_USER + 57, TTM_SETMAXTIPWIDTH = WM_USER + 24;
        const int WM_THEMECHANGED = 0x031A, WM_MOUSEMOVE = 0x200, WM_MOUSELEAVE = 0x2A3, WM_LBUTTONUP = 0x202, WM_RBUTTONUP = 0x205, WM_MOUSEACTIVATE = 0x21;
        const int SW_SHOWNOACTIVATE = 4, GW_HWNDPREV = 3, TME_LEAVE = 2;
        const uint SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
        static readonly IntPtr HWND_TOP = IntPtr.Zero;

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight; public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }
        [StructLayout(LayoutKind.Sequential)] struct TRACKMOUSEEVENT { public int cbSize, dwFlags; public IntPtr hwndTrack; public int dwHoverTime; }
        [StructLayout(LayoutKind.Sequential)]
        struct TOOLINFO
        {
            public int cbSize, uFlags; public IntPtr hwnd, uId; public RECT rect; public IntPtr hinst, lpszText, lParam, lpReserved;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr h, ref POINT p);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT t);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr CreateWindowEx(int ex, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr wp, ref TOOLINFO lp);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr wp, IntPtr lp);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("user32.dll")]
        static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, IntPtr pptDst, ref SIZE size, IntPtr src, ref POINT pptSrc, int key, ref BLENDFUNCTION bf, int flags);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr h, string app, string idList);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr CreateFont(int h, int w, int esc, int orient, int weight, int italic, int underline, int strike, int charset, int outPrec, int clipPrec, int quality, int pitch, string face);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern int GetTextFace(IntPtr dc, int count, System.Text.StringBuilder name);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetTextExtentPoint32W")] static extern bool GetTextExtentPoint32(IntPtr dc, string s, int n, out SIZE sz);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "TextOutW")] static extern bool TextOut(IntPtr dc, int x, int y, string s, int n);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bi, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")] static extern int SetBkMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll")] static extern int SetTextColor(IntPtr dc, int color);
        [DllImport("gdi32.dll")] static extern bool GdiFlush();
    }
}
