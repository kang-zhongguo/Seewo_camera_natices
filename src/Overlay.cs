using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SeewoNotice
{
    internal static class BadgeRenderer
    {
        public static readonly Color Green = Color.FromArgb(53, 208, 127);
        public static readonly Color Red = Color.FromArgb(255, 69, 58);

        private static readonly Dictionary<string, Font> FontCache = new Dictionary<string, Font>();

        private static Font GetFont(string name, float size, FontStyle style)
        {
            string key = name + "|" + size.ToString("0.##") + "|" + (int)style;
            lock (FontCache)
            {
                Font f;
                if (FontCache.TryGetValue(key, out f)) return f;
                f = Draw.ResolveFont(name, size, style);
                FontCache[key] = f;
                return f;
            }
        }

        public static Bitmap Render(Config cfg, int w, int h, bool red, float glow, string status)
        {
            // 右上角分辨率模式：只画彩色字符，不带方块背景，贴紧屏幕右上角。
            if (cfg.ShowResolution) return RenderResolution(cfg, w, h, red, glow);

            // Branch on the configured logical size, not the DPI-scaled window size:
            // a 20px-high badge on 4K is drawn at 40px but must stay in compact mode.
            if (cfg.Height <= 40) return RenderTiny(cfg, w, h, red, glow);

            Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                Draw.SetHighQuality(g);

                float s = w / 150f;
                Color c = red ? Red : Green;

                float pad = 6f * s;
                RectangleF rect = new RectangleF(pad, pad, w - 2f * pad, h - 2f * pad);
                float radius = rect.Width * 0.26f;

                using (GraphicsPath path = Draw.RoundedRect(rect, radius))
                {
                    int a1 = (int)(34f * glow);
                    int a2 = (int)(66f * glow);
                    if (a1 < 0) a1 = 0;
                    if (a2 < 0) a2 = 0;

                    using (Pen p = new Pen(Color.FromArgb(a1, c), 14f * s)) g.DrawPath(p, path);
                    using (Pen p = new Pen(Color.FromArgb(a2, c), 6f * s)) g.DrawPath(p, path);
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(cfg.Opacity, 9, 11, 15))) g.FillPath(b, path);
                    using (Pen p = new Pen(Color.FromArgb(235, c), 1.8f * s)) g.DrawPath(p, path);
                }

                float cx = w / 2f;
                float cy = rect.Top + rect.Height * 0.170f;
                float r = 4.6f * s;

                int halo = (int)(64f * glow);
                if (halo < 0) halo = 0;
                using (SolidBrush b = new SolidBrush(Color.FromArgb(halo, c)))
                    g.FillEllipse(b, cx - r * 2.3f, cy - r * 2.3f, r * 4.6f, r * 4.6f);
                using (SolidBrush b = new SolidBrush(c))
                    g.FillEllipse(b, cx - r, cy - r, r * 2f, r * 2f);

                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    sf.FormatFlags = StringFormatFlags.NoWrap;

                    if (!string.IsNullOrEmpty(cfg.Label1))
                    {
                        Font f1 = GetFont(cfg.FontName, rect.Height * 0.215f, FontStyle.Bold);
                        using (SolidBrush br = new SolidBrush(Color.FromArgb(247, 249, 251)))
                        {
                            RectangleF rr = new RectangleF(0f, rect.Top + rect.Height * 0.243f, w, rect.Height * 0.255f);
                            g.DrawString(cfg.Label1, f1, br, rr, sf);
                        }
                    }

                    using (Pen sp = new Pen(Color.FromArgb(44, 255, 255, 255), 1f * s))
                    {
                        float ly = rect.Top + rect.Height * 0.534f;
                        g.DrawLine(sp, cx - 20f * s, ly, cx + 20f * s, ly);
                    }

                    Font f2 = GetFont(cfg.FontName, rect.Height * 0.098f, FontStyle.Regular);
                    using (SolidBrush br = new SolidBrush(Color.FromArgb(150, 158, 170)))
                    {
                        RectangleF rr = new RectangleF(0f, rect.Top + rect.Height * 0.548f, w, rect.Height * 0.15f);
                        g.DrawString(cfg.Label2, f2, br, rr, sf);
                    }

                    if (cfg.ShowStatus && !string.IsNullOrEmpty(status))
                    {
                        Font f3 = GetFont(cfg.FontName, rect.Height * 0.082f, FontStyle.Regular);
                        using (SolidBrush br = new SolidBrush(Color.FromArgb(215, c)))
                        {
                            RectangleF rr = new RectangleF(0f, rect.Top + rect.Height * 0.725f, w, rect.Height * 0.14f);
                            g.DrawString(status, f3, br, rr, sf);
                        }
                    }
                }
            }
            return bmp;
        }

        // 3x5 pixel glyphs. '1' = lit pixel. Only the characters 0x0000 actually needs.
        private static readonly Dictionary<char, string[]> PixelFont = BuildPixelFont();

        private static Dictionary<char, string[]> BuildPixelFont()
        {
            Dictionary<char, string[]> d = new Dictionary<char, string[]>();
            d['0'] = new string[] { "111", "101", "101", "101", "111" };
            d['1'] = new string[] { "010", "110", "010", "010", "111" };
            d['2'] = new string[] { "111", "001", "111", "100", "111" };
            d['3'] = new string[] { "111", "001", "111", "001", "111" };
            d['4'] = new string[] { "101", "101", "111", "001", "001" };
            d['5'] = new string[] { "111", "100", "111", "001", "111" };
            d['6'] = new string[] { "111", "100", "111", "101", "111" };
            d['7'] = new string[] { "111", "001", "010", "010", "010" };
            d['8'] = new string[] { "111", "101", "111", "101", "111" };
            d['9'] = new string[] { "111", "101", "111", "001", "111" };
            d['x'] = new string[] { "000", "101", "010", "101", "000" };
            d['X'] = new string[] { "000", "101", "010", "101", "000" };
            d['a'] = new string[] { "111", "101", "111", "101", "101" };
            d['b'] = new string[] { "110", "101", "110", "101", "110" };
            d['c'] = new string[] { "111", "100", "100", "100", "111" };
            d['d'] = new string[] { "110", "101", "101", "101", "110" };
            d['e'] = new string[] { "111", "100", "111", "100", "111" };
            d['f'] = new string[] { "111", "100", "111", "100", "100" };
            return d;
        }

        /// <summary>
        /// 右上角分辨率文字：透明背景，只用绿色/红色 3x5 像素字体画 "宽x高"。
        /// 窗口大小就是文字大小，因此可以真正贴紧屏幕右上角 (0 margin)。
        /// </summary>
        private static Bitmap RenderResolution(Config cfg, int w, int h, bool red, float glow)
        {
            Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);

                string text = Screen.PrimaryScreen.Bounds.Width + "x" + Screen.PrimaryScreen.Bounds.Height;
                int px = (h - 1) / 5;
                if (px < 1) px = 1;

                Color c = red ? Red : Green;

                // 1px 深色阴影，保证在亮背景上也看得清。
                g.SmoothingMode = SmoothingMode.None;
                g.PixelOffsetMode = PixelOffsetMode.None;
                DrawPixelTextAt(g, text, px, Color.FromArgb(160, 0, 0, 0), 1);
                DrawPixelTextAt(g, text, px, Color.FromArgb(Math.Min(255, cfg.Opacity), c), 0);
            }
            return bmp;
        }

        private static void DrawPixelTextAt(Graphics g, string text, int px, Color color, int offset)
        {
            if (string.IsNullOrEmpty(text) || px < 1) return;

            const int GW = 3;
            const int GH = 5;
            const int gap = 1;

            using (SolidBrush br = new SolidBrush(color))
            {
                for (int i = 0; i < text.Length; i++)
                {
                    string[] rows;
                    if (!PixelFont.TryGetValue(char.ToLowerInvariant(text[i]), out rows)) continue;

                    int gx = i * (GW + gap) * px + offset;
                    for (int r = 0; r < GH; r++)
                    {
                        if (r >= rows.Length) continue;
                        for (int col = 0; col < GW; col++)
                        {
                            if (col >= rows[r].Length) continue;
                            if (rows[r][col] != '1') continue;
                            g.FillRectangle(br, gx + col * px, r * px + offset, px, px);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Compact badge (height &lt;= 40): a solid rectangle that fills the whole window.
        /// No rounded corners, no halo and no text; the window is placed at margin=0 so
        /// the rectangle is flush with the top-right screen edge. If label2 is configured,
        /// the 3x5 pixel text is drawn on top for backwards compatibility.
        /// </summary>
        private static Bitmap RenderTiny(Config cfg, int w, int h, bool red, float glow)
        {
            Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                Color c = red ? Red : Green;

                int alpha = cfg.Opacity;
                if (alpha < 0) alpha = 0;
                if (alpha > 255) alpha = 255;

                using (SolidBrush b = new SolidBrush(Color.FromArgb(alpha, c)))
                    g.FillRectangle(b, 0, 0, w, h);

                string text = string.IsNullOrEmpty(cfg.Label2) ? "" : cfg.Label2.Trim();
                if (text.Length > 0)
                {
                    Draw.SetHighQuality(g);
                    DrawPixelText(g, text, w, h, Color.FromArgb(14, 16, 20));
                }
            }
            return bmp;
        }

        private static void DrawPixelText(Graphics g, string text, int w, int h, Color color)
        {
            if (string.IsNullOrEmpty(text)) return;
            text = text.Trim();
            if (text.Length == 0) return;

            const int GW = 3;
            const int GH = 5;
            int gap = 1;
            int needW = text.Length * GW + (text.Length - 1) * gap;
            int needH = GH;

            int px = Math.Min((w - 2) / needW, (h - 4) / needH);
            if (px < 1)
            {
                gap = 0;
                needW = text.Length * GW;
                px = Math.Min((w - 1) / needW, (h - 3) / needH);
                if (px < 1) px = 1;
            }
            else if (px <= 1 && w >= 28)
            {
                // Enough room for 2x pixels without inter-char gap (e.g. 20px design on 4K → 40px).
                gap = 0;
                needW = text.Length * GW;
                int px2 = Math.Min((w - 2) / needW, (h - 4) / needH);
                if (px2 > px) px = px2;
            }

            int totalW = (text.Length * GW + (text.Length - 1) * gap) * px;
            int totalH = GH * px;
            int ox = (w - totalW) / 2;
            int oy = (h - totalH) / 2;

            g.SmoothingMode = SmoothingMode.None;
            g.PixelOffsetMode = PixelOffsetMode.None;

            using (SolidBrush br = new SolidBrush(color))
            {
                for (int i = 0; i < text.Length; i++)
                {
                    string[] rows;
                    if (!PixelFont.TryGetValue(char.ToLowerInvariant(text[i]), out rows)) continue;

                    int gx = ox + i * (GW + gap) * px;
                    for (int r = 0; r < GH; r++)
                    {
                        if (r >= rows.Length) continue;
                        for (int col = 0; col < GW; col++)
                        {
                            if (col >= rows[r].Length) continue;
                            if (rows[r][col] != '1') continue;
                            g.FillRectangle(br, gx + col * px, oy + r * px, px, px);
                        }
                    }
                }
            }
        }
    }

    /// <summary>Click-through, always-on-top, tray-less status badge.</summary>
    internal sealed class Overlay : Form
    {
        private Config _cfg;                       // 可热加载（Test 工具改配置后自动生效）
        private readonly StateReader _reader = new StateReader();
        private readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer();
        private readonly DateTime _started = DateTime.UtcNow;

        private readonly float _scale;
        private int _w;
        private int _h;

        private bool _shown;
        private bool _allowShow;
        private bool _pushedOnce;
        private uint _lastFlags;
        private bool _affinitySet;
        private int _affinityTries;

        private DateTime _cfgStamp;                // config.ini 的最后修改时间
        private DateTime _cfgNextCheck = DateTime.UtcNow;

        public Overlay(Config cfg)
        {
            _cfg = cfg;
            _cfgStamp = FileStamp(Paths.ConfigFile);

            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
            {
                _scale = g.DpiX / 96f;
                if (_scale <= 0f || _scale > 4f) _scale = 1f;
            }

            ApplyLayout();

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.Black;
            DoubleBuffered = true;
            SetStyle(ControlStyles.Opaque, true);
            SetStyle(ControlStyles.Selectable, false);
            Enabled = false;

            _timer.Interval = 150;
            _timer.Tick += OnTick;
            _timer.Start();
        }

        /// <summary>
        /// Application.Run(form) tries to show the form immediately. Keep it hidden until
        /// OnTick has a real camera state, otherwise an empty/black window sits in the
        /// top-right corner all the time.
        /// </summary>
        protected override void SetVisibleCore(bool value)
        {
            if (value && !_allowShow)
            {
                base.SetVisibleCore(false);
                return;
            }
            base.SetVisibleCore(value);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                // WS_EX_LAYERED is deliberately NOT set here: a window created with the
                // layered style makes SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)
                // fail with ERROR_NOT_ENOUGH_MEMORY (8). The style is added in
                // OnHandleCreated() instead, which works.
                cp.ExStyle |= Native.WS_EX_TRANSPARENT
                            | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e) { }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO
        {
            public Native.POINT ptReserved;
            public Native.POINT ptMaxSize;
            public Native.POINT ptMaxPosition;
            public Native.POINT ptMinTrackSize;
            public Native.POINT ptMaxTrackSize;
        }

        private const int WM_GETMINMAXINFO = 0x0224;

        /// <summary>
        /// DefWindowProc clamps windows to SM_CXMINTRACK / SM_CYMINTRACK (about 112x27).
        /// A 48x20 badge would be silently inflated to that size. Allow 1x1.
        /// </summary>
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_GETMINMAXINFO)
            {
                base.WndProc(ref m);
                MINMAXINFO mmi = (MINMAXINFO)Marshal.PtrToStructure(m.LParam, typeof(MINMAXINFO));
                mmi.ptMinTrackSize = new Native.POINT(1, 1);
                mmi.ptMaxTrackSize = new Native.POINT(8192, 8192);
                Marshal.StructureToPtr(mmi, m.LParam, false);
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        /// <summary>
        /// Design reference is a 1080p screen: width=48,height=20 means 48x20 px on
        /// 1920x1080. On higher-res panels the badge is scaled by screen height / 1080
        /// so it occupies the same fraction of the display (48x20 → 96x40 @4K).
        /// scaleOverride > 0 forces the multiplier instead (e.g. 2.0 previews 4K on 1080p).
        /// </summary>
        private void ApplyLayout()
        {
            Rectangle wa = Screen.PrimaryScreen.Bounds;
            float s = wa.Height / 1080f;
            if (s < 1f) s = 1f;
            if (s > 4f) s = 4f;
            if (_cfg.ScaleOverride > 0f) s = _cfg.ScaleOverride;

            if (_cfg.ShowResolution)
            {
                // 文字就是窗口，0 边距贴紧所选角。宽度随分辨率字符串变化。
                string text = wa.Width + "x" + wa.Height;
                int px = (int)Math.Round(s * Math.Max(1, _cfg.ResolutionScale));
                if (px < 1) px = 1;

                const int gap = 1;
                _w = (text.Length * 3 + (text.Length - 1) * gap) * px + 1;
                _h = 5 * px + 1;
                Bounds = PlaceCorner(wa, _w, _h, s);
                return;
            }

            _w = (int)Math.Round(_cfg.Width * s);
            _h = (int)Math.Round(_cfg.Height * s);
            Bounds = PlaceCorner(wa, _w, _h, s);
        }

        /// <summary>把窗口放到四角之一；margin 沿所选的两条边生效，0 = 贴边。</summary>
        private Rectangle PlaceCorner(Rectangle wa, int w, int h, float s)
        {
            int m = (int)Math.Round(_cfg.Margin * s);
            string pos = _cfg.Position == null ? "topright" : _cfg.Position;

            if (pos == "topleft") return new Rectangle(wa.Left + m, wa.Top + m, w, h);
            if (pos == "bottomleft") return new Rectangle(wa.Left + m, wa.Bottom - h - m, w, h);
            if (pos == "bottomright") return new Rectangle(wa.Right - w - m, wa.Bottom - h - m, w, h);
            return new Rectangle(wa.Right - w - m, wa.Top + m, w, h);
        }

        private void ReassertBounds()
        {
            Rectangle before = Bounds;
            ApplyLayout();
            if (Bounds != before)
            {
                // Re-apply in case DefWindowProc still fought us on size.
                ApplyLayout();
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ReassertBounds();
        }

        /// <summary>
        /// WS_EX_LAYERED must be added after the window exists: creating the window with
        /// that style makes SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE) fail with
        /// ERROR_NOT_ENOUGH_MEMORY (8). WinForms may also reset the style while showing the
        /// form, so it is re-asserted right before every UpdateLayeredWindow call.
        /// </summary>
        private void EnsureLayered()
        {
            int ex = Native.GetWindowLong(Handle, Native.GWL_EXSTYLE);
            if ((ex & (int)Native.WS_EX_LAYERED) != 0) return;

            Native.SetWindowLong(Handle, Native.GWL_EXSTYLE, ex | (int)Native.WS_EX_LAYERED);
            Native.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER
                | Native.SWP_NOACTIVATE | Native.SWP_FRAMECHANGED);
        }

        private void TrySetExclusion()
        {
            if (!_cfg.HideFromCapture || _affinitySet || _affinityTries >= 6) return;
            _affinityTries++;
            _affinitySet = Native.SetWindowDisplayAffinity(Handle, Native.WDA_EXCLUDEFROMCAPTURE);
            int err = Marshal.GetLastWin32Error();
            if (_affinitySet) Log.Info("capture exclusion enabled");
            else Log.Warn("SetWindowDisplayAffinity(EXCLUDEFROMCAPTURE) failed: " + err);
        }

        public void Begin()
        {
            _timer.Start();
            OnTick(null, EventArgs.Empty);
        }

        /// <summary>
        /// config.ini 在磁盘上被修改（Test 工具保存）时热加载尺寸/位置，无需重启服务。
        /// 只有"更新时间戳变新"才触发；读取失败会保留当前配置不动。
        /// </summary>
        private void MaybeReloadConfig()
        {
            if ((DateTime.UtcNow - _cfgNextCheck).TotalSeconds < 2) return;
            _cfgNextCheck = DateTime.UtcNow;

            DateTime stamp = FileStamp(Paths.ConfigFile);
            if (stamp == DateTime.MinValue || stamp <= _cfgStamp) return;
            _cfgStamp = stamp;

            Config reloaded = Config.Load();
            _cfg = reloaded;
            ApplyLayout();
            _lastFlags = 0; // 下一 tick 按新尺寸重新渲染
            Log.Info("config hot-reloaded: width=" + _cfg.Width + " height=" + _cfg.Height
                + " position=" + _cfg.Position + " scaleOverride=" + _cfg.ScaleOverride);
        }

        private static DateTime FileStamp(string path)
        {
            try { return File.GetLastWriteTimeUtc(path); }
            catch { return DateTime.MinValue; }
        }

        private void OnTick(object sender, EventArgs e)
        {
            MaybeReloadConfig();

            NoticeState st;
            string app;
            bool ok = _reader.TryRead(out st, out app);

            bool fresh = false;
            if (ok)
            {
                double age = (DateTime.UtcNow - new DateTime(st.UpdatedTicks, DateTimeKind.Utc)).TotalSeconds;
                fresh = age >= -2 && age < 6;
            }

            uint flags = fresh ? st.Flags : 0;

            // Show only while the camera is occupied.
            bool wantVisible = (flags & StateFlags.Camera) != 0;

            if (!wantVisible)
            {
                if (_shown || Visible)
                {
                    _allowShow = false;
                    Hide();
                }
                _shown = false;
                _lastFlags = 0;
                return;
            }

            bool red = (flags & StateFlags.Red) != 0;

            if (!_shown)
            {
                _allowShow = true;
                Show();
                Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
                    Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
                _shown = true;
                _pushedOnce = false;
                EnsureLayered();
                TrySetExclusion();
                ReassertBounds();
                Log.Info(string.Format("badge shown at {0},{1} {2}x{3} red={4} hideFromCapture={5}",
                    Left, Top, Width, Height, red, _cfg.HideFromCapture));
            }

            if (red || flags != _lastFlags)
            {
                float glow = 1f;
                if (red)
                {
                    double t = (DateTime.UtcNow - _started).TotalSeconds;
                    glow = 0.62f + 0.38f * (float)((Math.Sin(t * 2.6) + 1.0) * 0.5);
                }

                string status = red ? _cfg.StatusRed : _cfg.StatusGreen;
                using (Bitmap bmp = BadgeRenderer.Render(_cfg, _w, _h, red, glow, status))
                {
                    Push(bmp);
                }
                _lastFlags = flags;
            }
        }

        private void Push(Bitmap bmp)
        {
            EnsureLayered();
            IntPtr screenDc = Native.GetDC(IntPtr.Zero);
            IntPtr memDc = IntPtr.Zero;
            IntPtr hBmp = IntPtr.Zero;
            IntPtr oldBmp = IntPtr.Zero;
            try
            {
                memDc = Native.CreateCompatibleDC(screenDc);

                Native.BITMAPINFO bmi = new Native.BITMAPINFO();
                bmi.bmiHeader.biSize = Marshal.SizeOf(typeof(Native.BITMAPINFOHEADER));
                bmi.bmiHeader.biWidth = bmp.Width;
                bmi.bmiHeader.biHeight = -bmp.Height;
                bmi.bmiHeader.biPlanes = 1;
                bmi.bmiHeader.biBitCount = 32;
                bmi.bmiHeader.biCompression = 0;

                IntPtr bits;
                hBmp = Native.CreateDIBSection(memDc, ref bmi, 0, out bits, IntPtr.Zero, 0);
                if (hBmp == IntPtr.Zero)
                {
                    Log.Warn("CreateDIBSection failed: " + Marshal.GetLastWin32Error());
                    return;
                }

                BitmapData data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height),
                    ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    int rowBytes = bmp.Width * 4;
                    byte[] row = new byte[rowBytes];
                    for (int y = 0; y < bmp.Height; y++)
                    {
                        Marshal.Copy(new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride), row, 0, rowBytes);

                        for (int i = 0; i < rowBytes; i += 4)
                        {
                            byte a = row[i + 3];
                            if (a == 0)
                            {
                                row[i] = 0; row[i + 1] = 0; row[i + 2] = 0;
                            }
                            else if (a != 255)
                            {
                                row[i] = (byte)(row[i] * a / 255);
                                row[i + 1] = (byte)(row[i + 1] * a / 255);
                                row[i + 2] = (byte)(row[i + 2] * a / 255);
                            }
                        }

                        Marshal.Copy(row, 0, new IntPtr(bits.ToInt64() + (long)y * rowBytes), rowBytes);
                    }
                }
                finally
                {
                    bmp.UnlockBits(data);
                }

                oldBmp = Native.SelectObject(memDc, hBmp);

                Native.SIZE size = new Native.SIZE(bmp.Width, bmp.Height);
                Native.POINT src = new Native.POINT(0, 0);
                Native.POINT dst = new Native.POINT(Left, Top);
                Native.BLENDFUNCTION blend = new Native.BLENDFUNCTION();
                blend.BlendOp = Native.AC_SRC_OVER;
                blend.BlendFlags = 0;
                blend.SourceConstantAlpha = 255;
                blend.AlphaFormat = Native.AC_SRC_ALPHA;

                if (!Native.UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src,
                        0, ref blend, Native.ULW_ALPHA))
                {
                    Log.Warn("UpdateLayeredWindow failed: " + Marshal.GetLastWin32Error());
                }
                else if (!_pushedOnce)
                {
                    _pushedOnce = true;
                    Log.Info(string.Format(
                        "badge pushed {0}x{1} at {2},{3} (window {4}x{5}, client {6}x{7})",
                        bmp.Width, bmp.Height, dst.X, dst.Y,
                        Width, Height, ClientSize.Width, ClientSize.Height));
                }
            }
            catch (Exception ex)
            {
                Log.Warn("render failed: " + ex.Message);
            }
            finally
            {
                try { if (oldBmp != IntPtr.Zero) Native.SelectObject(memDc, oldBmp); } catch { }
                try { if (hBmp != IntPtr.Zero) Native.DeleteObject(hBmp); } catch { }
                try { if (memDc != IntPtr.Zero) Native.DeleteDC(memDc); } catch { }
                try { if (screenDc != IntPtr.Zero) Native.ReleaseDC(IntPtr.Zero, screenDc); } catch { }
            }
        }
    }
}
