using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Threading;

namespace SeewoNotice
{
    /// <summary>
    /// SYSTEM service: runs all detection (registry + ETW), publishes the state through
    /// shared memory, and keeps exactly one overlay process alive in the console session.
    /// </summary>
    internal sealed class NoticeService : ServiceBase
    {
        private Config _cfg;
        private NetCounter _net;
        private Detector _detector;
        private StateWriter _writer;

        private Thread _detectThread;
        private Thread _launchThread;
        private volatile bool _running;

        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private DateTime _lastLaunch = DateTime.MinValue;
        private int _selfPid;

        public NoticeService()
        {
            ServiceName = "SeewoCameraNotice";
            CanStop = true;
            CanShutdown = true;
            CanPauseAndContinue = false;
            CanHandleSessionChangeEvent = true;
            AutoLog = true;
        }

        protected override void OnStart(string[] args)
        {
            try
            {
                _selfPid = Process.GetCurrentProcess().Id;
                Log.Info("service starting (pid " + _selfPid + ")");
                Log.Info("data dir: " + Paths.DataDir);
                Log.Info("log dir: " + Paths.LogDir);

                _cfg = Config.Load();
                _cfg.Save(); // keep the file complete / normalise new keys

                _net = new NetCounter();
                if (!_net.Start())
                    Log.Warn("ETW start failed: " + _net.LastError);
                else
                    Log.Info("ETW Kernel-Network session started");

                _detector = new Detector(_cfg, _net);

                _writer = new StateWriter();
                string err;
                if (!_writer.Open(out err))
                    Log.Error("shared memory failed: " + err);

                _running = true;

                _detectThread = new Thread(DetectLoop);
                _detectThread.IsBackground = true;
                _detectThread.Name = "detect";
                _detectThread.Start();

                _launchThread = new Thread(LaunchLoop);
                _launchThread.IsBackground = true;
                _launchThread.Name = "launcher";
                _launchThread.Start();
            }
            catch (Exception ex)
            {
                Log.Error("OnStart: " + ex);
                throw;
            }
        }

        protected override void OnStop()
        {
            Log.Info("service stopping");
            _running = false;
            _wake.Set();

            try { if (_detectThread != null) _detectThread.Join(2000); } catch { }
            try { if (_launchThread != null) _launchThread.Join(2000); } catch { }
            try { if (_net != null) _net.Dispose(); } catch { }
            try { if (_writer != null) _writer.Dispose(); } catch { }

            _detectThread = null;
            _launchThread = null;
            _net = null;
            _writer = null;
            _detector = null;

            Log.Info("service stopped");
        }

        protected override void OnShutdown()
        {
            OnStop();
            base.OnShutdown();
        }

        protected override void OnSessionChange(SessionChangeDescription changeDescription)
        {
            base.OnSessionChange(changeDescription);
            if (changeDescription.Reason == SessionChangeReason.SessionLogon
                || changeDescription.Reason == SessionChangeReason.SessionUnlock
                || changeDescription.Reason == SessionChangeReason.ConsoleConnect
                || changeDescription.Reason == SessionChangeReason.RemoteConnect)
            {
                _wake.Set();
            }
        }

        // ------------------------------------------------------------------ detect

        private void DetectLoop()
        {
            bool first = true;
            int lastVisual = -1;
            string lastKey = "";

            while (_running)
            {
                try
                {
                    DetectResult r = _detector.Poll();

                    if (_writer != null)
                    {
                        NoticeState st = new NoticeState();
                        st.Flags = r.Flags;
                        st.CamSince = r.CamSince;
                        st.CamPid = r.CamPid;
                        st.MicPid = r.MicPid;
                        st.UpPid = r.UpPid;
                        st.UpBps = r.UpBps;
                        _writer.Write(st, r.CamApp);
                    }

                    // One clear line whenever the badge changes colour, plus whenever the
                    // process behind a green/red badge changes. Includes camera/mic app,
                    // Seewo upload process, rate and remote IPs.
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
                    Log.Warn("detect loop: " + ex.Message);
                }

                int ms = _cfg == null ? 400 : _cfg.PollMs;
                if (ms < 150) ms = 150;
                Thread.Sleep(ms);
            }
        }

        // ------------------------------------------------------------------ launch

        private void LaunchLoop()
        {
            string exe;
            try { exe = Process.GetCurrentProcess().MainModule.FileName; }
            catch (Exception ex)
            {
                Log.Error("cannot resolve own path: " + ex.Message);
                return;
            }

            while (_running)
            {
                try
                {
                    uint session = Native.WTSGetActiveConsoleSessionId();
                    if (session != 0xFFFFFFFF)
                    {
                        int sid = (int)session;
                        if (!IsUiRunning(sid) && HasUser(sid)
                            && (DateTime.UtcNow - _lastLaunch).TotalSeconds > 4)
                        {
                            _lastLaunch = DateTime.UtcNow;
                            int pid;
                            int err;
                            if (LaunchUi(sid, exe, out pid, out err))
                                Log.Info("overlay launched pid=" + pid + " session=" + sid);
                            else
                                Log.Warn("overlay launch failed, err=" + err + " session=" + sid);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("launcher: " + ex.Message);
                }

                _wake.WaitOne(1500);
            }
        }

        private bool IsUiRunning(int session)
        {
            try
            {
                foreach (Process p in Process.GetProcessesByName("SeewoNotice"))
                {
                    try
                    {
                        if (p.Id == _selfPid) continue;
                        if (p.SessionId == session) return true;
                    }
                    catch { }
                    finally
                    {
                        try { p.Dispose(); } catch { }
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool HasUser(int session)
        {
            IntPtr buf = IntPtr.Zero;
            uint len = 0;
            try
            {
                if (!Native.WTSQuerySessionInformation(IntPtr.Zero, (uint)session,
                        Native.WTSUserName, out buf, out len))
                    return false;
                if (buf == IntPtr.Zero || len == 0) return false;
                string name = Marshal.PtrToStringUni(buf);
                return !string.IsNullOrEmpty(name);
            }
            catch { return false; }
            finally
            {
                if (buf != IntPtr.Zero)
                {
                    try { Native.WTSFreeMemory(buf); } catch { }
                }
            }
        }

        private static bool LaunchUi(int session, string exePath, out int pid, out int err)
        {
            pid = 0;
            err = 0;

            IntPtr userToken = IntPtr.Zero;
            IntPtr primary = IntPtr.Zero;
            IntPtr env = IntPtr.Zero;

            try
            {
                if (!Native.WTSQueryUserToken((uint)session, out userToken))
                {
                    err = Marshal.GetLastWin32Error();
                    return false;
                }

                if (!Native.DuplicateTokenEx(userToken, Native.TOKEN_ALL_ACCESS, IntPtr.Zero,
                        Native.SecurityImpersonation, Native.TokenPrimary, out primary))
                {
                    err = Marshal.GetLastWin32Error();
                    return false;
                }

                Native.CreateEnvironmentBlock(out env, primary, false);

                Native.STARTUPINFO si = new Native.STARTUPINFO();
                si.cb = Marshal.SizeOf(typeof(Native.STARTUPINFO));
                si.lpDesktop = "winsta0\\default";

                Native.PROCESS_INFORMATION pi = new Native.PROCESS_INFORMATION();
                string cmd = "\"" + exePath + "\" --ui";

                bool ok = Native.CreateProcessAsUser(primary, exePath, cmd,
                    IntPtr.Zero, IntPtr.Zero, false, Native.CREATE_UNICODE_ENVIRONMENT,
                    env, null, ref si, out pi);

                if (!ok)
                {
                    err = Marshal.GetLastWin32Error();
                    return false;
                }

                pid = pi.dwProcessId;
                try { Native.CloseHandle(pi.hThread); } catch { }
                try { Native.CloseHandle(pi.hProcess); } catch { }
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("LaunchUi exception: " + ex.Message);
                return false;
            }
            finally
            {
                if (env != IntPtr.Zero) { try { Native.DestroyEnvironmentBlock(env); } catch { } }
                if (primary != IntPtr.Zero) { try { Native.CloseHandle(primary); } catch { } }
                if (userToken != IntPtr.Zero) { try { Native.CloseHandle(userToken); } catch { } }
            }
        }
    }
}
