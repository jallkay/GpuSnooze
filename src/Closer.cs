// Closing an app the polite way, once you've said so.
//
//   1. Its windows are asked to close, just as if you'd pressed the X, so it can offer to save your work.
//   2. If it's then only running out of sight, by the clock, Windows' Restart Manager asks it to finish. That's what
//      installers use: the app is told it's being closed and can refuse.
// Nothing is ever forced. An app that says no is left running, and the pop-up says so.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace GpuSnooze
{
    enum Outcome { Closed, Asking, StillRunning }

    static class Closer
    {
        [DllImport("user32.dll")] static extern bool EnumWindows(EachWindow each, IntPtr p);
        delegate bool EachWindow(IntPtr window, IntPtr p);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint which);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll", SetLastError = true)] static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);

        [StructLayout(LayoutKind.Sequential)]
        struct UniqueProcess { public int Pid; public uint StartLow, StartHigh; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct AppFound
        {
            public UniqueProcess Process;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Service;
            public int Type;
            public uint Status, Session;
            [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] AppFound[] apps, out uint rebootReasons);
        [DllImport("rstrtmgr.dll")] static extern int RmCancelCurrentTask(uint session);
        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmStartSession(out uint session, int flags, StringBuilder key);
        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmRegisterResources(uint session, uint files, string[] fileNames, uint apps, [In] UniqueProcess[] processes, uint services, string[] serviceNames);
        [DllImport("rstrtmgr.dll")] static extern int RmShutdown(uint session, uint flags, IntPtr progress);
        [DllImport("rstrtmgr.dll")] static extern int RmEndSession(uint session);

        // The app's windows, including minimised ones and any on another virtual desktop: each might have work to save.
        static List<IntPtr> Windows(HashSet<long> pids)
        {
            List<IntPtr> l = new List<IntPtr>();
            EnumWindows(delegate(IntPtr w, IntPtr unused)
            {
                uint pid;
                GetWindowThreadProcessId(w, out pid);
                if (pids.Contains(pid) && IsWindowVisible(w) && GetWindow(w, 4) == IntPtr.Zero) l.Add(w); // 4: owned by another window
                return true;
            }, IntPtr.Zero);
            return l;
        }

        // 'running' lists the app's processes at this moment.
        public static Outcome Close(Func<Dictionary<long, ProcInfo>> running, int patience)
        {
            Dictionary<long, ProcInfo> procs = running();
            if (procs.Count == 0) return Outcome.Closed;
            List<IntPtr> windows = Windows(new HashSet<long>(procs.Keys));
            foreach (IntPtr w in windows) PostMessage(w, 0x0010, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE
            if (windows.Count > 0)
            {
                Stopwatch s = Stopwatch.StartNew();
                while (s.ElapsedMilliseconds < patience)
                {
                    Thread.Sleep(250);
                    procs = running();
                    if (procs.Count == 0) return Outcome.Closed;
                    windows = Windows(new HashSet<long>(procs.Keys));
                    if (windows.Count == 0) break;
                }
                if (windows.Count > 0) return Outcome.Asking; // probably wants to know about saving something
            }
            // Out of sight now, or it was all along. A moment first, in case it's finishing by itself.
            for (int i = 0; i < 8; i++) { Thread.Sleep(250); procs = running(); if (procs.Count == 0) return Outcome.Closed; }
            Ask(procs);
            for (int i = 0; i < 16; i++) { Thread.Sleep(250); if (running().Count == 0) return Outcome.Closed; }
            return Windows(new HashSet<long>(running().Keys)).Count > 0 ? Outcome.Asking : Outcome.StillRunning;
        }

        static void Ask(Dictionary<long, ProcInfo> procs)
        {
            uint session;
            if (RmStartSession(out session, 0, new StringBuilder(64)) != 0) return;
            try
            {
                List<UniqueProcess> l = new List<UniqueProcess>();
                foreach (KeyValuePair<long, ProcInfo> kv in procs)
                {
                    UniqueProcess u = new UniqueProcess();
                    u.Pid = (int)kv.Key;
                    u.StartLow = (uint)(kv.Value.Created & 0xFFFFFFFF); // so a reused process id can't be closed by mistake
                    u.StartHigh = (uint)(kv.Value.Created >> 32);
                    l.Add(u);
                }
                if (RmRegisterResources(session, 0, null, (uint)l.Count, l.ToArray(), 0, null) != 0) return;
                // Only for ordinary windowed programs. To a command-line one Windows sends Ctrl+C, which would also stop
                // everything else that shares its console.
                AppFound[] found = new AppFound[l.Count + 8];
                uint needed, count = (uint)found.Length, why;
                if (RmGetList(session, out needed, ref count, found, out why) != 0) return;
                for (int i = 0; i < count; i++) if (found[i].Type < 0 || found[i].Type > 2) return;
                using (new Timer(delegate { RmCancelCurrentTask(session); }, null, 12000, Timeout.Infinite)) // it waits half a minute for one that won't
                    RmShutdown(session, 0, IntPtr.Zero); // 0: never by force
            }
            finally { RmEndSession(session); }
        }
    }

    // Is this a fair moment, and is the app doing something for you that a processor figure doesn't show?
    static class InUse
    {
        [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);

        // Someone's there, and not in a full-screen film, game or presentation.
        public static bool CanInterrupt()
        {
            int state;
            return Native.IdleMs() < 60000 && SHQueryUserNotificationState(out state) == 0 && state == 5;
        }

        // Exe paths of desktop programs, and package names of store apps, that have the camera or microphone open.
        public static List<string> Recording() { return Recording(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\"); }

        internal static List<string> Recording(RegistryKey root, string under)
        {
            List<string> l = new List<string>();
            foreach (string what in new string[] { "microphone", "webcam" })
                foreach (string kind in new string[] { "", "\\NonPackaged" })
                    using (RegistryKey k = root.OpenSubKey(under + what + kind))
                    {
                        if (k == null) continue;
                        foreach (string name in k.GetSubKeyNames())
                            using (RegistryKey a = k.OpenSubKey(name))
                            {
                                object start = a == null ? null : a.GetValue("LastUsedTimeStart"), end = a == null ? null : a.GetValue("LastUsedTimeStop");
                                if (start is long && end is long && (long)start != 0 && (long)end == 0) l.Add(name.Replace('#', '\\')); // started, not stopped
                            }
                    }
            return l;
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class DeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, int states, out IntPtr devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDevice { [PreserveSig] int Activate(ref Guid id, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result); }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISessionManager
        {
            [PreserveSig] int GetAudioSessionControl(IntPtr id, int flags, out IntPtr control);
            [PreserveSig] int GetSimpleAudioVolume(IntPtr id, int flags, out IntPtr volume);
            [PreserveSig] int GetSessionEnumerator(out ISessionList list);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISessionList
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetSession(int i, [MarshalAs(UnmanagedType.IUnknown)] out object session);
        }

        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISession
        {
            [PreserveSig] int GetState(out int state);
            [PreserveSig] int GetDisplayName(out IntPtr name);
            [PreserveSig] int SetDisplayName(IntPtr name, IntPtr context);
            [PreserveSig] int GetIconPath(out IntPtr path);
            [PreserveSig] int SetIconPath(IntPtr path, IntPtr context);
            [PreserveSig] int GetGroupingParam(out Guid group);
            [PreserveSig] int SetGroupingParam(ref Guid group, IntPtr context);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr events);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr events);
            [PreserveSig] int GetSessionIdentifier(out IntPtr id);
            [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
            [PreserveSig] int GetProcessId(out uint pid);
        }

        // Process ids with a sound stream running on the speakers or microphone in use. Only the default devices are looked
        // at: opening the others could be what wakes the GPU. Null if it can't tell.
        public static List<long> Sounding()
        {
            List<long> l = new List<long>();
            object e = null;
            try
            {
                e = new DeviceEnumerator();
                foreach (int[] which in new int[][] { new int[] { 0, 1 }, new int[] { 0, 2 }, new int[] { 1, 2 } }) // speakers, call speakers, microphone
                {
                    IDevice device;
                    int r = ((IDeviceEnumerator)e).GetDefaultAudioEndpoint(which[0], which[1], out device);
                    if (r == unchecked((int)0x80070490)) continue; // there isn't one
                    if (r != 0) return null;
                    Guid id = typeof(ISessionManager).GUID;
                    object manager;
                    ISessionList list;
                    int count;
                    if (device.Activate(ref id, 23, IntPtr.Zero, out manager) != 0 || ((ISessionManager)manager).GetSessionEnumerator(out list) != 0 || list.GetCount(out count) != 0) return null;
                    for (int i = 0; i < count; i++)
                    {
                        object o;
                        int state;
                        uint pid;
                        if (list.GetSession(i, out o) != 0) return null;
                        ISession s = (ISession)o;
                        if (s.GetState(out state) == 0 && state == 1) { s.GetProcessId(out pid); if (pid != 0) l.Add(pid); }
                    }
                }
                return l;
            }
            catch (COMException) { return null; }
            catch (InvalidCastException) { return null; }
            finally { if (e != null) Marshal.ReleaseComObject(e); }
        }
    }
}
