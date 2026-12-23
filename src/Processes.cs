// Which programs are running, and what to call them. Plain system calls, no WMI.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GpuSnooze
{
    class ProcInfo
    {
        public string Name;
        public long Cpu;      // user + kernel, 100 ns units
        public long Parent;   // the id of the process that started it
        public long Created;  // FILETIME: tells a reused process id from the same process
        public int Session = -1; // 0 for Windows services, then one for each user signed in
    }

    // Process snapshots through NtQuerySystemInformation, reusing one buffer. With 330 programs running, one takes 5 to
    // 8 ms. Recent Windows can list just the ids in 0.06 ms, so that's used to see whether a new one is due. Older
    // versions make that list from the full one, which saves nothing, so there it isn't used.
    class ProcSnapshot
    {
        IntPtr buf = IntPtr.Zero;
        int len = 1 << 20;
        Dictionary<long, ProcInfo> last = new Dictionary<long, ProcInfo>();
        readonly long selfPid = Process.GetCurrentProcess().Id;
        int[] ids = new int[4096];

        // Set by Measure: the list of ids is much cheaper than a snapshot.
        public bool CanPeek { get; private set; }

        public void Measure()
        {
            Take();
            AnyNew();
            Stopwatch w = Stopwatch.StartNew();
            for (int i = 0; i < 3; i++) Take();
            double full = w.Elapsed.TotalMilliseconds;
            w = Stopwatch.StartNew();
            for (int i = 0; i < 3; i++) AnyNew();
            CanPeek = w.Elapsed.TotalMilliseconds * 4 < full;
        }

        // Has anything started since the last snapshot? True if it can't tell.
        public bool AnyNew()
        {
            int used;
            if (!Native.K32EnumProcesses(ids, ids.Length * 4, out used)) return true;
            if (used >= ids.Length * 4) { ids = new int[ids.Length * 2]; return true; }
            for (int i = 0; i < used / 4; i++) if (!last.ContainsKey(ids[i])) return true;
            return false;
        }

        static string Short(string n)
        {
            return n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n.Substring(0, n.Length - 4) : n;
        }

        public Dictionary<long, ProcInfo> Take()
        {
            if (IntPtr.Size != 8) return null;
            try
            {
                while (true)
                {
                    if (buf == IntPtr.Zero) buf = Marshal.AllocHGlobal(len);
                    int ret;
                    int st = Native.NtQuerySystemInformation(5, buf, len, out ret);
                    if (st == unchecked((int)0xC0000004))
                    {
                        Marshal.FreeHGlobal(buf);
                        buf = IntPtr.Zero;
                        len = Math.Max(len * 2, ret + 65536);
                        if (len > (64 << 20)) { len = 1 << 20; return null; }
                        continue;
                    }
                    if (st != 0) return null;
                    break;
                }
                Dictionary<long, ProcInfo> result = new Dictionary<long, ProcInfo>(last.Count + 16);
                long offset = 0;
                while (true)
                {
                    IntPtr p = new IntPtr(buf.ToInt64() + offset);
                    int next = Marshal.ReadInt32(p, 0x00);
                    long pid = Marshal.ReadIntPtr(p, 0x50).ToInt64();
                    ProcInfo pi = new ProcInfo();
                    pi.Created = Marshal.ReadInt64(p, 0x20);
                    pi.Parent = Marshal.ReadIntPtr(p, 0x58).ToInt64();
                    pi.Session = Marshal.ReadInt32(p, 0x64);
                    pi.Cpu = Marshal.ReadInt64(p, 0x28) + Marshal.ReadInt64(p, 0x30);
                    ProcInfo old;
                    if (last.TryGetValue(pid, out old) && old.Created == pi.Created) pi.Name = old.Name; // saves re-reading the name
                    else
                    {
                        int nameBytes = (ushort)Marshal.ReadInt16(p, 0x38);
                        IntPtr nameBuf = Marshal.ReadIntPtr(p, 0x40);
                        pi.Name = (nameBuf == IntPtr.Zero || nameBytes == 0) ? (pid == 0 ? "Idle" : "System") : Short(Marshal.PtrToStringUni(nameBuf, nameBytes / 2));
                        if (pid == selfPid) pi.Name = About.Name;
                    }
                    result[pid] = pi;
                    if (next == 0) break;
                    offset += next;
                }
                last = result;
                return result;
            }
            catch { return null; }
        }
    }

    // Plain names for programs people won't recognise.
    static class Names
    {
        static readonly Dictionary<string, string> Known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "msedge", "Microsoft Edge" }, { "chrome", "Google Chrome" }, { "firefox", "Firefox" }, { "steam", "Steam" },
            { "steamwebhelper", "Steam (web helper)" }, { "EpicGamesLauncher", "Epic Games Launcher" }, { "EpicWebHelper", "Epic Games Launcher (web helper)" },
            { "MsMpEng", "Microsoft Defender" }, { "explorer", "Windows desktop (explorer)" }, { "taskhostw", "Windows scheduled task (taskhostw)" },
            { "TiWorker", "Windows Update (TiWorker)" }, { "MoUsoCoreWorker", "Windows Update (MoUsoCoreWorker)" }, { "backgroundTaskHost", "Windows app background task" },
            { "dllhost", "Windows helper (dllhost)" }, { "RuntimeBroker", "Windows app helper (RuntimeBroker)" }, { "WmiPrvSE", "Windows management (WMI)" },
            { "msedgewebview2", "An app's web view (msedgewebview2)" }, { "RazerAppEngine", "Razer Synapse" }, { "nvcontainer", "NVIDIA App (nvcontainer)" },
            { "HWiNFO64", "HWiNFO" }, { "ms-teams", "Microsoft Teams" }, { "LogonUI", "Lock screen" }, { "LockApp", "Lock screen" },
            { "conhost", "Console window (conhost)" }, { "System", "Windows itself" }, { "SearchHost", "Windows search" }, { "smartscreen", "Windows SmartScreen" }
        };

        public static string Friendly(string process)
        {
            string f;
            return Known.TryGetValue(process, out f) ? f : process;
        }

        // Started on behalf of something else, so it's the something else that matters.
        static readonly HashSet<string> Helpers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "conhost", "OpenConsole", "smartscreen", "RuntimeBroker", "backgroundTaskHost", "dllhost", "consent", "WerFault", "taskhostw", "sihost", "rundll32", "ApplicationFrameHost",
            "SearchProtocolHost", "SearchFilterHost", "cmd", "powershell", "pwsh", "bash", "sh", "wscript", "cscript"
        };

        public static bool IsHelper(string process) { return Helpers.Contains(process); }

        // Half the updaters in the world are called Update.exe, so for these the folder's name goes with it.
        static readonly HashSet<string> Common = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "update", "updater", "setup", "install", "installer", "launcher", "helper", "service", "agent", "app", "main", "client", "crashpad_handler", "java", "javaw", "python", "pythonw", "node", "electron"
        };

        public static bool IsCommon(string process) { return Common.Contains(process); }

        // "Update (Discord)" for ...\Discord\Update.exe; otherwise just the name. Version folders such as app-1.2.3 are passed over.
        public static string WithFolder(string process, string path)
        {
            if (path == null || !IsCommon(process)) return process;
            string[] parts = path.Split('\\');
            for (int i = parts.Length - 2; i > 0; i--)
            {
                string p = parts[i];
                if (p.Equals("bin", StringComparison.OrdinalIgnoreCase) || p.Equals("current", StringComparison.OrdinalIgnoreCase) || p.IndexOfAny("0123456789".ToCharArray()) >= 0) continue;
                return process + " (" + p + ")";
            }
            return process;
        }

        // Busy whenever the GPU wakes, because they do the waking work. They're a result of a wake, not a cause.
        static readonly HashSet<string> Effects = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "System", "Idle", "dwm", "csrss", "NVDisplay.Container", "WUDFHost", "Registry", "Memory Compression", "Secure System", "smss", "wininit", About.Name
        };

        public static bool IsEffect(string process) { return Effects.Contains(process); }
    }
}
