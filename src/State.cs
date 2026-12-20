using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace SeewoNotice
{
    /// <summary>Blittable snapshot shared between the service and the overlay.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct NoticeState
    {
        public uint Magic;        // 'SCWN'
        public uint Version;
        public uint Flags;
        public uint Seq;
        public long UpdatedTicks; // DateTime.UtcNow.Ticks
        public long CamSince;     // FILETIME of the active camera session
        public int CamPid;
        public int MicPid;
        public int UpPid;
        public int UpBps;
        public int Extra0;
        public int Extra1;
    }

    internal static class StateFlags
    {
        public const uint Magic = 0x5343574E; // SCWN
        public const uint Version = 3;

        public const uint Camera = 0x01;
        public const uint Mic = 0x02;
        public const uint Upload = 0x04;
        public const uint Seewo = 0x08;
        public const uint EtwOk = 0x10;
        public const uint Red = 0x20;

        public const int NameOffset = 64;
        public const int NameBytes = 512;
        public const long RegionSize = 4096;
    }

    internal sealed class StateWriter : IDisposable
    {
        private const string MapName = @"Global\SeewoCameraNotice.v3";

        private MemoryMappedFile _mmf;
        private MemoryMappedViewAccessor _view;
        private uint _seq;

        public bool Open(out string error)
        {
            error = null;
            try
            {
                MemoryMappedFileSecurity sec = new MemoryMappedFileSecurity();
                sec.SetAccessRuleProtection(true, false);

                SecurityIdentifier everyone = new SecurityIdentifier(WellKnownSidType.WorldSid, null);
                sec.AddAccessRule(new AccessRule<MemoryMappedFileRights>(
                    everyone, MemoryMappedFileRights.Read, AccessControlType.Allow));

                SecurityIdentifier admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                sec.AddAccessRule(new AccessRule<MemoryMappedFileRights>(
                    admins, MemoryMappedFileRights.FullControl, AccessControlType.Allow));

                SecurityIdentifier system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
                sec.AddAccessRule(new AccessRule<MemoryMappedFileRights>(
                    system, MemoryMappedFileRights.FullControl, AccessControlType.Allow));

                try
                {
                    _mmf = MemoryMappedFile.CreateNew(MapName, StateFlags.RegionSize,
                        MemoryMappedFileAccess.ReadWrite, MemoryMappedFileOptions.None,
                        sec, HandleInheritability.None);
                }
                catch
                {
                    // A stale mapping from a crashed instance may still exist.
                    _mmf = MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.ReadWrite);
                }

                _view = _mmf.CreateViewAccessor(0, StateFlags.RegionSize, MemoryMappedFileAccess.ReadWrite);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.GetType().Name + ": " + ex.Message;
                Dispose();
                return false;
            }
        }

        public void Write(NoticeState st, string appName)
        {
            if (_view == null) return;
            try
            {
                st.Magic = StateFlags.Magic;
                st.Version = StateFlags.Version;
                st.Seq = ++_seq;
                st.UpdatedTicks = DateTime.UtcNow.Ticks;
                _view.Write<NoticeState>(0, ref st);

                byte[] raw = Encoding.UTF8.GetBytes(appName == null ? "" : appName);
                int n = raw.Length;
                if (n > StateFlags.NameBytes - 1) n = StateFlags.NameBytes - 1;
                _view.Write(StateFlags.NameOffset, (byte)0);
                _view.WriteArray<byte>(StateFlags.NameOffset, raw, 0, n);
                _view.Write(StateFlags.NameOffset + n, (byte)0);
            }
            catch { }
        }

        public void Dispose()
        {
            try { if (_view != null) _view.Dispose(); } catch { }
            try { if (_mmf != null) _mmf.Dispose(); } catch { }
            _view = null;
            _mmf = null;
        }
    }

    internal sealed class StateReader : IDisposable
    {
        private const string MapName = @"Global\SeewoCameraNotice.v3";

        private MemoryMappedFile _mmf;
        private MemoryMappedViewAccessor _view;
        private DateTime _lastOpenAttempt = DateTime.MinValue;

        public bool TryRead(out NoticeState st, out string appName)
        {
            st = new NoticeState();
            appName = "";
            if (_view == null)
            {
                if ((DateTime.UtcNow - _lastOpenAttempt).TotalSeconds < 2) return false;
                _lastOpenAttempt = DateTime.UtcNow;
                try
                {
                    _mmf = MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.Read);
                    _view = _mmf.CreateViewAccessor(0, StateFlags.RegionSize, MemoryMappedFileAccess.Read);
                }
                catch
                {
                    Dispose();
                    return false;
                }
            }

            try
            {
                _view.Read<NoticeState>(0, out st);
                if (st.Magic != StateFlags.Magic || st.Version != StateFlags.Version) return false;

                byte[] buf = new byte[StateFlags.NameBytes];
                _view.ReadArray<byte>(StateFlags.NameOffset, buf, 0, buf.Length);
                int len = Array.IndexOf<byte>(buf, 0);
                if (len < 0) len = buf.Length;
                appName = Encoding.UTF8.GetString(buf, 0, len);
                return true;
            }
            catch
            {
                Dispose();
                return false;
            }
        }

        public void Dispose()
        {
            try { if (_view != null) _view.Dispose(); } catch { }
            try { if (_mmf != null) _mmf.Dispose(); } catch { }
            _view = null;
            _mmf = null;
        }
    }
}
