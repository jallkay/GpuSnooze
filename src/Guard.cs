// The app's side of keeping apps off the NVIDIA GPU: when to ask the helper for the block (see Block.cs), which apps have
// been approved, and spotting an app that would normally use the GPU so it can be asked about.
//
// An approved app is let through as it starts. Starting is noticed within a tenth of a second, and games take longer
// than that to choose their graphics. An app that was already open when it's approved has to be restarted.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace GpuSnooze
{
    class GpuUser
    {
        public string Path, Label;
    }

    class GpuGuard
    {
        readonly Settings settings;
        internal Func<bool> Installed = delegate { return Block.Installed; };
        internal Action<bool> Send;                              // tests put their own here, as below
        internal Func<long, string> PathOf = Native.ProcessPath;
        internal Func<string, bool> Prefers = HighPerformance;
        public Action<GpuUser> Ask;                              // raised on the engine's thread

        readonly Dictionary<long, KeyValuePair<long, string>> paths = new Dictionary<long, KeyValuePair<long, string>>(); // by process id: when it started, and where it is
        readonly HashSet<string> asked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Block.Request request;
        double allowUntil, screenFrom = -1, now;
        bool allowTillMains;
        long lastFront;
        public volatile bool Wanted;                             // the block has been asked for
        public volatile string Status = "Off";
        public volatile bool Watching;                           // blocking, with approved apps to look out for
        public volatile bool RedoScreens;                        // a screen arrived while apps were being kept off

        public GpuGuard(Settings settings)
        {
            this.settings = settings;
            Send = delegate(bool on)
            {
                if (request == null) { if (!on) return; request = new Block.Request(); }
                request.On = on;
            };
        }

        public void Close() { if (request != null) request.Dispose(); request = null; Wanted = false; }

        // ---------- approved apps ----------
        static List<string> List(string text) { return new List<string>(text.Split(new char[] { '|' }, StringSplitOptions.RemoveEmptyEntries)); }

        public List<string> Allowed { get { return List(settings.Text("gpu.allowed", "")); } }

        // Null, or why not.
        public string Allow(string path)
        {
            if (path.IndexOfAny(new char[] { '|', ';', '=' }) >= 0) return "That app's folder has a character in its name that can't be saved here.";
            List<string> l = Allowed;
            if (!l.Exists(delegate(string x) { return x.Equals(path, StringComparison.OrdinalIgnoreCase); })) l.Add(path);
            return settings.Set("gpu.allowed", string.Join("|", l.ToArray())) ? null : "That couldn't be saved.";
        }

        public void Forget(string path)
        {
            List<string> l = Allowed;
            l.RemoveAll(delegate(string x) { return x.Equals(path, StringComparison.OrdinalIgnoreCase); });
            settings.Set("gpu.allowed", string.Join("|", l.ToArray()));
        }

        public void NeverAsk(string path)
        {
            List<string> l = List(settings.Text("gpu.never", ""));
            if (path.IndexOfAny(new char[] { '|', ';', '=' }) < 0) l.Add(path);
            settings.Set("gpu.never", string.Join("|", l.ToArray()));
        }

        // From the tray: let anything use it, for so many minutes or until it's plugged in (0).
        public void AllowAll(int minutes)
        {
            allowTillMains = minutes == 0;
            allowUntil = minutes > 0 ? now + minutes * 60 : 0;
        }

        public void BlockAgain() { allowTillMains = false; allowUntil = 0; }

        public bool AllowedForNow { get { return allowTillMains || now < allowUntil; } }

        // ---------- every look ----------
        // 'nvidiaScreen': the GPU is drawing a screen. 'otherScreen': there's any screen besides the laptop's own.
        public void Tick(double up, bool onBattery, Dictionary<long, ProcInfo> procs, long front, bool nvidiaScreen, bool otherScreen)
        {
            now = up;
            if (!Installed() || !settings.On("gpu.block", true)) { Set(false, "Off"); return; }
            if (!onBattery) { allowTillMains = false; allowUntil = 0; Set(false, "Waiting for battery"); return; }
            if (screenFrom >= 0 && (up - screenFrom > 60 || (up - screenFrom > 10 && !otherScreen))) screenFrom = -1; // it was only the laptop's own waking up
            if (nvidiaScreen || screenFrom >= 0) { Set(false, "Not blocking, because a screen may need it"); return; }
            if (allowTillMains) { Set(false, "Apps can use it until you plug in"); return; }
            if (up < allowUntil) { Set(false, "Apps can use it for another " + Math.Ceiling((allowUntil - up) / 60) + " min"); return; }
            string running = Running(procs);
            if (running != null) { Set(false, running + " is open, and you've allowed it"); return; }
            Set(true, "Keeping apps off it");
            Front(procs, front);
        }

        void Set(bool on, string status)
        {
            Status = status;
            Watching = on && settings.Text("gpu.allowed", "").Length > 0;
            if (on == Wanted) return;
            Wanted = on;
            Send(on);
        }

        public void ScreenArrived()
        {
            if (Wanted) RedoScreens = true;
            screenFrom = now;
        }

        string Where(long pid, ProcInfo p)
        {
            KeyValuePair<long, string> k;
            if (paths.TryGetValue(pid, out k) && k.Key == p.Created) return k.Value;
            string path = PathOf(pid);
            if (paths.Count > 2000) paths.Clear();
            paths[pid] = new KeyValuePair<long, string>(p.Created, path);
            return path;
        }

        // The name of an approved app that's open, or null.
        string Running(Dictionary<long, ProcInfo> procs)
        {
            List<string> allowed = Allowed;
            if (allowed.Count == 0 || procs == null) return null;
            Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string a in allowed) names[Path.GetFileNameWithoutExtension(a)] = a;
            foreach (KeyValuePair<long, ProcInfo> kv in procs)
            {
                if (!names.ContainsKey(kv.Value.Name)) continue;
                string path = Where(kv.Key, kv.Value);
                if (path != null && allowed.Exists(delegate(string x) { return x.Equals(path, StringComparison.OrdinalIgnoreCase); })) return kv.Value.Name;
            }
            return null;
        }

        // An app has come to the front. If it looks like one that wants the GPU, ask about it, once.
        void Front(Dictionary<long, ProcInfo> procs, long front)
        {
            ProcInfo p;
            if (front == lastFront || front == 0 || procs == null || !procs.TryGetValue(front, out p)) return;
            lastFront = front;
            if (Ask == null || !settings.On("notify.gpu", true)) return;
            string path = Where(front, p);
            if (path == null || !(IsGame(path) || Prefers(path)) || !asked.Add(path)) return;
            if (List(settings.Text("gpu.never", "")).Exists(delegate(string x) { return x.Equals(path, StringComparison.OrdinalIgnoreCase); })) return;
            GpuUser u = new GpuUser();
            u.Path = path;
            u.Label = NameOf(path);
            Log.Write("Asked whether " + u.Label + " may use the NVIDIA GPU.");
            Ask(u);
        }

        // Where the game shops put their games. Their launchers, and the small programs that come with games, don't count.
        public static bool IsGame(string path)
        {
            if (!Regex.IsMatch(path, @"\\(steamapps\\common|XboxGames|Epic Games|GOG Games|GOG Galaxy\\Games|Riot Games|Ubisoft Game Launcher\\games|EA Games|Origin Games|Battle\.net\\Games)\\[^\\]+\\", RegexOptions.IgnoreCase)) return false;
            return !Regex.IsMatch(path, @"\\Epic Games\\Launcher\\|\\Riot Client\\|crash|redist|setup|unins|anticheat|\\_CommonRedist\\|helper|report|\\launcher\.exe$|webhelper", RegexOptions.IgnoreCase);
        }

        // Set to "High performance" in Windows' own graphics settings.
        static bool HighPerformance(string path)
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences"))
                return k != null && Convert.ToString(k.GetValue(path), Fmt.Inv).IndexOf("GpuPreference=2", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string NameOf(string path)
        {
            try
            {
                string p = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).ProductName;
                if (!string.IsNullOrEmpty(p) && p.Trim().Length > 1 && p.Length <= 40) return p.Trim();
            }
            catch (IOException) { }
            catch (ArgumentException) { }
            return Path.GetFileNameWithoutExtension(path);
        }
    }
}
