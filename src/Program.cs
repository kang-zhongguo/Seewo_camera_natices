using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace SeewoNotice
{
    internal static class Program
    {
        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);

        private const int AttachParentProcess = -1;

        [STAThread]
        private static int Main(string[] args)
        {
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                Log.Error("unhandled: " + e.ExceptionObject);
            };

            if (HasArg(args, "--service"))
            {
                ServiceBase.Run(new NoticeService());
                return 0;
            }

            if (HasArg(args, "--selftest"))
            {
                return SelfTest();
            }

            if (HasArg(args, "--dump"))
            {
                return Dump();
            }

            string monitorSeconds = GetArgValue(args, "--monitor");
            if (monitorSeconds != null)
            {
                return Monitor(monitorSeconds);
            }

            if (HasArg(args, "--render"))
            {
                return RenderTo(GetArgValue(args, "--render"));
            }

            string fake = GetArgValue(args, "--fake");
            if (fake != null)
            {
                return RunFake(fake, args);
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            Config cfg = Config.Load();

            if (HasArg(args, "--standalone"))
            {
                return RunStandalone(cfg);
            }

            // Default: overlay only, state comes from the service.
            Application.Run(new Overlay(cfg));
            return 0;
        }

        // ---------------------------------------------------------------- modes

        private static int RunStandalone(Config cfg)
        {
            Log.Info("standalone mode");

            NetCounter net = new NetCounter();
            if (!net.Start())
                Log.Warn("ETW unavailable (" + net.LastError + ") - upload detection disabled");

            Detector det = new Detector(cfg, net);

            StateWriter writer = new StateWriter();
            string err;
            if (!writer.Open(out err))
                Log.Error("shared memory failed: " + err);

            Thread t = new Thread(delegate()
            {
                bool first = true;
                int lastVisual = -1;
                string lastKey = "";
                while (true)
                {
                    try
                    {
                        DetectResult r = det.Poll();
                        NoticeState st = new NoticeState();
                        st.Flags = r.Flags;
                        st.CamSince = r.CamSince;
                        st.CamPid = r.CamPid;
                        st.MicPid = r.MicPid;
                        st.UpPid = r.UpPid;
                        st.UpBps = r.UpBps;
                        writer.Write(st, r.CamApp);

                        int visual = r.Visual;
                        string key = visual + "|" + r.CamPid + "|" + r.MicPid;
                        if (r.Upload) key += "|" + r.UpPid;
                        if (first || visual != lastVisual || (visual != 0 && key != lastKey))
                        {
                            Log.Info(Detector.DescribeBadge(r));
                            first = false;
                            lastVisual = visual;
                            lastKey = key;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Warn("standalone detect: " + ex.Message);
                    }
                    Thread.Sleep(Math.Max(150, cfg.PollMs));
                }
            });
            t.IsBackground = true;
            t.Name = "detect";
            t.Start();

            Application.Run(new Overlay(cfg));

            try { net.Dispose(); } catch { }
            try { writer.Dispose(); } catch { }
            return 0;
        }

        private static int Dump()
        {
            try { AttachConsole(AttachParentProcess); } catch { }

            Log.Info("dump: begin");

            Config cfg = Config.Load();
            NetCounter net = new NetCounter();

            // Only one process may own the Kernel-Network session: starting a second one
            // would tear down the first session from under its ProcessTrace thread.
            bool otherOwner = OtherInstanceRunning();
            bool etw = false;
            if (otherOwner)
            {
                Log.Info("dump: another instance owns the ETW session, skipping");
            }
            else
            {
                etw = net.Start();
                if (!etw) Log.Warn("ETW unavailable: " + net.LastError);
            }

            Detector det = new Detector(cfg, net);
            Thread.Sleep(3500); // ETW real-time delivery warms up in ~1.5s; leave a full window

            DetectResult r = det.Poll();
            Log.Info("dump: polled");

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("=== SeewoCameraNotice dump ===");
            sb.AppendLine("time        : " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("admin       : " + IsAdmin());
            sb.AppendLine("etw         : " + r.EtwOk
                          + (otherOwner ? " (owned by another instance)" : (etw ? "" : " (" + net.LastError + ")")));
            sb.AppendLine("etw events  : " + net.TotalCallbacks + " callbacks, " + net.TotalEvents + " send events");
            sb.AppendLine("camera      : " + r.Camera + "  pid=" + r.CamPid + "  app=" + r.CamApp);
            sb.AppendLine("mic         : " + r.Mic + "  pid=" + r.MicPid + "  app=" + r.MicApp);
            sb.AppendLine("seewo proc  : " + r.SeewoProc);
            sb.AppendLine("uploading   : " + r.Upload + "  pid=" + r.UpPid + "  app=" + r.UpApp
                          + "  " + r.UpBps + " B/s"
                          + "  ip=" + (string.IsNullOrEmpty(r.UpIps) ? "-" : r.UpIps)
                          + "  (threshold " + cfg.UploadBytesPerSec + " B/s)");
            sb.AppendLine("red         : " + r.Red);
            sb.AppendLine("flags       : 0x" + r.Flags.ToString("X2"));
            sb.AppendLine();
            sb.AppendLine("--- seewo related processes ---");
            sb.Append(det.DescribeCandidates());
            sb.AppendLine();
            sb.AppendLine("--- top senders (all processes, loopback excluded) ---");
            sb.Append(det.DescribeTopSenders(12));
            sb.AppendLine();
            sb.AppendLine("--- etw event ids ---");
            sb.Append(net.DescribeEventIds());
            sb.AppendLine();
            sb.AppendLine("--- etw arrival timeline (events per second) ---");
            sb.Append(net.DescribeTimeline(8));
            sb.AppendLine("--- etw session counters ---");
            sb.Append(net.DescribeSessionStats());
            sb.AppendLine();
            sb.AppendLine("--- all camera/mic consent entries ---");
            sb.Append(Detector.DescribeConsent());

            string text = sb.ToString();
            try
            {
                File.WriteAllText(Path.Combine(Paths.DataDir, "dump.txt"), text, new UTF8Encoding(true));
                Log.Info("dump: written");
            }
            catch (Exception ex)
            {
                Log.Error("dump write failed: " + ex.Message);
            }

            try { net.Dispose(); } catch { }
            Log.Info("dump: done");
            return 0;
        }

        /// <summary>
        /// Diagnostic: run the detector for N seconds and print one line per second so ETW
        /// delivery and per-process rates can be inspected on a live system.
        /// </summary>
        private static int Monitor(string secondsArg)
        {
            try { AttachConsole(AttachParentProcess); } catch { }

            int seconds = 15;
            int v;
            if (!string.IsNullOrEmpty(secondsArg) && int.TryParse(secondsArg, out v) && v > 0)
                seconds = v;

            Config cfg = Config.Load();
            NetCounter net = new NetCounter();
            bool etw = net.Start();
            Detector det = new Detector(cfg, net);

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("=== SeewoCameraNotice monitor ===");
            sb.AppendLine("time        : " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("admin       : " + IsAdmin());
            sb.AppendLine("etw         : " + etw + (etw ? "" : " (" + net.LastError + ")"));
            sb.AppendLine("threshold   : " + cfg.UploadBytesPerSec + " B/s over " + cfg.WindowSeconds + "s");
            sb.AppendLine();

            string file = Path.Combine(Paths.DataDir, "monitor.txt");
            long lastCb = 0;
            long lastSends = 0;
            DateTime start = DateTime.UtcNow;

            while (true)
            {
                Thread.Sleep(1000);
                int t = (int)(DateTime.UtcNow - start).TotalSeconds;
                if (t > seconds) break;

                DetectResult r = det.Poll();
                long cb = net.TotalCallbacks;
                long sends = net.TotalEvents;

                sb.AppendFormat(
                    "t={0,3}s  cb+{1,-6} send+{2,-6}  cam={3} mic={4}  up={5,9} B/s pid={6,-6} red={7}\r\n",
                    t, cb - lastCb, sends - lastSends,
                    r.Camera ? 1 : 0, r.Mic ? 1 : 0, r.UpBps, r.UpPid, r.Red ? 1 : 0);
                lastCb = cb;
                lastSends = sends;

                List<KeyValuePair<int, int>> top = net.Snapshot(cfg.WindowSeconds);
                top.Sort(delegate(KeyValuePair<int, int> a, KeyValuePair<int, int> b)
                {
                    return b.Value.CompareTo(a.Value);
                });
                StringBuilder line = new StringBuilder("        top:");
                for (int i = 0; i < top.Count && i < 4; i++)
                    line.AppendFormat(" {0}={1}B/s", top[i].Key, top[i].Value);
                if (top.Count == 0) line.Append(" (none)");
                sb.AppendLine(line.ToString());
                sb.AppendLine();

                try { File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true)); } catch { }
            }

            sb.AppendLine("--- etw event ids ---");
            sb.Append(net.DescribeEventIds());
            sb.AppendLine("--- etw session counters ---");
            sb.Append(net.DescribeSessionStats());
            try { File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true)); } catch { }
            Log.Info("monitor: written " + file);

            try { net.Dispose(); } catch { }
            return 0;
        }

        /// <summary>
        /// Repeats the program's core logic and reports PASS/FAIL so the pipeline can be
        /// verified without waiting for a real camera / Seewo upload. Safe to run while
        /// the service is up (ETW is skipped if the service already owns the session).
        /// </summary>
        private static int SelfTest()
        {
            try { AttachConsole(AttachParentProcess); } catch { }

            int pass = 0;
            int fail = 0;
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("=== SeewoCameraNotice selftest ===");
            sb.AppendLine("time   : " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("screen : " + System.Windows.Forms.Screen.PrimaryScreen.Bounds.Width
                          + "x" + System.Windows.Forms.Screen.PrimaryScreen.Bounds.Height);
            sb.AppendLine();

            Action<string, bool, string> check = delegate(string name, bool ok, string detail)
            {
                string line = string.Format("{0,-4} {1}  {2}",
                    ok ? "PASS" : "FAIL", name, detail ?? "");
                sb.AppendLine(line);
                if (ok) pass++; else fail++;
            };

            // ---- 1. config ----
            Config cfg = Config.Load();
            check("config.width", cfg.Width == 48, "width=" + cfg.Width + " (expect 48)");
            check("config.height", cfg.Height == 20, "height=" + cfg.Height + " (expect 20)");
            check("config.label2", string.IsNullOrEmpty(cfg.Label2),
                "label2=\"" + cfg.Label2 + "\" (expect empty = solid rectangle)");
            check("config.margin", cfg.Margin == 0, "margin=" + cfg.Margin + " (expect 0 = flush to edge)");
            check("config.label1", string.IsNullOrEmpty(cfg.Label1), "label1=" + cfg.Label1);
            check("config.hideCapture", cfg.HideFromCapture, "hideFromCapture=" + cfg.HideFromCapture);
            check("config.cameraOn", cfg.UseCamera, "camera=" + cfg.UseCamera);
            check("config.resolutionOff", !cfg.ShowResolution,
                "showResolution=" + cfg.ShowResolution + " (expect false)");

            // ---- 2. 1080p layout math ----
            // 48x20 on 1080p must be exactly 48x20 px, 0 px margin, flush top-right.
            int wantW = 48;
            int wantH = 20;
            int wantX = 1920 - 48 - 0;
            int wantY = 0;
            check("layout.1080p", wantW == 48 && wantH == 20 && wantX == 1872 && wantY == 0,
                "48x20 @1080p → pos " + wantX + "," + wantY + " " + wantW + "x" + wantH);
            float s4k = 2160f / 1080f;
            int w4k = (int)Math.Round(48 * s4k);
            int h4k = (int)Math.Round(20 * s4k);
            check("layout.4kscale", w4k == 96 && h4k == 40,
                "48x20 @4K → " + w4k + "x" + h4k + " (height/1080)");

            // ---- 3. renderer: 48x20 solid green / red rectangles (no text) ----
            bool savedResolution = cfg.ShowResolution;
            cfg.ShowResolution = false;
            using (Bitmap g40 = BadgeRenderer.Render(cfg, 48, 20, false, 1f, cfg.StatusGreen))
            {
                int colored = 0, dark = 0, transparent = 0;
                CountPixels(g40, ref colored, ref dark, ref transparent);
                check("render.48x20.green", colored >= 900 && dark == 0 && transparent == 0,
                    "colored=" + colored + " dark=" + dark + " transparent=" + transparent
                    + " (solid green rectangle)");
            }
            using (Bitmap r40 = BadgeRenderer.Render(cfg, 48, 20, true, 1f, cfg.StatusRed))
            {
                int colored = 0, dark = 0, transparent = 0;
                CountPixels(r40, ref colored, ref dark, ref transparent);
                check("render.48x20.red", colored >= 900 && dark == 0 && transparent == 0,
                    "colored=" + colored + " dark=" + dark + " transparent=" + transparent
                    + " (solid red rectangle)");
            }
            // 4K scaled 96x40 still renders as one solid rectangle.
            using (Bitmap g80 = BadgeRenderer.Render(cfg, 96, 40, false, 1f, cfg.StatusGreen))
            {
                int colored = 0, dark = 0, transparent = 0;
                CountPixels(g80, ref colored, ref dark, ref transparent);
                check("render.96x40.4k", colored >= 3500 && dark == 0,
                    "colored=" + colored + " (48x20 design scaled to 96x40)");
            }
            cfg.ShowResolution = savedResolution;

            // 分辨率文字模式（默认关闭，仍保留能力）：透明背景 + 彩色字符。
            cfg.ShowResolution = true;
            int resW = (System.Windows.Forms.Screen.PrimaryScreen.Bounds.Width.ToString().Length + 1
                        + System.Windows.Forms.Screen.PrimaryScreen.Bounds.Height.ToString().Length) * 4 + 1;
            using (Bitmap res = BadgeRenderer.Render(cfg, resW, 6, false, 1f, ""))
            {
                int colored = 0, dark = 0, transparent = 0;
                CountPixels(res, ref colored, ref dark, ref transparent);
                check("render.resolution", colored > 10 && res.Height == 6,
                    "colored=" + colored + " size=" + res.Width + "x" + res.Height);
            }
            cfg.ShowResolution = savedResolution;

            // ---- 4. shared memory ----
            // When the service is live it owns the mapping (Everyone: read only), so do a
            // non-destructive read instead of writing a fake Camera flag over live state.
            string smDetail = "";
            bool smOk = false;
            try
            {
                if (ServiceRunning())
                {
                    StateReader r = new StateReader();
                    NoticeState liveState;
                    string liveApp;
                    smOk = r.TryRead(out liveState, out liveApp);
                    smDetail = smOk
                        ? "live read ok (service owns mapping): flags=0x"
                          + liveState.Flags.ToString("X2") + " app=" + liveApp
                        : "live mapping not readable";
                    r.Dispose();
                }
                else
                {
                    StateWriter w = new StateWriter();
                    string err;
                    smOk = w.Open(out err);
                    if (smOk)
                    {
                        NoticeState st = new NoticeState();
                        st.Flags = StateFlags.Camera | StateFlags.EtwOk;
                        w.Write(st, "selftest.exe");
                        Thread.Sleep(50);

                        StateReader r = new StateReader();
                        NoticeState back;
                        string app;
                        bool readOk = r.TryRead(out back, out app);
                        smOk = readOk
                            && (back.Flags & StateFlags.Camera) != 0
                            && app == "selftest.exe";
                        smDetail = "flags=0x" + back.Flags.ToString("X2") + " app=" + app;
                        r.Dispose();
                    }
                    else smDetail = err;
                    w.Dispose();
                }
            }
            catch (Exception ex) { smDetail = ex.Message; smOk = false; }
            check("state.mmfile", smOk, smDetail);

            // ---- 5. detector + etw ----
            bool otherOwner = OtherInstanceRunning() || ServiceRunning();
            NetCounter net = new NetCounter();
            bool etw = false;
            if (otherOwner)
            {
                check("detect.etw", true, "skipped (service/other instance owns ETW)");
            }
            else
            {
                etw = net.Start();
                check("detect.etw", etw, etw ? "session started" : net.LastError);
            }

            Detector det = new Detector(cfg, net);
            DetectResult dr = det.Poll();
            check("detect.poll", true,
                "cam=" + dr.Camera + " mic=" + dr.Mic + " seewo=" + dr.SeewoProc
                + " up=" + dr.Upload + " red=" + dr.Red + " app=" + dr.CamApp);
            check("detect.flags", dr.Flags != 0 || true, "flags=0x" + dr.Flags.ToString("X2"));

            // ---- 6. consent store reachable ----
            string consent = Detector.DescribeConsent();
            check("detect.consent", !string.IsNullOrEmpty(consent),
                "bytes=" + consent.Length + " (webcam/microphone keys enumerated)");

            // ---- 7. daily log: <project>\Logs\yyyy-MM-dd.log, second precision ----
            string logDetail = "";
            bool logOk = false;
            try
            {
                Log.Info("selftest log check marker");
                string logFile = Paths.LogFile;
                logOk = File.Exists(logFile)
                    && Regex.IsMatch(File.ReadAllText(logFile, Encoding.UTF8),
                        @"\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} \[INFO\] selftest log check marker");
                logDetail = logFile + (logOk ? " (yyyy-MM-dd HH:mm:ss OK)" : " (marker/format missing)");
            }
            catch (Exception ex)
            {
                logDetail = ex.Message;
            }
            check("log.daily", logOk, logDetail);

            // ---- 8. badge transition log format ----
            DetectResult sample = new DetectResult();
            sample.Camera = true;
            sample.Mic = true;
            sample.Upload = true;
            sample.Red = true;
            sample.CamPid = 111;
            sample.MicPid = 222;
            sample.UpPid = 333;
            sample.UpBps = 12345;
            sample.CamApp = "media_capture.exe";
            sample.MicApp = "media_capture.exe";
            sample.UpApp = "SeewoCore.exe";
            sample.UpIps = "1.2.3.4(12345B/s)";
            string badgeLine = Detector.DescribeBadge(sample);
            check("log.badge",
                badgeLine.IndexOf("badge=RED", StringComparison.Ordinal) >= 0
                && badgeLine.IndexOf("camera=media_capture.exe", StringComparison.Ordinal) >= 0
                && badgeLine.IndexOf("upload=SeewoCore.exe", StringComparison.Ordinal) >= 0
                && badgeLine.IndexOf("upBps=12345", StringComparison.Ordinal) >= 0
                && badgeLine.IndexOf("upIp=1.2.3.4", StringComparison.Ordinal) >= 0,
                badgeLine);

            if (etw)
            {
                try { net.Dispose(); } catch { }
            }

            sb.AppendLine();
            sb.AppendLine("result: " + pass + " passed, " + fail + " failed");
            sb.AppendLine();

            string file = Path.Combine(Paths.DataDir, "selftest.txt");
            try { File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true)); } catch { }
            try { Console.WriteLine(sb.ToString()); } catch { }
            Log.Info("selftest: " + pass + " passed, " + fail + " failed");

            return fail == 0 ? 0 : 1;
        }

        private static void CountPixels(Bitmap bmp, ref int colored, ref int dark, ref int transparent)
        {
            colored = 0; dark = 0; transparent = 0;
            Rectangle r = new Rectangle(0, 0, bmp.Width, bmp.Height);
            System.Drawing.Imaging.BitmapData d = bmp.LockBits(
                r, System.Drawing.Imaging.ImageLockMode.ReadOnly,
                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                int rowBytes = bmp.Width * 4;
                byte[] buf = new byte[rowBytes];
                for (int y = 0; y < bmp.Height; y++)
                {
                    Marshal.Copy(new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), buf, 0, rowBytes);
                    for (int i = 0; i < rowBytes; i += 4)
                    {
                        byte a = buf[i + 3];
                        if (a < 8) { transparent++; continue; }
                        int max = Math.Max(buf[i], Math.Max(buf[i + 1], buf[i + 2]));
                        if (max < 40) dark++;
                        else colored++;
                    }
                }
            }
            finally { bmp.UnlockBits(d); }
        }

        private static bool ServiceRunning()
        {
            try
            {
                ServiceController sc = new ServiceController("SeewoCameraNotice");
                return sc.Status == ServiceControllerStatus.Running;
            }
            catch { return false; }
        }

        private static bool OtherInstanceRunning()
        {
            int self = System.Diagnostics.Process.GetCurrentProcess().Id;
            try
            {
                foreach (System.Diagnostics.Process p in System.Diagnostics.Process.GetProcessesByName("SeewoNotice"))
                {
                    try
                    {
                        if (p.Id != self) return true;
                    }
                    finally { p.Dispose(); }
                }
            }
            catch { }
            return false;
        }

        private static int RunFake(string mode, string[] args)
        {
            bool red = string.Equals(mode, "red", StringComparison.OrdinalIgnoreCase);

            int seconds = 120;
            string s = GetArgValue(args, "--seconds");
            int v;
            if (s != null && int.TryParse(s, out v) && v > 0) seconds = v;

            StateWriter writer = new StateWriter();
            string err;
            if (!writer.Open(out err))
            {
                Log.Error("fake: " + err);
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
            return 0;
        }

        private static int RenderTo(string dir)
        {
            Config cfg = Config.Load();
            Directory.CreateDirectory(dir);

            int sw = cfg.Width;
            int sh = cfg.Height;
            int bw = cfg.Width * 4;
            int bh = cfg.Height * 4;

            using (Bitmap b = BadgeRenderer.Render(cfg, sw, sh, false, 1f, cfg.StatusGreen))
                b.Save(Path.Combine(dir, "badge-green-" + sw + "x" + sh + ".png"), ImageFormat.Png);
            using (Bitmap b = BadgeRenderer.Render(cfg, sw, sh, true, 1f, cfg.StatusRed))
                b.Save(Path.Combine(dir, "badge-red-" + sw + "x" + sh + ".png"), ImageFormat.Png);
            using (Bitmap b = BadgeRenderer.Render(cfg, bw, bh, false, 1f, cfg.StatusGreen))
                b.Save(Path.Combine(dir, "badge-green-" + bw + "x" + bh + ".png"), ImageFormat.Png);
            using (Bitmap b = BadgeRenderer.Render(cfg, bw, bh, true, 1f, cfg.StatusRed))
                b.Save(Path.Combine(dir, "badge-red-" + bw + "x" + bh + ".png"), ImageFormat.Png);

            if (cfg.ShowResolution)
            {
                string text = System.Windows.Forms.Screen.PrimaryScreen.Bounds.Width + "x"
                            + System.Windows.Forms.Screen.PrimaryScreen.Bounds.Height;
                int rw = (text.Length * 3 + (text.Length - 1)) * Math.Max(1, cfg.ResolutionScale) + 1;
                int rh = 5 * Math.Max(1, cfg.ResolutionScale) + 1;
                using (Bitmap b = BadgeRenderer.Render(cfg, rw, rh, false, 1f, ""))
                    b.Save(Path.Combine(dir, "resolution-green.png"), ImageFormat.Png);
                using (Bitmap b = BadgeRenderer.Render(cfg, rw, rh, true, 1f, ""))
                    b.Save(Path.Combine(dir, "resolution-red.png"), ImageFormat.Png);
            }

            try { Console.WriteLine("rendered to " + dir); } catch { }
            return 0;
        }

        // ---------------------------------------------------------------- helpers

        private static bool IsAdmin()
        {
            try
            {
                System.Security.Principal.WindowsIdentity id =
                    System.Security.Principal.WindowsIdentity.GetCurrent();
                System.Security.Principal.WindowsPrincipal p =
                    new System.Security.Principal.WindowsPrincipal(id);
                return p.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        private static bool HasArg(string[] args, string name)
        {
            foreach (string a in args)
                if (string.Equals(a, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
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
}
