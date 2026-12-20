using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace SeewoNotice
{
    internal static class Paths
    {
        private static string _dataDir;
        private static string _logDir;

        public static string DataDir
        {
            get
            {
                if (_dataDir != null) return _dataDir;
                try
                {
                    string d = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                        "SeewoCameraNotice");
                    Directory.CreateDirectory(d);
                    _dataDir = d;
                    return d;
                }
                catch
                {
                    string d2 = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "SeewoCameraNotice");
                    Directory.CreateDirectory(d2);
                    _dataDir = d2;
                    return d2;
                }
            }
        }

        public static string ConfigFile { get { return Path.Combine(DataDir, "config.ini"); } }

        /// <summary>
        /// Daily log directory. The exe lives in &lt;project&gt;\dist, so logs go to
        /// &lt;project&gt;\Logs (e.g. D:\Seewo_camera_natices\Logs), as requested.
        /// Falls back to ProgramData if the project directory is not writable.
        /// </summary>
        public static string LogDir
        {
            get
            {
                if (_logDir != null) return _logDir;
                try
                {
                    string exeDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
                    DirectoryInfo di = new DirectoryInfo(exeDir);
                    string root = exeDir;
                    if (di.Parent != null &&
                        string.Equals(di.Name, "dist", StringComparison.OrdinalIgnoreCase))
                    {
                        root = di.Parent.FullName;
                    }

                    string d = Path.Combine(root, "Logs");
                    Directory.CreateDirectory(d);
                    _logDir = d;
                    return d;
                }
                catch
                {
                    string d2 = Path.Combine(DataDir, "logs");
                    Directory.CreateDirectory(d2);
                    _logDir = d2;
                    return d2;
                }
            }
        }

        /// <summary>One file per day: Logs\yyyy-MM-dd.log</summary>
        public static string LogFile
        {
            get
            {
                string name = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".log";
                return Path.Combine(LogDir, name);
            }
        }
    }

    internal static class Log
    {
        private static readonly object Sync = new object();

        public static void Info(string msg) { Write("INFO", msg); }
        public static void Warn(string msg) { Write("WARN", msg); }
        public static void Error(string msg) { Write("ERROR", msg); }

        private static void Write(string level, string msg)
        {
            // The service and the overlay are separate processes and may write at the
            // same moment, so retry on the occasional sharing violation.
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    lock (Sync)
                    {
                        string file = Paths.LogFile;
                        string line = string.Format("{0:yyyy-MM-dd HH:mm:ss} [{1}] {2}\r\n",
                            DateTime.Now, level, msg);
                        File.AppendAllText(file, line, new UTF8Encoding(true));
                        return;
                    }
                }
                catch
                {
                    Thread.Sleep(25);
                }
            }
        }
    }

    /// <summary>Tiny INI reader with sane defaults.</summary>
    internal sealed class Config
    {
        // ---- ui
        // 默认：1080p 基准 48x20 实心横长方形，贴紧屏幕右上角 (margin=0)，不带文字。
        public string Label1 = "";
        public string Label2 = "";
        public int Width = 48;
        public int Height = 20;
        public int Margin = 0;
        public int Opacity = 255;
        public bool HideFromCapture = true;
        public bool ShowStatus = false;
        public string FontName = "Microsoft YaHei";
        public string StatusGreen = "摄像";
        public string StatusRed = "摄像·麦克·上传";

        // 屏幕分辨率模式：右上角只显示当前屏幕分辨率（如 1280x720），贴紧边角。
        // 默认关闭，恢复为实心正方形角标。
        public bool ShowResolution = false;
        public int ResolutionScale = 1;

        // 显示位置：topleft / topright / bottomleft / bottomright（默认右上，贴边）。
        public string Position = "topright";

        // 缩放覆盖：0=自动（屏幕高/1080，4K 自动 ×2）；>0 强制使用该倍率
        // （例如在 1080p 屏幕上填 2.0 可预演 4K 的实际渲染尺寸）。
        public float ScaleOverride = 0f;

        // ---- detect
        public int PollMs = 400;
        public bool UseCamera = true;
        public bool UseMic = true;
        public bool UseUpload = true;
        public int UploadBytesPerSec = 16384;
        public int WindowSeconds = 3;
        public string[] Keywords = new string[] { "seewo", "capture" };
        public bool RedRequiresCamera = true;
        public bool RedRequiresMic = true;
        public bool RedRequiresUpload = true;

        // 摄像头检测范围：只统计 seewo 相关进程；视频展台只在选中 Smart_Camera 时算数。
        public bool OnlySeewoCamera = true;
        public bool SmartCameraOnly = true;

        public static Config Load()
        {
            Config c = new Config();
            try
            {
                if (!File.Exists(Paths.ConfigFile))
                {
                    c.Save();
                    return c;
                }

                Dictionary<string, string> kv = ParseIni(File.ReadAllText(Paths.ConfigFile, Encoding.UTF8));

                c.Label1 = Get(kv, "ui", "label1", c.Label1);
                c.Label2 = Get(kv, "ui", "label2", c.Label2);

                // 旧配置只有 size（正方形）；新配置用 width/height（长方形）。
                int legacySize;
                bool hasLegacy = int.TryParse(Get(kv, "ui", "size", null), out legacySize) && legacySize > 0;
                c.Width = GetInt(kv, "ui", "width", hasLegacy ? legacySize : c.Width);
                c.Height = GetInt(kv, "ui", "height", hasLegacy ? legacySize : c.Height);

                c.Margin = GetInt(kv, "ui", "margin", c.Margin);
                c.Opacity = GetInt(kv, "ui", "opacity", c.Opacity);
                c.HideFromCapture = GetBool(kv, "ui", "hideFromCapture", c.HideFromCapture);
                c.ShowStatus = GetBool(kv, "ui", "showStatus", c.ShowStatus);
                c.FontName = Get(kv, "ui", "font", c.FontName);
                c.StatusGreen = Get(kv, "ui", "statusGreen", c.StatusGreen);
                c.StatusRed = Get(kv, "ui", "statusRed", c.StatusRed);
                c.ShowResolution = GetBool(kv, "ui", "showResolution", c.ShowResolution);
                c.ResolutionScale = GetInt(kv, "ui", "resolutionScale", c.ResolutionScale);
                if (c.ResolutionScale < 1) c.ResolutionScale = 1;
                if (c.ResolutionScale > 8) c.ResolutionScale = 8;

                c.Position = Get(kv, "ui", "position", c.Position).Trim().ToLowerInvariant();
                if (c.Position != "topleft" && c.Position != "topright"
                    && c.Position != "bottomleft" && c.Position != "bottomright")
                {
                    c.Position = "topright";
                }

                string soRaw = Get(kv, "ui", "scaleOverride", null);
                if (!string.IsNullOrEmpty(soRaw))
                {
                    float so;
                    if (float.TryParse(soRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out so))
                        c.ScaleOverride = so;
                }
                if (c.ScaleOverride > 0f)
                {
                    if (c.ScaleOverride < 0.5f) c.ScaleOverride = 0.5f;
                    if (c.ScaleOverride > 8f) c.ScaleOverride = 8f;
                }

                c.PollMs = GetInt(kv, "detect", "pollMs", c.PollMs);
                c.UseCamera = GetBool(kv, "detect", "camera", c.UseCamera);
                c.UseMic = GetBool(kv, "detect", "mic", c.UseMic);
                c.UseUpload = GetBool(kv, "detect", "upload", c.UseUpload);
                c.UploadBytesPerSec = GetInt(kv, "detect", "uploadBytesPerSec", c.UploadBytesPerSec);
                c.WindowSeconds = GetInt(kv, "detect", "windowSeconds", c.WindowSeconds);
                c.RedRequiresCamera = GetBool(kv, "detect", "redRequiresCamera", c.RedRequiresCamera);
                c.RedRequiresMic = GetBool(kv, "detect", "redRequiresMic", c.RedRequiresMic);
                c.RedRequiresUpload = GetBool(kv, "detect", "redRequiresUpload", c.RedRequiresUpload);
                c.OnlySeewoCamera = GetBool(kv, "detect", "onlySeewoCamera", c.OnlySeewoCamera);
                c.SmartCameraOnly = GetBool(kv, "detect", "smartCameraOnly", c.SmartCameraOnly);

                string kw = Get(kv, "detect", "processKeywords", null);
                if (!string.IsNullOrEmpty(kw))
                {
                    List<string> list = new List<string>();
                    foreach (string s in kw.Split(new char[] { ';', ',' }))
                    {
                        string t = s.Trim();
                        if (t.Length > 0) list.Add(t);
                    }
                    if (list.Count > 0) c.Keywords = list.ToArray();
                }

                if (c.Width < 12) c.Width = 12;
                if (c.Width > 600) c.Width = 600;
                if (c.Height < 8) c.Height = 8;
                if (c.Height > 600) c.Height = 600;
                if (c.PollMs < 150) c.PollMs = 150;
                if (c.WindowSeconds < 1) c.WindowSeconds = 1;
                if (c.WindowSeconds > 7) c.WindowSeconds = 7;
                if (c.Opacity < 60) c.Opacity = 60;
                if (c.Opacity > 255) c.Opacity = 255;
            }
            catch (Exception ex)
            {
                Log.Warn("config load failed: " + ex.Message);
            }
            return c;
        }

        public void Save()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("; SeewoCameraNotice 配置文件 (UTF-8)");
            sb.AppendLine("; 修改后需重启服务: sc stop SeewoCameraNotice & sc start SeewoCameraNotice");
            sb.AppendLine();
            sb.AppendLine("[ui]");
            sb.AppendLine("; 第一行文字（留空则不显示；紧凑正方形模式不用这行）");
            sb.AppendLine("label1=" + Label1);
            sb.AppendLine("; 角标文字；留空 = 纯色实心长方形（默认）");
            sb.AppendLine("label2=" + Label2);
            sb.AppendLine("; 角标宽/高(像素)，以 1080p 为基准。默认 48x20 横长方形");
            sb.AppendLine("width=" + Width.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("height=" + Height.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("; 距离屏幕右边缘/上边缘的距离；0 = 贴边");
            sb.AppendLine("margin=" + Margin.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("; 背景不透明度 0-255");
            sb.AppendLine("opacity=" + Opacity.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("; 1=屏幕录制/截图里看不到本角标  0=可以录到");
            sb.AppendLine("hideFromCapture=" + (HideFromCapture ? "1" : "0"));
            sb.AppendLine("; 1=显示状态小字(仅 height>40 时生效)");
            sb.AppendLine("showStatus=" + (ShowStatus ? "1" : "0"));
            sb.AppendLine("font=" + FontName);
            sb.AppendLine("statusGreen=" + StatusGreen);
            sb.AppendLine("statusRed=" + StatusRed);
            sb.AppendLine("; 1=右上角只显示当前屏幕分辨率(如 1280x720；默认 0 关闭)");
            sb.AppendLine("showResolution=" + (ShowResolution ? "1" : "0"));
            sb.AppendLine("; 分辨率文字粗细倍数(1-8)");
            sb.AppendLine("resolutionScale=" + ResolutionScale.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("; 显示位置: topright / topleft / bottomright / bottomleft");
            sb.AppendLine("position=" + Position);
            sb.AppendLine("; 缩放覆盖: 0=自动(屏幕高/1080)；>0 强制倍率(如 2.0 = 4K 效果)");
            sb.AppendLine("scaleOverride=" + ScaleOverride.ToString("0.0#", CultureInfo.InvariantCulture));
            sb.AppendLine();
            sb.AppendLine("[detect]");
            sb.AppendLine("pollMs=" + PollMs.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("camera=" + (UseCamera ? "1" : "0"));
            sb.AppendLine("mic=" + (UseMic ? "1" : "0"));
            sb.AppendLine("upload=" + (UseUpload ? "1" : "0"));
            sb.AppendLine("; 判定\"正在上传\"的阈值: 字节/秒");
            sb.AppendLine("uploadBytesPerSec=" + UploadBytesPerSec.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("; 统计最近 N 秒的发送量 (1-7)");
            sb.AppendLine("windowSeconds=" + WindowSeconds.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("; 进程名或完整路径包含以下任一关键字即视为 seewo 相关进程");
            sb.AppendLine("processKeywords=" + string.Join(";", Keywords));
            sb.AppendLine("redRequiresCamera=" + (RedRequiresCamera ? "1" : "0"));
            sb.AppendLine("redRequiresMic=" + (RedRequiresMic ? "1" : "0"));
            sb.AppendLine("redRequiresUpload=" + (RedRequiresUpload ? "1" : "0"));
            sb.AppendLine("; 1=只统计包含 seewo 的进程占用摄像头(希沃视频展台/希沃白板等)");
            sb.AppendLine("onlySeewoCamera=" + (OnlySeewoCamera ? "1" : "0"));
            sb.AppendLine("; 1=希沃视频展台只有选中 Smart_Camera 才算；选中 SC03(视频展台)不算");
            sb.AppendLine("smartCameraOnly=" + (SmartCameraOnly ? "1" : "0"));

            File.WriteAllText(Paths.ConfigFile, sb.ToString(), new UTF8Encoding(true));
        }

        private static Dictionary<string, string> ParseIni(string text)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string section = "";
            foreach (string raw in text.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (line[0] == ';' || line[0] == '#') continue;
                if (line[0] == '[')
                {
                    int end = line.IndexOf(']');
                    if (end > 1) section = line.Substring(1, end - 1).Trim();
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim();
                string val = line.Substring(eq + 1).Trim();
                map[section + "." + key] = val;
            }
            return map;
        }

        private static string Get(Dictionary<string, string> kv, string sec, string key, string def)
        {
            string v;
            if (kv.TryGetValue(sec + "." + key, out v) && v.Length > 0) return v;
            return def;
        }

        private static int GetInt(Dictionary<string, string> kv, string sec, string key, int def)
        {
            int v;
            string s = Get(kv, sec, key, null);
            if (s != null && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) return v;
            return def;
        }

        private static bool GetBool(Dictionary<string, string> kv, string sec, string key, bool def)
        {
            string s = Get(kv, sec, key, null);
            if (s == null) return def;
            s = s.Trim().ToLowerInvariant();
            return s == "1" || s == "true" || s == "yes" || s == "on";
        }
    }

    internal static class Draw
    {
        public static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = radius * 2f;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static Font ResolveFont(string preferred, float pixelSize, FontStyle style)
        {
            string[] candidates = new string[] { preferred, "Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI" };
            foreach (string name in candidates)
            {
                if (string.IsNullOrEmpty(name)) continue;
                try
                {
                    using (FontFamily ff = new FontFamily(name))
                    {
                        if (ff.IsStyleAvailable(style))
                            return new Font(ff, pixelSize, style, GraphicsUnit.Pixel);
                    }
                }
                catch { }
            }
            return new Font(FontFamily.GenericSansSerif, pixelSize, style, GraphicsUnit.Pixel);
        }

        public static void SetHighQuality(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        }
    }
}
