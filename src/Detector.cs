using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace SeewoNotice
{
    internal sealed class ProcInfo
    {
        public int Pid;
        public string Name = "";
        public string Path = "";
    }

    /// <summary>Cached snapshot of running processes (pid / name / full path).</summary>
    internal sealed class ProcCache
    {
        private List<ProcInfo> _items = new List<ProcInfo>();
        private HashSet<string> _paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> _names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private DateTime _at = DateTime.MinValue;

        public List<ProcInfo> Items { get { return _items; } }
        public bool Any { get { return _items.Count > 0; } }

        public void RefreshIfNeeded()
        {
            if ((DateTime.UtcNow - _at).TotalMilliseconds < 2000) return;
            Refresh();
        }

        public void Refresh()
        {
            List<ProcInfo> list = new List<ProcInfo>(256);
            HashSet<string> paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Process[] ps = null;
            try { ps = Process.GetProcesses(); }
            catch { ps = new Process[0]; }

            foreach (Process p in ps)
            {
                try
                {
                    int pid = p.Id;
                    if (pid <= 4) continue;

                    ProcInfo pi = new ProcInfo();
                    pi.Pid = pid;
                    try { pi.Name = p.ProcessName; } catch { pi.Name = ""; }

                    string path = null;
                    IntPtr h = IntPtr.Zero;
                    try
                    {
                        h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
                        if (h != IntPtr.Zero)
                        {
                            StringBuilder sb = new StringBuilder(1024);
                            uint size = 1024;
                            if (Native.QueryFullProcessImageName(h, 0, sb, ref size))
                                path = sb.ToString(0, (int)size);
                        }
                    }
                    catch { }
                    finally
                    {
                        if (h != IntPtr.Zero) { try { Native.CloseHandle(h); } catch { } }
                    }

                    if (!string.IsNullOrEmpty(path))
                    {
                        pi.Path = path;
                        if (pi.Name.Length == 0)
                        {
                            try { pi.Name = Path.GetFileName(path); } catch { }
                        }
                    }

                    list.Add(pi);
                    if (pi.Path.Length > 0) paths.Add(pi.Path);
                    if (pi.Name.Length > 0)
                    {
                        names.Add(pi.Name);
                        names.Add(pi.Name + ".exe");
                    }
                }
                catch { }
                finally
                {
                    try { p.Dispose(); } catch { }
                }
            }

            _items = list;
            _paths = paths;
            _names = names;
            _at = DateTime.UtcNow;
        }

        public bool ContainsPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            if (_paths.Contains(path)) return true;
            string trimmed = path.TrimEnd('\\');
            return _paths.Contains(trimmed);
        }

        public bool ContainsName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return _names.Contains(name);
        }

        public DateTime GetStartTime(int pid)
        {
            try
            {
                using (Process p = Process.GetProcessById(pid))
                    return p.StartTime.ToUniversalTime();
            }
            catch { return DateTime.MinValue; }
        }
    }

    internal struct DetectResult
    {
        public bool Camera;
        public bool Mic;
        public bool Upload;
        public bool SeewoProc;
        public bool EtwOk;
        public bool Red;
        public long CamSince;
        public int CamPid;
        public int MicPid;
        public int UpPid;
        public int UpBps;
        public string CamApp;
        public string MicApp;
        public string UpApp;
        public string UpIps;

        /// <summary>What the badge actually shows: 0=hidden, 1=green, 2=red.</summary>
        public int Visual
        {
            get { return Camera ? (Red ? 2 : 1) : 0; }
        }

        public string VisualName
        {
            get { return !Camera ? "HIDDEN" : (Red ? "RED" : "GREEN"); }
        }

        public uint Flags
        {
            get
            {
                uint f = 0;
                if (Camera) f |= StateFlags.Camera;
                if (Mic) f |= StateFlags.Mic;
                if (Upload) f |= StateFlags.Upload;
                if (SeewoProc) f |= StateFlags.Seewo;
                if (EtwOk) f |= StateFlags.EtwOk;
                if (Red) f |= StateFlags.Red;
                return f;
            }
        }
    }

    internal sealed class Detector : IDisposable
    {
        private const string ConsentRoot =
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore";

        private readonly Config _cfg;
        private readonly ProcCache _procs = new ProcCache();
        private readonly NetCounter _net;
        private readonly int _selfPid;
        private readonly string _selfDir;

        // EasiCamera (希沃视频展台) 支持 SC03 和 Smart_Camera 两个设备。缓存它当前选中的设备。
        private DateTime _smartAt = DateTime.MinValue;
        private bool _smartValue;
        private string[] _profiles;
        private DateTime _profilesAt = DateTime.MinValue;

        public Detector(Config cfg, NetCounter net)
        {
            _cfg = cfg;
            _net = net;
            _selfPid = Process.GetCurrentProcess().Id;
            try
            {
                _selfDir = Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName);
            }
            catch { _selfDir = null; }
        }

        public DetectResult Poll()
        {
            DetectResult r = new DetectResult();
            _procs.RefreshIfNeeded();
            DateTime boot = BootUtc();

            long camStart = 0;
            int camPid = 0;
            string camApp = "";
            if (_cfg.UseCamera)
            {
                r.Camera = CheckConsent("webcam", boot, out camStart, out camPid, out camApp);
            }
            r.CamSince = camStart;
            r.CamPid = camPid;
            r.CamApp = camApp;

            long micStart = 0;
            int micPid = 0;
            string micApp = "";
            if (_cfg.UseMic)
            {
                r.Mic = CheckConsent("microphone", boot, out micStart, out micPid, out micApp);
            }
            r.MicPid = micPid;
            r.MicApp = micApp;

            bool netOk = _net != null && _net.IsRunning;
            r.EtwOk = netOk;

            int bestRate = 0;
            int bestPid = 0;
            string bestApp = "";
            foreach (ProcInfo p in _procs.Items)
            {
                if (!IsCandidate(p)) continue;
                r.SeewoProc = true;
                if (!netOk) continue;

                int rate = _net.GetRate(p.Pid, _cfg.WindowSeconds);
                if (rate > bestRate)
                {
                    bestRate = rate;
                    bestPid = p.Pid;
                    bestApp = p.Name;
                }
            }

            if (_cfg.UseUpload && netOk)
            {
                r.UpBps = bestRate;
                r.UpPid = bestPid;
                r.UpApp = bestApp;
                r.Upload = bestRate >= _cfg.UploadBytesPerSec;
                r.UpIps = DescribeTopIps(bestPid);
            }

            r.Red = (!_cfg.RedRequiresCamera || r.Camera)
                 && (!_cfg.RedRequiresMic || r.Mic)
                 && (!_cfg.RedRequiresUpload || r.Upload);

            return r;
        }

        private string DescribeTopIps(int pid)
        {
            if (pid <= 0 || _net == null || !_net.IsRunning) return "";
            List<KeyValuePair<string, int>> ips = _net.GetTopIps(pid, _cfg.WindowSeconds, 3);
            if (ips.Count == 0) return "";

            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < ips.Count; i++)
            {
                if (i > 0) sb.Append("|");
                sb.Append(ips[i].Key);
                sb.Append("(");
                sb.Append(ips[i].Value);
                sb.Append("B/s)");
            }
            return sb.ToString();
        }

        /// <summary>One-line description of the badge colour plus the processes/IPs behind it.</summary>
        public static string DescribeBadge(DetectResult r)
        {
            string cam = string.IsNullOrEmpty(r.CamApp) ? "-" : r.CamApp;
            string mic = string.IsNullOrEmpty(r.MicApp) ? "-" : r.MicApp;
            string up = string.IsNullOrEmpty(r.UpApp) ? "-" : r.UpApp;
            string ips = string.IsNullOrEmpty(r.UpIps) ? "-" : r.UpIps;
            return string.Format(
                "badge={0} camera={1} camPid={2} mic={3} micPid={4} upload={5} upPid={6} upBps={7} upIp={8} flags=0x{9:X2}",
                r.VisualName, cam, r.CamPid, mic, r.MicPid, up, r.UpPid, r.UpBps, ips, r.Flags);
        }

        private bool IsCandidate(ProcInfo p)
        {
            if (p.Pid == _selfPid) return false;
            if (!string.IsNullOrEmpty(p.Name) && p.Name.StartsWith("SeewoNotice", StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.IsNullOrEmpty(_selfDir) && !string.IsNullOrEmpty(p.Path)
                && p.Path.StartsWith(_selfDir, StringComparison.OrdinalIgnoreCase)) return false;

            // 1) executable name contains a keyword (SeewoCore, SeewoUploadService, media_capture, ...)
            if (!string.IsNullOrEmpty(p.Name))
            {
                foreach (string k in _cfg.Keywords)
                {
                    if (k.Length == 0) continue;
                    if (p.Name.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                }
            }

            // 2) installed under a Seewo directory (avoids matching C:\Users\seewo\...)
            if (!string.IsNullOrEmpty(p.Path))
            {
                foreach (string root in InstallRoots)
                {
                    if (p.Path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            return false;
        }

        private static readonly string[] InstallRoots = BuildRoots();

        private static string[] BuildRoots()
        {
            List<string> roots = new List<string>();
            AddRoot(roots, Environment.GetEnvironmentVariable("ProgramFiles"), "Seewo");
            AddRoot(roots, Environment.GetEnvironmentVariable("ProgramFiles(x86)"), "Seewo");
            AddRoot(roots, Environment.GetEnvironmentVariable("ProgramW6432"), "Seewo");
            AddRoot(roots, Environment.GetEnvironmentVariable("ProgramData"), "seewo");
            AddRoot(roots, Environment.GetEnvironmentVariable("ProgramData"), "Seewo");
            AddRoot(roots, Environment.GetEnvironmentVariable("APPDATA"), "Seewo");
            AddRoot(roots, Environment.GetEnvironmentVariable("APPDATA"), "seewo");
            AddRoot(roots, Environment.GetEnvironmentVariable("LOCALAPPDATA"), "Seewo");
            AddRoot(roots, Environment.GetEnvironmentVariable("LOCALAPPDATA"), "seewo");
            return roots.ToArray();
        }

        private static void AddRoot(List<string> roots, string baseDir, string leaf)
        {
            if (string.IsNullOrEmpty(baseDir)) return;
            string p = Path.Combine(baseDir, leaf);
            if (!p.EndsWith("\\")) p += "\\";
            roots.Add(p);
        }

        private static DateTime BootUtc()
        {
            try
            {
                return DateTime.UtcNow - TimeSpan.FromMilliseconds(Native.GetTickCount64());
            }
            catch
            {
                return DateTime.UtcNow;
            }
        }

        /// <summary>
        /// Reads the Windows capability consent store. An entry is "in use" when
        /// LastUsedTimeStart != 0 and LastUsedTimeStop == 0.
        /// </summary>
        private bool CheckConsent(string store, DateTime bootUtc,
            out long newestStart, out int ownerPid, out string appName)
        {
            newestStart = 0;
            ownerPid = 0;
            appName = "";
            bool found = false;

            List<RegistryKey> roots = new List<RegistryKey>();
            roots.Add(Registry.LocalMachine);
            try
            {
                foreach (string sid in Registry.Users.GetSubKeyNames())
                {
                    if (sid.IndexOf("_Classes", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (!sid.StartsWith("S-1-5-", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        RegistryKey rk = Registry.Users.OpenSubKey(sid);
                        if (rk != null) roots.Add(rk);
                    }
                    catch { }
                }
            }
            catch { }

            try
            {
                foreach (RegistryKey root in roots)
                {
                    try
                    {
                        using (RegistryKey k = root.OpenSubKey(ConsentRoot + "\\" + store))
                        {
                            if (k == null) continue;
                            foreach (string sub in k.GetSubKeyNames())
                            {
                                if (string.Equals(sub, "NonPackaged", StringComparison.OrdinalIgnoreCase))
                                {
                                    using (RegistryKey np = k.OpenSubKey("NonPackaged"))
                                    {
                                        if (np == null) continue;
                                        foreach (string app in np.GetSubKeyNames())
                                        {
                                            EvalEntry(np, app, true, bootUtc,
                                                ref found, ref newestStart, ref ownerPid, ref appName);
                                        }
                                    }
                                }
                                else
                                {
                                    EvalEntry(k, sub, false, bootUtc,
                                        ref found, ref newestStart, ref ownerPid, ref appName);
                                }
                            }
                        }
                    }
                    catch { }
                }
            }
            finally
            {
                for (int i = 1; i < roots.Count; i++)
                {
                    try { roots[i].Dispose(); } catch { }
                }
            }

            return found;
        }

        private void EvalEntry(RegistryKey parent, string name, bool nonPackaged, DateTime bootUtc,
            ref bool found, ref long newestStart, ref int ownerPid, ref string appName)
        {
            try
            {
                using (RegistryKey ek = parent.OpenSubKey(name))
                {
                    if (ek == null) return;

                    long start = ReadQword(ek, "LastUsedTimeStart");
                    long stop = ReadQword(ek, "LastUsedTimeStop");
                    if (start == 0 || stop != 0) return;

                    // 只认 seewo 系进程；视频展台(SC03)只在选中 Smart_Camera 时才算摄像头。
                    string appPath = nonPackaged ? name.Replace('#', '\\') : name;
                    if (_cfg.OnlySeewoCamera && !IsSeewoApp(appPath)) return;
                    if (_cfg.SmartCameraOnly && IsEasiCamera(appPath) && !SmartCameraSelected()) return;

                    DateTime startUtc;
                    try { startUtc = DateTime.FromFileTimeUtc(start); }
                    catch { return; }

                    // Left over from a previous boot (or an app that crashed hard).
                    if (startUtc < bootUtc.AddMinutes(-2)) return;

                    int pid = 0;
                    string exe = "";
                    if (nonPackaged)
                    {
                        exe = name.Replace('#', '\\');
                        if (_procs.Any)
                        {
                            bool alive = _procs.ContainsPath(exe);
                            if (!alive)
                            {
                                try { alive = _procs.ContainsName(Path.GetFileName(exe)); }
                                catch { }
                            }
                            if (!alive) return;
                        }
                        try { pid = FindPidByPath(exe); } catch { }
                    }

                    // The consent store is keyed by executable, not by session. A stale
                    // "stop=0" left behind by a previous instance of the same exe would
                    // otherwise keep us green forever, so the recorded session start must
                    // not predate the currently running instance.
                    if (nonPackaged && pid != 0)
                    {
                        DateTime ps = _procs.GetStartTime(pid);
                        if (ps != DateTime.MinValue && startUtc < ps.AddSeconds(-10)) return;
                    }

                    if (!found || start > newestStart)
                    {
                        newestStart = start;
                        ownerPid = pid;
                        appName = Describe(name, nonPackaged);
                    }
                    found = true;
                }
            }
            catch { }
        }

        private static bool IsSeewoApp(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            return path.IndexOf("seewo", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsEasiCamera(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            return path.IndexOf("easicamera", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// EasiCamera 的配置/日志里记录了当前选中的设备名（SC03 / Smart_Camera）。
        /// 只有 Smart_Camera 才返回 true。服务以 SYSTEM 运行，所以要遍历用户目录。
        /// </summary>
        private bool SmartCameraSelected()
        {
            if ((DateTime.UtcNow - _smartAt).TotalSeconds < 1.0) return _smartValue;
            _smartAt = DateTime.UtcNow;

            string dev = null;
            try
            {
                foreach (string profile in UserProfiles())
                {
                    string root = Path.Combine(profile, @"AppData\Roaming\Seewo\EasiCamera");
                    dev = LastDeviceInLogs(root);
                    if (!string.IsNullOrEmpty(dev)) break;

                    string xml = Path.Combine(root, @"Configurations\EasiCamera.xml");
                    if (File.Exists(xml)) dev = LastCameraInXml(xml);
                    if (!string.IsNullOrEmpty(dev)) break;
                }
            }
            catch { }

            _smartValue = !string.IsNullOrEmpty(dev)
                && dev.IndexOf("smart", StringComparison.OrdinalIgnoreCase) >= 0;
            return _smartValue;
        }

        private string[] UserProfiles()
        {
            if (_profiles != null && (DateTime.UtcNow - _profilesAt).TotalSeconds < 30) return _profiles;

            List<string> list = new List<string>();
            try
            {
                string me = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(me)) list.Add(me);
            }
            catch { }

            try
            {
                foreach (string d in Directory.GetDirectories(@"C:\Users"))
                {
                    string n = Path.GetFileName(d);
                    if (string.Equals(n, "Public", StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(n, "Default", StringComparison.OrdinalIgnoreCase)) continue;
                    if (n.StartsWith("Default.", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!list.Contains(d)) list.Add(d);
                }
            }
            catch { }

            _profiles = list.ToArray();
            _profilesAt = DateTime.UtcNow;
            return _profiles;
        }

        private static string LastDeviceInLogs(string easiRoot)
        {
            try
            {
                DirectoryInfo logRoot = new DirectoryInfo(Path.Combine(easiRoot, "Log"));
                if (!logRoot.Exists) return null;

                DirectoryInfo[] dirs = logRoot.GetDirectories();
                Array.Sort(dirs, delegate(DirectoryInfo a, DirectoryInfo b)
                {
                    return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc);
                });

                for (int i = 0; i < dirs.Length && i < 4; i++)
                {
                    string f = Path.Combine(dirs[i].FullName, "all_info.txt");
                    if (!File.Exists(f)) f = Path.Combine(dirs[i].FullName, "last_info.txt");
                    if (!File.Exists(f)) continue;

                    string text;
                    try { text = File.ReadAllText(f, Encoding.UTF8); }
                    catch { continue; }
                    string dev = LastDeviceToken(text);
                    if (!string.IsNullOrEmpty(dev)) return dev;
                }
            }
            catch { }
            return null;
        }

        private static string LastDeviceToken(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            int best = -1;
            string dev = null;

            string v = CaptureAfter(text, "device name:", ref best);
            if (v != null) dev = v;
            v = CaptureAfter(text, "Last Camera:", ref best);
            if (v != null) dev = v;
            v = CaptureAfter(text, "Last camera name is ", ref best);
            if (v != null) dev = v;

            return dev;
        }

        private static string CaptureAfter(string text, string marker, ref int best)
        {
            int i = text.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (i < 0 || i < best) return null;

            int s = i + marker.Length;
            int e = s;
            while (e < text.Length)
            {
                char c = text[e];
                if (c == ',' || c == '\r' || c == '\n' || c == '*' || c == ';') break;
                e++;
            }
            string v = text.Substring(s, e - s).Trim();
            if (v.Length == 0) return null;
            best = i;
            return v;
        }

        private static string LastCameraInXml(string file)
        {
            try
            {
                string text = File.ReadAllText(file, Encoding.UTF8);
                string open = "<LastCamera>";
                string close = "</LastCamera>";
                int a = text.LastIndexOf(open, StringComparison.OrdinalIgnoreCase);
                if (a < 0) return null;
                a += open.Length;
                int b = text.IndexOf(close, a, StringComparison.OrdinalIgnoreCase);
                if (b < 0) return null;
                return text.Substring(a, b - a).Trim();
            }
            catch { return null; }
        }

        private int FindPidByPath(string exe)
        {
            if (string.IsNullOrEmpty(exe)) return 0;
            foreach (ProcInfo p in _procs.Items)
            {
                if (string.Equals(p.Path, exe, StringComparison.OrdinalIgnoreCase)) return p.Pid;
            }
            string leaf;
            try { leaf = Path.GetFileName(exe); } catch { return 0; }
            foreach (ProcInfo p in _procs.Items)
            {
                if (string.Equals(p.Name, leaf, StringComparison.OrdinalIgnoreCase)) return p.Pid;
            }
            return 0;
        }

        private static string Describe(string name, bool nonPackaged)
        {
            try
            {
                if (nonPackaged)
                {
                    string exe = name.Replace('#', '\\');
                    return Path.GetFileName(exe);
                }
            }
            catch { }
            return name;
        }

        private static long ReadQword(RegistryKey k, string name)
        {
            try
            {
                object v = k.GetValue(name, null);
                if (v == null) return 0;
                if (v is long) return (long)v;
                if (v is int) return (long)(int)v;
                byte[] b = v as byte[];
                if (b != null)
                {
                    if (b.Length >= 8) return BitConverter.ToInt64(b, 0);
                    if (b.Length >= 4) return BitConverter.ToInt32(b, 0);
                }
                long parsed;
                if (long.TryParse(Convert.ToString(v), out parsed)) return parsed;
            }
            catch { }
            return 0;
        }

        // ---------------------------------------------------------------- diagnostics

        public string DescribeCandidates()
        {
            _procs.RefreshIfNeeded();
            StringBuilder sb = new StringBuilder();
            bool any = false;
            foreach (ProcInfo p in _procs.Items)
            {
                if (!IsCandidate(p)) continue;
                any = true;
                int rate = (_net != null && _net.IsRunning) ? _net.GetRate(p.Pid, _cfg.WindowSeconds) : 0;
                string ips = DescribeTopIps(p.Pid);
                sb.AppendFormat("  pid={0,-6} {1,10} B/s  {2,-34} {3}  ip={4}\r\n",
                    p.Pid, rate, p.Name, p.Path, string.IsNullOrEmpty(ips) ? "-" : ips);
            }
            if (!any) sb.AppendLine("  (none)");
            return sb.ToString();
        }

        public string DescribeTopSenders(int n)
        {
            StringBuilder sb = new StringBuilder();
            if (_net == null || !_net.IsRunning)
            {
                sb.AppendLine("  (etw off)");
                return sb.ToString();
            }

            _procs.RefreshIfNeeded();
            List<KeyValuePair<int, int>> list = _net.Snapshot(_cfg.WindowSeconds);
            list.Sort(delegate(KeyValuePair<int, int> a, KeyValuePair<int, int> b)
            {
                return b.Value.CompareTo(a.Value);
            });

            int count = 0;
            foreach (KeyValuePair<int, int> kv in list)
            {
                string name = "";
                foreach (ProcInfo p in _procs.Items)
                {
                    if (p.Pid == kv.Key) { name = p.Name; break; }
                }
                string ips = DescribeTopIps(kv.Key);
                sb.AppendFormat("  pid={0,-6} {1,10} B/s  {2,-30} ip={3}\r\n",
                    kv.Key, kv.Value, name, string.IsNullOrEmpty(ips) ? "-" : ips);
                if (++count >= n) break;
            }
            if (count == 0) sb.AppendLine("  (no outbound traffic in window)");
            return sb.ToString();
        }

        public static string DescribeConsent()
        {
            StringBuilder sb = new StringBuilder();
            foreach (string store in new string[] { "webcam", "microphone" })
            {
                sb.AppendLine("[" + store + "]");
                AppendConsent(sb, Registry.LocalMachine, "HKLM", store);
                try
                {
                    foreach (string sid in Registry.Users.GetSubKeyNames())
                    {
                        if (sid.IndexOf("_Classes", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        if (!sid.StartsWith("S-1-5-", StringComparison.OrdinalIgnoreCase)) continue;
                        try
                        {
                            using (RegistryKey rk = Registry.Users.OpenSubKey(sid))
                            {
                                if (rk != null) AppendConsent(sb, rk, "HKU", store);
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }
            return sb.ToString();
        }

        private static void AppendConsent(StringBuilder sb, RegistryKey root, string label, string store)
        {
            try
            {
                using (RegistryKey k = root.OpenSubKey(ConsentRoot + "\\" + store))
                {
                    if (k == null) return;
                    foreach (string sub in k.GetSubKeyNames())
                    {
                        if (string.Equals(sub, "NonPackaged", StringComparison.OrdinalIgnoreCase))
                        {
                            using (RegistryKey np = k.OpenSubKey("NonPackaged"))
                            {
                                if (np == null) continue;
                                foreach (string app in np.GetSubKeyNames())
                                    AppendOne(sb, np, app, label);
                            }
                        }
                        else
                        {
                            AppendOne(sb, k, sub, label);
                        }
                    }
                }
            }
            catch { }
        }

        private static void AppendOne(StringBuilder sb, RegistryKey parent, string name, string label)
        {
            try
            {
                using (RegistryKey ek = parent.OpenSubKey(name))
                {
                    if (ek == null) return;
                    long start = ReadQword(ek, "LastUsedTimeStart");
                    long stop = ReadQword(ek, "LastUsedTimeStop");

                    string when = "-";
                    if (start > 0)
                    {
                        try { when = DateTime.FromFileTimeUtc(start).ToLocalTime().ToString("MM-dd HH:mm:ss"); }
                        catch { }
                    }

                    string app = name.Replace('#', '\\');
                    if (app.Length > 78) app = "..." + app.Substring(app.Length - 75);

                    sb.AppendFormat("  {0,-4} stop={1,-20} start={2,-14} {3}\r\n", label, stop, when, app);
                }
            }
            catch { }
        }

        public void Dispose()
        {
            if (_net != null) _net.Dispose();
        }
    }
}
