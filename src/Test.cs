using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace SeewoNotice
{
    /// <summary>
    /// 配置与模拟测试工具（Test.exe）。
    ///   无参数   : 打开图形界面，编辑 config.ini 的位置/尺寸/缩放，查看当前状态，模拟绿/红角标。
    ///   --fake X : 无界面模拟模式，向共享内存写入假状态（需管理员，与 SeewoNotice.exe 的 --fake 等效）。
    /// 编译时与 State.cs / Util.cs / Overlay.cs / Native.cs 一起链接成单文件 exe。
    /// 布局说明：所有坐标/字号按系统 DPI（_ui = DpiX/96）缩放；AutoScaleMode 必须为 None，
    /// 否则 WinForms 会按字体倍率再缩放一次导致控件重叠。
    /// </summary>
    internal static class TestApp
    {
        [STAThread]
        private static int Main(string[] args)
        {
            string fake = GetArgValue(args, "--fake");
            if (fake != null)
            {
                return RunFakeHeadless(fake, args);
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new TestForm());
            return 0;
        }

        /// <summary>每 400ms 写一次假状态直到超时；UI 进程读到的就是模拟状态。</summary>
        private static int RunFakeHeadless(string mode, string[] args)
        {
            bool red = string.Equals(mode, "red", StringComparison.OrdinalIgnoreCase);

            int seconds = 15;
            string s = GetArgValue(args, "--seconds");
            int v;
            if (!string.IsNullOrEmpty(s) && int.TryParse(s, out v) && v > 0) seconds = v;

            Log.Info("test fake: begin mode=" + mode + " seconds=" + seconds);

            StateWriter writer = new StateWriter();
            string err;
            if (!writer.Open(out err))
            {
                Log.Error("test fake open failed: " + err);
                return 1;
            }

            NoticeState st = new NoticeState();
            st.Flags = StateFlags.Camera | StateFlags.EtwOk | StateFlags.Seewo;
            if (red) st.Flags |= StateFlags.Mic | StateFlags.Upload | StateFlags.Red;

            DateTime end = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < end)
            {
                writer.Write(st, red ? "media_capture.exe" : "EasiCamera.exe");
                Thread.Sleep(400);
            }

            writer.Dispose();
            Log.Info("test fake: done");
            return 0;
        }

        private static string GetArgValue(string[] args, string name)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("-")) return args[i + 1];
                    return "";
                }
            }
            return null;
        }
    }

    internal sealed class TestForm : Form
    {
        // 缩放选项与下拉框索引一一对应；0 = 自动。
        private static readonly float[] ScaleValues = new float[] { 0f, 1f, 1.25f, 1.5f, 2f, 2.5f, 3f, 4f };
        private static readonly string[] ScaleLabels = new string[]
        {
            "自动(高/1080)",
            "1.0 (1080p)",
            "1.25",
            "1.5",
            "2.0 (4K)",
            "2.5",
            "3.0",
            "4.0"
        };

        private readonly float _ui;               // DPI 缩放系数（96dpi=1.0，150%≈1.5）
        private readonly StateReader _reader = new StateReader();
        private readonly System.Windows.Forms.Timer _stateTimer = new System.Windows.Forms.Timer();

        private Config _previewCfg;

        // 状态区
        private Label _lblService;
        private Label _lblOverlay;
        private Label _lblBadge;
        private Label _lblDetail;

        // 位置区
        private RadioButton _radTL;
        private RadioButton _radTR;
        private RadioButton _radBL;
        private RadioButton _radBR;
        private NumericUpDown _numMargin;

        // 尺寸区
        private NumericUpDown _numWidth;
        private NumericUpDown _numHeight;
        private Label _lblRender;

        // 缩放区
        private ComboBox _cmbScale;
        private Label _lblScaleInfo;

        // 预览
        private PictureBox _picGreen;
        private PictureBox _picRed;

        // 模拟测试
        private RadioButton _radFakeCam;
        private RadioButton _radFakeUp;
        private NumericUpDown _numSeconds;
        private Button _btnFakeGreen;
        private Button _btnFakeRed;
        private Button _btnFakeStop;
        private Label _lblFakeHint;
        private GroupBox _fakeGroup;
        private Process _fakeProc;
        private volatile bool _fakeRunning;

        public TestForm()
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
            {
                float d = 1f;
                try { d = g.DpiX / 96f; } catch { }
                if (d < 1f) d = 1f;
                if (d > 2.5f) d = 2.5f;
                _ui = d;
            }

            Text = "希沃角标测试工具 (Test)";
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.None;   // 坐标已按 DPI 预缩放，禁止二次缩放
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei", 9f * _ui);
            ClientSize = new Size(S(716), S(482));

            BuildStateGroup();
            BuildTestButton();
            BuildPositionGroup();
            BuildSizeGroup();
            BuildScaleGroup();
            BuildPreviewGroup();
            BuildBottomButtons();
            BuildFakeGroup();

            LoadConfigIntoUi();
            RefreshUi();

            _stateTimer.Interval = 1000;
            _stateTimer.Tick += delegate { RefreshState(); };
            _stateTimer.Start();
            RefreshState();
        }

        /// <summary>96dpi 设计坐标 → 实际像素。</summary>
        private int S(float v)
        {
            return (int)Math.Round(v * _ui);
        }

        // ---------------------------------------------------------------- 布局

        /// <summary>建组并直接挂到窗体上（此前漏掉 Controls.Add 导致整组不可见）。</summary>
        private GroupBox NewGroup(string title, int x, int y, int w, int h)
        {
            GroupBox g = new GroupBox();
            g.Text = title;
            g.Bounds = new Rectangle(S(x), S(y), S(w), S(h));
            Controls.Add(g);
            return g;
        }

        private void BuildStateGroup()
        {
            GroupBox g = NewGroup("当前状态", 8, 8, 600, 150);

            _lblService = NewLabel(16, 26, 566);
            _lblOverlay = NewLabel(16, 50, 566);
            _lblBadge = NewLabel(16, 74, 566);
            _lblDetail = NewLabel(16, 98, 566);
            _lblDetail.ForeColor = Color.DimGray;

            g.Controls.AddRange(new Control[]
            {
                _lblService, _lblOverlay, _lblBadge, _lblDetail
            });
        }

        private void BuildTestButton()
        {
            Button btn = new Button();
            btn.Text = "Test";
            btn.Font = new Font("Microsoft YaHei", 12f * _ui, FontStyle.Bold);
            btn.Bounds = new Rectangle(S(616), S(8), S(92), S(150));
            btn.UseVisualStyleBackColor = true;
            btn.Click += delegate { ToggleFakePanel(); };
            Controls.Add(btn);
        }

        private void BuildPositionGroup()
        {
            GroupBox g = NewGroup("显示位置", 8, 166, 220, 130);

            _radTL = NewRadio("左上", 16, 24);
            _radTR = NewRadio("右上", 110, 24);
            _radBL = NewRadio("左下", 16, 50);
            _radBR = NewRadio("右下", 110, 50);
            _radTR.Checked = true; // 默认右上（与旧版行为一致）

            Label lMargin = new Label();
            lMargin.Text = "贴边距离:";
            lMargin.AutoSize = true;
            lMargin.Location = new Point(S(16), S(82));

            _numMargin = NewNum(130, 78, 80, 0, 200, 0);

            g.Controls.AddRange(new Control[] { _radTL, _radTR, _radBL, _radBR, lMargin, _numMargin });
        }

        private void BuildSizeGroup()
        {
            GroupBox g = NewGroup("尺寸 (1080p基准)", 236, 166, 230, 130);

            Label lW = new Label();
            lW.Text = "宽:";
            lW.AutoSize = true;
            lW.Location = new Point(S(16), S(26));
            _numWidth = NewNum(60, 22, 80, 12, 600, 48);

            Label lH = new Label();
            lH.Text = "高:";
            lH.AutoSize = true;
            lH.Location = new Point(S(16), S(54));
            _numHeight = NewNum(60, 50, 80, 8, 600, 20);

            _lblRender = NewLabel(16, 92, 210);
            _lblRender.ForeColor = Color.DimGray;
            _lblRender.AutoEllipsis = true;

            g.Controls.AddRange(new Control[] { lW, _numWidth, lH, _numHeight, _lblRender });
        }

        private void BuildScaleGroup()
        {
            GroupBox g = NewGroup("分辨率适配", 474, 166, 234, 130);

            Label lS = new Label();
            lS.Text = "缩放:";
            lS.AutoSize = true;
            lS.Location = new Point(S(16), S(26));

            _cmbScale = new ComboBox();
            _cmbScale.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbScale.Location = new Point(S(66), S(22));
            _cmbScale.Width = S(158);
            _cmbScale.Items.AddRange(ScaleLabels);
            _cmbScale.SelectedIndex = 0;

            _lblScaleInfo = NewLabel(16, 60, 210);
            _lblScaleInfo.ForeColor = Color.DimGray;
            _lblScaleInfo.Height = S(52);          // 两行文字

            g.Controls.AddRange(new Control[] { lS, _cmbScale, _lblScaleInfo });
        }

        private void BuildPreviewGroup()
        {
            GroupBox g = NewGroup("角标预览 (按当前尺寸实际渲染)", 8, 304, 700, 130);

            _picGreen = NewPreview(16, 24);
            _picRed = NewPreview(360, 24);
            _picGreen.Paint += delegate(object s, PaintEventArgs e) { DrawPreview(e, false); };
            _picRed.Paint += delegate(object s, PaintEventArgs e) { DrawPreview(e, true); };

            g.Controls.Add(_picGreen);
            g.Controls.Add(_picRed);
        }

        private void BuildBottomButtons()
        {
            Button btnSave = new Button();
            btnSave.Text = "保存配置";
            btnSave.Bounds = new Rectangle(S(8), S(442), S(130), S(32));
            btnSave.Click += delegate { SaveConfig(false); };

            Button btnSaveRestart = new Button();
            btnSaveRestart.Text = "保存并重启服务生效";
            btnSaveRestart.Bounds = new Rectangle(S(146), S(442), S(220), S(32));
            btnSaveRestart.Click += delegate { SaveConfig(true); };

            Button btnOpen = new Button();
            btnOpen.Text = "打开配置目录";
            btnOpen.Bounds = new Rectangle(S(374), S(442), S(150), S(32));
            btnOpen.Click += delegate { OpenConfigDir(); };

            Controls.Add(btnSave);
            Controls.Add(btnSaveRestart);
            Controls.Add(btnOpen);
        }

        private void BuildFakeGroup()
        {
            _fakeGroup = NewGroup("模拟测试（Test）", 8, 482, 700, 190);
            _fakeGroup.Visible = false; // 点右上角 Test 按钮展开

            _radFakeCam = new RadioButton();
            _radFakeCam.Text = "Smart_Camera 占用 (→绿色)";
            _radFakeCam.AutoSize = true;
            _radFakeCam.Location = new Point(S(16), S(24));
            _radFakeCam.Checked = true;

            _radFakeUp = new RadioButton();
            _radFakeUp.Text = "Seewo 正在上传 (→红色)";
            _radFakeUp.AutoSize = true;
            _radFakeUp.Location = new Point(S(16), S(50));

            Label lSec = new Label();
            lSec.Text = "时长:";
            lSec.AutoSize = true;
            lSec.Location = new Point(S(16), S(82));
            _numSeconds = NewNum(62, 78, 70, 5, 300, 15);

            Label lSecUnit = new Label();
            lSecUnit.Text = "秒";
            lSecUnit.AutoSize = true;
            lSecUnit.Location = new Point(S(140), S(82));

            _btnFakeGreen = new Button();
            _btnFakeGreen.Text = "绿色测试";
            _btnFakeGreen.Bounds = new Rectangle(S(16), S(108), S(130), S(34));
            _btnFakeGreen.Click += delegate { StartFake(false); };

            _btnFakeRed = new Button();
            _btnFakeRed.Text = "红色测试";
            _btnFakeRed.Bounds = new Rectangle(S(156), S(108), S(130), S(34));
            _btnFakeRed.Click += delegate { StartFake(true); };

            _btnFakeStop = new Button();
            _btnFakeStop.Text = "停止模拟并恢复服务";
            _btnFakeStop.Bounds = new Rectangle(S(296), S(108), S(200), S(34));
            _btnFakeStop.Enabled = false;
            _btnFakeStop.Click += delegate { StopFake(); };

            _lblFakeHint = new Label();
            _lblFakeHint.Text = "流程：自动停服务 → 写入模拟状态（角标进程不重启）→ 结束/停止后自动恢复服务。\n"
                + "模拟需管理员权限（目标机静默提权）；模拟中关闭本工具也会自动恢复服务。";
            _lblFakeHint.ForeColor = Color.DimGray;
            _lblFakeHint.Bounds = new Rectangle(S(16), S(150), S(660), S(34));

            _fakeGroup.Controls.AddRange(new Control[]
            {
                _radFakeCam, _radFakeUp, lSec, _numSeconds, lSecUnit,
                _btnFakeGreen, _btnFakeRed, _btnFakeStop, _lblFakeHint
            });
        }

        private void ToggleFakePanel()
        {
            bool opening = !_fakeGroup.Visible;
            _fakeGroup.Visible = opening;
            ClientSize = new Size(S(716), opening ? S(684) : S(482));
        }

        // ---------------------------------------------------------------- 控件工厂

        private Label NewLabel(int x, int y, int w)
        {
            Label l = new Label();
            l.AutoSize = false;
            l.Bounds = new Rectangle(S(x), S(y), S(w), S(20));
            return l;
        }

        private RadioButton NewRadio(string text, int x, int y)
        {
            RadioButton r = new RadioButton();
            r.Text = text;
            r.AutoSize = true;
            r.Location = new Point(S(x), S(y));
            return r;
        }

        private NumericUpDown NewNum(int x, int y, int w, int min, int max, int value)
        {
            NumericUpDown n = new NumericUpDown();
            n.Location = new Point(S(x), S(y));
            n.Width = S(w);
            n.Minimum = min;
            n.Maximum = max;
            n.Value = value;
            return n;
        }

        private PictureBox NewPreview(int x, int y)
        {
            PictureBox p = new PictureBox();
            p.Bounds = new Rectangle(S(x), S(y), S(324), S(84));
            p.BackColor = Color.FromArgb(24, 24, 28);
            return p;
        }

        // ---------------------------------------------------------------- 数据绑定

        private void LoadConfigIntoUi()
        {
            Config cfg = Config.Load();

            if (cfg.Position == "topleft") _radTL.Checked = true;
            else if (cfg.Position == "bottomleft") _radBL.Checked = true;
            else if (cfg.Position == "bottomright") _radBR.Checked = true;
            else _radTR.Checked = true;

            _numMargin.Value = ClampToNum(_numMargin, cfg.Margin);
            _numWidth.Value = ClampToNum(_numWidth, cfg.Width);
            _numHeight.Value = ClampToNum(_numHeight, cfg.Height);

            int idx = 0;
            for (int i = 1; i < ScaleValues.Length; i++)
            {
                if (Math.Abs(ScaleValues[i] - cfg.ScaleOverride) < 0.01f) { idx = i; break; }
            }
            _cmbScale.SelectedIndex = idx;
        }

        private static decimal ClampToNum(NumericUpDown n, int v)
        {
            if (v < n.Minimum) return n.Minimum;
            if (v > n.Maximum) return n.Maximum;
            return v;
        }

        private string SelectedPosition()
        {
            if (_radTL.Checked) return "topleft";
            if (_radBL.Checked) return "bottomleft";
            if (_radBR.Checked) return "bottomright";
            return "topright";
        }

        private float SelectedScale()
        {
            int i = _cmbScale.SelectedIndex;
            if (i < 0 || i >= ScaleValues.Length) return 0f;
            return ScaleValues[i];
        }

        /// <summary>UI 当前设置构造的预览配置（只影响预览图，不落盘）。</summary>
        private Config PreviewConfig()
        {
            if (_previewCfg == null) _previewCfg = Config.Load();
            _previewCfg.Position = SelectedPosition();
            _previewCfg.Margin = (int)_numMargin.Value;
            _previewCfg.Width = (int)_numWidth.Value;
            _previewCfg.Height = (int)_numHeight.Value;
            _previewCfg.ScaleOverride = SelectedScale();
            _previewCfg.ShowResolution = false;
            return _previewCfg;
        }

        private void RefreshUi()
        {
            Config c = PreviewConfig();

            float s = Screen.PrimaryScreen.Bounds.Height / 1080f;
            if (s < 1f) s = 1f;
            if (s > 4f) s = 4f;
            if (c.ScaleOverride > 0f) s = c.ScaleOverride;

            int w = (int)Math.Round(c.Width * s);
            int h = (int)Math.Round(c.Height * s);
            _lblRender.Text = "实际: " + w + "x" + h + " px";

            int w4 = (int)Math.Round(c.Width * 2160f / 1080f);
            int h4 = (int)Math.Round(c.Height * 2160f / 1080f);
            _lblScaleInfo.Text = "1080p: " + c.Width + "x" + c.Height
                + "\n4K: " + w4 + "x" + h4;

            _picGreen.Invalidate();
            _picRed.Invalidate();
        }

        private void DrawPreview(PaintEventArgs e, bool red)
        {
            try
            {
                Config c = PreviewConfig();
                using (Bitmap bmp = BadgeRenderer.Render(c, c.Width, c.Height, red, 1f,
                    red ? c.StatusRed : c.StatusGreen))
                {
                    float fit = Math.Min(
                        (float)_picGreen.ClientSize.Width / bmp.Width,
                        (float)_picGreen.ClientSize.Height / bmp.Height);
                    if (fit > 4f) fit = 4f;

                    int w = Math.Max(1, (int)Math.Round(bmp.Width * fit));
                    int h = Math.Max(1, (int)Math.Round(bmp.Height * fit));
                    Rectangle dst = new Rectangle(
                        (_picGreen.ClientSize.Width - w) / 2,
                        (_picGreen.ClientSize.Height - h) / 2, w, h);

                    e.Graphics.Clear(Color.FromArgb(24, 24, 28));
                    e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                    e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
                    e.Graphics.DrawImage(bmp, dst);
                }
            }
            catch { }
        }

        // ---------------------------------------------------------------- 状态显示

        private void RefreshState()
        {
            string svcText = "未安装";
            try
            {
                using (ServiceController sc = new ServiceController("SeewoCameraNotice"))
                {
                    ServiceControllerStatus st = sc.Status;
                    if (st == ServiceControllerStatus.Running) svcText = "运行中";
                    else if (st == ServiceControllerStatus.Stopped) svcText = "已停止";
                    else svcText = st.ToString();
                }
            }
            catch { }

            int uiCount = 0;
            int uiSession = -1;
            try
            {
                Process[] ps = Process.GetProcessesByName("SeewoNotice");
                for (int i = 0; i < ps.Length; i++)
                {
                    try
                    {
                        if (ps[i].SessionId != 0) { uiCount++; uiSession = ps[i].SessionId; }
                    }
                    catch { }
                    finally { try { ps[i].Dispose(); } catch { } }
                }
            }
            catch { }

            string badgeText;
            string detail;
            try
            {
                NoticeState st;
                string app;
                bool ok = _reader.TryRead(out st, out app);
                if (!ok)
                {
                    badgeText = "无状态（服务未运行或共享内存未创建）";
                    detail = "";
                }
                else
                {
                    double age = (DateTime.UtcNow - new DateTime(st.UpdatedTicks, DateTimeKind.Utc)).TotalSeconds;
                    bool fresh = age >= -2 && age < 6;
                    uint f = fresh ? st.Flags : 0;

                    if (!fresh) badgeText = "状态已过期 " + (int)age + "s（服务可能已停止）";
                    else if ((f & StateFlags.Camera) == 0) badgeText = "隐藏（摄像头未被占用）";
                    else if ((f & StateFlags.Red) != 0) badgeText = "红色";
                    else badgeText = "绿色";

                    detail = DecodeFlags(st.Flags)
                        + "  camPid=" + st.CamPid
                        + "  micPid=" + st.MicPid
                        + "  upPid=" + st.UpPid
                        + "  upBps=" + st.UpBps + "B/s"
                        + (string.IsNullOrEmpty(app) ? "" : "  app=" + app)
                        + (_fakeRunning ? "  [模拟中]" : "");
                }
            }
            catch (Exception ex)
            {
                badgeText = "读取失败";
                detail = ex.Message;
            }

            _lblService.Text = "服务: " + svcText;
            _lblOverlay.Text = "角标进程: " + (uiCount > 0 ? uiCount + " 个 (会话 " + uiSession + ")" : "未运行");
            _lblBadge.Text = "角标: " + badgeText;
            _lblDetail.Text = detail;
        }

        private static string DecodeFlags(uint f)
        {
            StringBuilder sb = new StringBuilder();
            if ((f & StateFlags.Camera) != 0) sb.Append("摄像头 ");
            if ((f & StateFlags.Mic) != 0) sb.Append("麦克风 ");
            if ((f & StateFlags.Upload) != 0) sb.Append("上传 ");
            if ((f & StateFlags.Seewo) != 0) sb.Append("seewo进程 ");
            if ((f & StateFlags.EtwOk) != 0) sb.Append("ETW ");
            if ((f & StateFlags.Red) != 0) sb.Append("红色 ");
            if (sb.Length == 0) return "flags=0";
            return sb.ToString().TrimEnd();
        }

        // ---------------------------------------------------------------- 保存/应用

        private void SaveConfig(bool restartService)
        {
            try
            {
                Config cfg = Config.Load();
                cfg.Position = SelectedPosition();
                cfg.Margin = (int)_numMargin.Value;
                cfg.Width = (int)_numWidth.Value;
                cfg.Height = (int)_numHeight.Value;
                cfg.ScaleOverride = SelectedScale();
                cfg.Save();

                if (!restartService)
                {
                    MessageBox.Show(this,
                        "配置已保存: " + Paths.ConfigFile
                        + "\n尺寸/位置/缩放会被角标自动热加载（约 2 秒内生效）；"
                        + "\n检测参数（pollMs / 阈值等）需重启服务才生效。",
                        "已保存", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }

                DialogResult dr = MessageBox.Show(this,
                    "将重启服务并重建角标进程（角标会闪一下，约 3 秒）。继续？",
                    "确认", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
                if (dr != DialogResult.OK) return;

                Elevated("sc stop SeewoCameraNotice & taskkill /f /im SeewoNotice.exe"
                    + " & timeout /t 2 /nobreak >nul & sc start SeewoCameraNotice");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "保存失败: " + ex.Message, "错误",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void OpenConfigDir()
        {
            try
            {
                string dir = Path.GetDirectoryName(Paths.ConfigFile);
                if (!string.IsNullOrEmpty(dir)) Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch { }
        }

        // ---------------------------------------------------------------- 模拟测试

        private void StartFake(bool red)
        {
            if (_fakeRunning)
            {
                MessageBox.Show(this, "已有模拟在运行，请先点\"停止模拟并恢复服务\"。",
                    "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            // 1) 先停服务（失败不影响：目标机可能尚未安装），避免真实状态每 400ms 覆盖模拟状态。
            Elevated("sc stop SeewoCameraNotice");
            Thread.Sleep(500);

            // 2) 提权运行自身的无界面模拟模式（写共享内存需要管理员）。
            string self = Application.ExecutablePath;
            string args = "--fake " + (red ? "red" : "green") + " --seconds " + (int)_numSeconds.Value;
            ProcessStartInfo psi = new ProcessStartInfo(self, args);
            psi.Verb = "runas";
            psi.UseShellExecute = true;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            psi.CreateNoWindow = true;

            try
            {
                _fakeProc = Process.Start(psi);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "模拟启动失败（提权被取消或拒绝）: " + ex.Message,
                    "错误", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _fakeRunning = true;
            SetFakeButtons();

            // 3) 等模拟进程退出后恢复服务。非后台线程：即使工具被提前关掉也会把服务拉回来。
            Process proc = _fakeProc;
            Thread watcher = new Thread(delegate()
            {
                try { proc.WaitForExit(); }
                catch { }
                Elevated("sc start SeewoCameraNotice");
                try
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        _fakeRunning = false;
                        SetFakeButtons();
                        RefreshState();
                    });
                }
                catch { }
            });
            watcher.IsBackground = false;
            watcher.Start();

            Log.Info("test fake: launched mode=" + (red ? "red" : "green"));
        }

        private void StopFake()
        {
            try
            {
                if (_fakeProc != null && !_fakeProc.HasExited)
                {
                    Elevated("taskkill /f /pid " + _fakeProc.Id + " & sc start SeewoCameraNotice");
                }
                else
                {
                    Elevated("sc start SeewoCameraNotice");
                }
            }
            catch { }
        }

        private void SetFakeButtons()
        {
            _btnFakeGreen.Enabled = !_fakeRunning;
            _btnFakeRed.Enabled = !_fakeRunning;
            _btnFakeStop.Enabled = _fakeRunning;
        }

        /// <summary>以管理员权限静默执行一条 cmd 命令（目标机 UAC 配置为不提示）。</summary>
        private static bool Elevated(string command)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c " + command);
                psi.Verb = "runas";
                psi.UseShellExecute = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                psi.CreateNoWindow = true;
                Process.Start(psi);
                return true;
            }
            catch
            {
                return false;
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            // 直接关闭工具时兜底：仅当模拟还在跑才需要收尾（watcher 线程也会兜底恢复服务）。
            if (_fakeRunning) StopFake();
            base.OnFormClosed(e);
        }
    }
}
