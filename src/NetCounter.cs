using System;
using System.Collections.Generic;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SeewoNotice
{
    /// <summary>
    /// Per-process sent-byte counter fed by the Microsoft-Windows-Kernel-Network ETW provider.
    /// Covers TCPv4/TCPv6/UDPv4/UDPv6 send events. Requires an elevated (SYSTEM) caller.
    /// </summary>
    internal sealed class NetCounter : IDisposable
    {
        private const string SessionName = "SeewoCameraNoticeNet";
        private static readonly Guid ProviderGuid = new Guid("7dd42a49-5329-4832-8dfd-43d979153a88");

        // "N bytes transmitted" event ids for TCPv4 / TCPv6 / UDPv4 / UDPv6.
        private const int EvTcpSendV4 = 10;
        private const int EvTcpSendV6 = 26;
        private const int EvUdpSendV4 = 42;
        private const int EvUdpSendV6 = 58;

        private const int PropsSize = 120;
        private const int LogfileSize = 4096; // generous: EVENT_TRACE_LOGFILEW is 176

        private sealed class Bucket
        {
            public readonly long[] Sec = new long[8];
            public readonly long[] Bytes = new long[8];
        }

        private readonly object _mapLock = new object();
        private readonly Dictionary<int, Bucket> _map = new Dictionary<int, Bucket>();
        // pid -> remote address -> sliding-window sent bytes
        private readonly Dictionary<int, Dictionary<string, Bucket>> _ipMap =
            new Dictionary<int, Dictionary<string, Bucket>>();
        private Native.EventRecordCallback _callback;

        private ulong _traceHandle;
        private ulong _sessionHandle;
        private IntPtr _logfile = IntPtr.Zero;
        private IntPtr _props = IntPtr.Zero;
        private Thread _thread;
        private DateTime _lastSweep = DateTime.UtcNow;

        public bool IsRunning { get; private set; }
        public string LastError { get; private set; }
        public long TotalCallbacks { get; private set; }
        public long TotalEvents { get; private set; }

        private readonly int[] _idCount = new int[256];
        private readonly long[] _idBytes = new long[256];
        private readonly int[] _secCount = new int[64];
        private readonly long[] _secStamp = new long[64];

        // ------------------------------------------------------------------ start / stop

        public bool Start()
        {
            try
            {
                // A session left behind by a crashed instance must be fully gone before we
                // recreate it, otherwise ETW can hand us an inconsistent session.
                if (SessionExists())
                {
                    StopSession();
                    WaitSessionGone(3000);
                }

                _props = BuildProps();

                ulong h = 0;
                uint rc = 0;
                for (int attempt = 0; attempt < 4; attempt++)
                {
                    rc = Native.StartTraceW(out h, SessionName, _props);
                    if (rc == 0) break;

                    if (rc == Native.ERROR_ALREADY_EXISTS)
                    {
                        StopSession();
                        WaitSessionGone(2000);
                        continue;
                    }
                    break;
                }

                if (rc != 0)
                {
                    LastError = "StartTrace rc=" + rc;
                    return false;
                }
                _sessionHandle = h;

                Guid g = ProviderGuid;
                // Kernel providers treat the level as a category bitmask: logman's -p uses 0xff.
                // Using TRACE_LEVEL_VERBOSE (5) silently drops most events.
                rc = Native.EnableTraceEx2(_sessionHandle, ref g, Native.EVENT_CONTROL_CODE_ENABLE_PROVIDER,
                    0xFF, ulong.MaxValue, 0, 0, IntPtr.Zero);
                if (rc != 0)
                {
                    LastError = "EnableTraceEx2 rc=" + rc;
                    Stop();
                    return false;
                }

                _callback = new Native.EventRecordCallback(OnEvent);
                IntPtr cb = Marshal.GetFunctionPointerForDelegate(_callback);

                _logfile = Marshal.AllocHGlobal(LogfileSize);
                Zero(_logfile, LogfileSize);
                IntPtr namePtr = Marshal.StringToHGlobalUni(SessionName);
                // EVENT_TRACE_LOGFILEW (x64): LogFileName @0, LoggerName @8,
                // ProcessTraceMode @28, EventRecordCallback @424.
                Marshal.WriteIntPtr(_logfile, 8, namePtr);
                Marshal.WriteInt32(_logfile, 28,
                    (int)(Native.PROCESS_TRACE_MODE_REAL_TIME | Native.PROCESS_TRACE_MODE_EVENT_RECORD));
                Marshal.WriteIntPtr(_logfile, 424, cb);   // EventRecordCallback

                ulong th = Native.OpenTraceW(_logfile);
                if (th == ulong.MaxValue || th == 0)
                {
                    LastError = "OpenTrace failed, err=" + Marshal.GetLastWin32Error();
                    Stop();
                    return false;
                }
                _traceHandle = th;

                _thread = new Thread(TraceThread);
                _thread.IsBackground = true;
                _thread.Name = "etw-net";
                _thread.Start();

                IsRunning = true;
                LastError = null;
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.GetType().Name + ": " + ex.Message;
                Stop();
                return false;
            }
        }

        private void TraceThread()
        {
            try
            {
                ulong[] handles = new ulong[] { _traceHandle };
                Native.ProcessTrace(handles, 1, IntPtr.Zero, IntPtr.Zero);
            }
            catch { }
        }

        /// <summary>
        /// Stops the session. Native buffers are deliberately NOT freed: ProcessTrace may
        /// still hold pointers into them, and freeing early corrupts the heap.
        /// </summary>
        public void Stop()
        {
            IsRunning = false;

            ulong th = _traceHandle;
            _traceHandle = 0;
            try { if (th != 0) Native.CloseTrace(th); } catch { }

            try
            {
                if (_sessionHandle != 0 && _props != IntPtr.Zero)
                    Native.ControlTraceW(0, SessionName, _props, Native.EVENT_TRACE_CONTROL_STOP);
            }
            catch { }
            _sessionHandle = 0;

            try { if (_thread != null) _thread.Join(3000); } catch { }
            _thread = null;

            // Keep _callback, _logfile and _props rooted for the rest of the process life.
        }

        public void Dispose() { Stop(); }

        /// <summary>Diagnostic: which event ids arrived, and how many bytes each carried.</summary>
        public string DescribeEventIds()
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < 256; i++)
            {
                int n = _idCount[i];
                if (n == 0) continue;
                sb.AppendFormat("  id={0,-3} events={1,-8} bytes={2}\r\n", i, n, _idBytes[i]);
            }
            if (sb.Length == 0) sb.AppendLine("  (none)");
            return sb.ToString();
        }

        /// <summary>Diagnostic: how many events arrived per second, most recent last.</summary>
        public string DescribeTimeline(int seconds)
        {
            StringBuilder sb = new StringBuilder();
            long nowSec = DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond;
            for (int back = seconds - 1; back >= 0; back--)
            {
                long sec = nowSec - back;
                int slot = (int)(sec & 63);
                int n = (_secStamp[slot] == sec) ? _secCount[slot] : 0;
                sb.AppendFormat("  -{0,2}s : {1}\r\n", back, n);
            }
            return sb.ToString();
        }

        /// <summary>Diagnostic: session counters straight from ETW (lost events etc.).</summary>
        public string DescribeSessionStats()
        {
            IntPtr p = IntPtr.Zero;
            try
            {
                p = BuildProps();
                uint rc = Native.ControlTraceW(0, SessionName, p, 0);   // EVENT_TRACE_CONTROL_QUERY
                if (rc != 0) return "  (query failed rc=" + rc + ")\r\n";
                return string.Format(
                    "  buffers={0} free={1} written={2} eventsLost={3} realtimeBuffersLost={4}\r\n",
                    Marshal.ReadInt32(p, 80), Marshal.ReadInt32(p, 84), Marshal.ReadInt32(p, 92),
                    Marshal.ReadInt32(p, 88), Marshal.ReadInt32(p, 100));
            }
            catch (Exception ex)
            {
                return "  (query exception " + ex.Message + ")\r\n";
            }
            finally
            {
                if (p != IntPtr.Zero) { try { Marshal.FreeHGlobal(p); } catch { } }
            }
        }

        // ------------------------------------------------------------------ session helpers

        private static IntPtr BuildProps()
        {
            int total = PropsSize + (SessionName.Length + 1) * 2;
            total = (total + 7) & ~7;

            IntPtr p = Marshal.AllocHGlobal(total);
            Zero(p, total);
            Marshal.WriteInt32(p, 0, total);                        // Wnode.BufferSize
            Marshal.WriteInt32(p, 40, 1);                           // Wnode.ClientContext = QPC
            // BufferSize is in KILOBYTES. Filling in 64*1024 here made ETW use
            // 8MB buffers (its cap) x MinimumBuffers = 512MB of committed memory
            // in the service process. 64 = 64KB per buffer.
            Marshal.WriteInt32(p, 48, 64);                          // BufferSize (KB)
            Marshal.WriteInt32(p, 52, 32);                          // MinimumBuffers
            Marshal.WriteInt32(p, 56, 128);                         // MaximumBuffers
            Marshal.WriteInt32(p, 64, (int)Native.EVENT_TRACE_REAL_TIME_MODE);
            Marshal.WriteInt32(p, 68, 1);                           // FlushTimer (seconds)
            Marshal.WriteInt32(p, 112, 0);                          // LogFileNameOffset
            Marshal.WriteInt32(p, 116, 120);                        // LoggerNameOffset
            WriteString(p, 120, SessionName);
            return p;
        }

        private static bool SessionExists()
        {
            IntPtr p = IntPtr.Zero;
            try
            {
                p = BuildProps();
                return Native.ControlTraceW(0, SessionName, p, 0) == 0;   // EVENT_TRACE_CONTROL_QUERY
            }
            catch { return false; }
            finally { if (p != IntPtr.Zero) Marshal.FreeHGlobal(p); }
        }

        private static void StopSession()
        {
            IntPtr p = IntPtr.Zero;
            try
            {
                p = BuildProps();
                Native.ControlTraceW(0, SessionName, p, Native.EVENT_TRACE_CONTROL_STOP);
            }
            catch { }
            finally { if (p != IntPtr.Zero) Marshal.FreeHGlobal(p); }
        }

        private static void WaitSessionGone(int timeoutMs)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < end)
            {
                if (!SessionExists()) return;
                Thread.Sleep(100);
            }
        }

        // ------------------------------------------------------------------ events

        private void OnEvent(IntPtr rec)
        {
            try
            {
                TotalCallbacks++;

                long nowSec = DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond;
                int secSlot = (int)(nowSec & 63);
                if (_secStamp[secSlot] != nowSec)
                {
                    _secStamp[secSlot] = nowSec;
                    _secCount[secSlot] = 0;
                }
                _secCount[secSlot]++;

                int id = (ushort)Marshal.ReadInt16(rec, 40);   // EVENT_HEADER.EventDescriptor.Id
                if (id >= 0 && id < 256) Interlocked.Increment(ref _idCount[id]);
                if (id != EvTcpSendV4 && id != EvTcpSendV6 && id != EvUdpSendV4 && id != EvUdpSendV6) return;

                int len = (ushort)Marshal.ReadInt16(rec, 86);  // EVENT_RECORD.UserDataLength
                if (len < 8) return;

                // x64 EVENT_RECORD: EventHeader(80) + BufferContext(4) + ExtendedDataCount(2)
                // + UserDataLength(2) => ExtendedData @88, UserData @96, UserContext @104.
                IntPtr data = Marshal.ReadIntPtr(rec, 96);     // EVENT_RECORD.UserData
                if (data == IntPtr.Zero) return;

                int pid = Marshal.ReadInt32(data, 0);          // payload: PID, size, daddr, saddr, ...
                int size = Marshal.ReadInt32(data, 4);
                if (pid <= 0 || size <= 0) return;

                // Seewo shuttles the camera stream between its own processes over 127.0.0.1.
                // That must not count as "uploading".
                if (IsLoopback(data, id, len)) return;

                if (id >= 0 && id < 256) Interlocked.Add(ref _idBytes[id], size);
                Add(pid, size);

                string ip = RemoteIp(data, id, len);
                if (ip != null) AddIp(pid, ip, size);

                TotalEvents++;
            }
            catch { }
        }

        private static bool IsLoopback(IntPtr data, int id, int len)
        {
            if (id == EvTcpSendV4 || id == EvUdpSendV4)
            {
                if (len < 12) return false;
                return Marshal.ReadByte(data, 8) == 127;
            }

            if (id == EvTcpSendV6 || id == EvUdpSendV6)
            {
                if (len < 24) return false;

                bool zeros = true;
                for (int i = 0; i < 15; i++)
                {
                    if (Marshal.ReadByte(data, 8 + i) != 0) { zeros = false; break; }
                }
                if (zeros && Marshal.ReadByte(data, 23) == 1) return true;   // ::1

                bool mapped = true;
                for (int i = 0; i < 10; i++)
                {
                    if (Marshal.ReadByte(data, 8 + i) != 0) { mapped = false; break; }
                }
                if (mapped
                    && Marshal.ReadByte(data, 18) == 0xFF
                    && Marshal.ReadByte(data, 19) == 0xFF
                    && Marshal.ReadByte(data, 20) == 127) return true;       // ::ffff:127.x.x.x
            }

            return false;
        }

        /// <summary>Remote (destination) address of a send event, or null if unparsable.</summary>
        private static string RemoteIp(IntPtr data, int id, int len)
        {
            try
            {
                if (id == EvTcpSendV4 || id == EvUdpSendV4)
                {
                    if (len < 12) return null;
                    byte[] b = new byte[4];
                    Marshal.Copy(IntPtr.Add(data, 8), b, 0, 4);
                    string s = new IPAddress(b).ToString();
                    return s == "0.0.0.0" ? null : s;
                }

                if (id == EvTcpSendV6 || id == EvUdpSendV6)
                {
                    if (len < 24) return null;
                    byte[] b = new byte[16];
                    Marshal.Copy(IntPtr.Add(data, 8), b, 0, 16);
                    IPAddress ip = new IPAddress(b);
                    if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
                    string s = ip.ToString();
                    return s == "::" || s == "0.0.0.0" ? null : s;
                }
            }
            catch { }
            return null;
        }

        private void Add(int pid, int size)
        {
            long now = NowSec();
            int slot = (int)(now & 7);

            Bucket b;
            lock (_mapLock)
            {
                if (!_map.TryGetValue(pid, out b))
                {
                    b = new Bucket();
                    _map[pid] = b;
                }
            }

            lock (b)
            {
                if (b.Sec[slot] != now)
                {
                    b.Sec[slot] = now;
                    b.Bytes[slot] = 0;
                }
                b.Bytes[slot] += size;
            }

            if ((DateTime.UtcNow - _lastSweep).TotalSeconds > 30) Sweep();
        }

        private void AddIp(int pid, string ip, int size)
        {
            if (string.IsNullOrEmpty(ip)) return;

            long now = NowSec();
            int slot = (int)(now & 7);

            Dictionary<string, Bucket> byIp;
            Bucket b;
            lock (_mapLock)
            {
                if (!_ipMap.TryGetValue(pid, out byIp))
                {
                    byIp = new Dictionary<string, Bucket>();
                    _ipMap[pid] = byIp;
                }
                if (!byIp.TryGetValue(ip, out b))
                {
                    b = new Bucket();
                    byIp[ip] = b;
                }
            }

            lock (b)
            {
                if (b.Sec[slot] != now)
                {
                    b.Sec[slot] = now;
                    b.Bytes[slot] = 0;
                }
                b.Bytes[slot] += size;
            }
        }

        /// <summary>
        /// Top remote IP addresses this process sent to in the last windowSeconds,
        /// ordered by bytes/second. Useful for showing where Seewo is uploading.
        /// </summary>
        public List<KeyValuePair<string, int>> GetTopIps(int pid, int windowSeconds, int max)
        {
            List<KeyValuePair<string, int>> list = new List<KeyValuePair<string, int>>();
            if (windowSeconds < 1) windowSeconds = 1;
            if (windowSeconds > 7) windowSeconds = 7;

            Dictionary<string, Bucket> byIp;
            lock (_mapLock)
            {
                if (!_ipMap.TryGetValue(pid, out byIp)) return list;
            }

            List<KeyValuePair<string, Bucket>> items = new List<KeyValuePair<string, Bucket>>();
            lock (_mapLock)
            {
                foreach (KeyValuePair<string, Bucket> kv in byIp)
                    items.Add(kv);
            }

            long now = NowSec();
            foreach (KeyValuePair<string, Bucket> kv in items)
            {
                long total = 0;
                lock (kv.Value)
                {
                    for (int i = 0; i < 8; i++)
                    {
                        if (kv.Value.Sec[i] == 0) continue;
                        long age = now - kv.Value.Sec[i];
                        if (age >= 0 && age < windowSeconds) total += kv.Value.Bytes[i];
                    }
                }
                int rate = (int)(total / windowSeconds);
                if (rate > 0) list.Add(new KeyValuePair<string, int>(kv.Key, rate));
            }

            list.Sort(delegate(KeyValuePair<string, int> a, KeyValuePair<string, int> b)
            {
                return b.Value.CompareTo(a.Value);
            });
            if (max > 0 && list.Count > max)
                list.RemoveRange(max, list.Count - max);
            return list;
        }

        /// <summary>Average bytes/second sent by the process over the last windowSeconds.</summary>
        public int GetRate(int pid, int windowSeconds)
        {
            if (windowSeconds < 1) windowSeconds = 1;
            if (windowSeconds > 7) windowSeconds = 7;

            Bucket b;
            lock (_mapLock)
            {
                if (!_map.TryGetValue(pid, out b)) return 0;
            }

            long now = NowSec();
            long total = 0;
            lock (b)
            {
                for (int i = 0; i < 8; i++)
                {
                    if (b.Sec[i] == 0) continue;
                    long age = now - b.Sec[i];
                    if (age >= 0 && age < windowSeconds) total += b.Bytes[i];
                }
            }
            return (int)(total / windowSeconds);
        }

        /// <summary>Snapshot of every pid with outbound traffic in the window.</summary>
        public List<KeyValuePair<int, int>> Snapshot(int windowSeconds)
        {
            List<KeyValuePair<int, int>> list = new List<KeyValuePair<int, int>>();
            int[] pids;
            lock (_mapLock)
            {
                pids = new int[_map.Count];
                _map.Keys.CopyTo(pids, 0);
            }
            foreach (int pid in pids)
            {
                int rate = GetRate(pid, windowSeconds);
                if (rate > 0) list.Add(new KeyValuePair<int, int>(pid, rate));
            }
            return list;
        }

        private void Sweep()
        {
            _lastSweep = DateTime.UtcNow;
            long now = NowSec();
            List<int> dead = new List<int>();
            lock (_mapLock)
            {
                foreach (KeyValuePair<int, Bucket> kv in _map)
                {
                    Bucket b = kv.Value;
                    long newest = 0;
                    lock (b)
                    {
                        for (int i = 0; i < 8; i++)
                            if (b.Sec[i] > newest) newest = b.Sec[i];
                    }
                    if (now - newest > 120) dead.Add(kv.Key);
                }
                foreach (int pid in dead) _map.Remove(pid);

                List<int> deadIpPids = new List<int>();
                foreach (KeyValuePair<int, Dictionary<string, Bucket>> pv in _ipMap)
                {
                    List<string> deadIps = new List<string>();
                    foreach (KeyValuePair<string, Bucket> iv in pv.Value)
                    {
                        long newest = 0;
                        lock (iv.Value)
                        {
                            for (int i = 0; i < 8; i++)
                                if (iv.Value.Sec[i] > newest) newest = iv.Value.Sec[i];
                        }
                        if (now - newest > 120) deadIps.Add(iv.Key);
                    }
                    foreach (string ip in deadIps) pv.Value.Remove(ip);
                    if (pv.Value.Count == 0) deadIpPids.Add(pv.Key);
                }
                foreach (int pid in deadIpPids) _ipMap.Remove(pid);
            }
        }

        private static long NowSec()
        {
            return DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond;
        }

        private static void Zero(IntPtr p, int len)
        {
            byte[] z = new byte[len];
            Marshal.Copy(z, 0, p, len);
        }

        private static void WriteString(IntPtr basePtr, int offset, string s)
        {
            byte[] bytes = Encoding.Unicode.GetBytes(s + "\0");
            Marshal.Copy(bytes, 0, new IntPtr(basePtr.ToInt64() + offset), bytes.Length);
        }
    }
}
