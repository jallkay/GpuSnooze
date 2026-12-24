// Which apps are costing battery without you using them, and when it's fair to say so.
//
// Two things can come of it, on battery only and never more than once an hour:
//   - an app has worked hard in the background for ten minutes
//   - some apps are still running that you haven't used for an hour
// Nothing is ever closed from here: see Popup.cs for the asking and Closer.cs for the closing.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace GpuSnooze
{
    // What to call a program, and whether it's one to offer to close.
    class AppInfo
    {
        public string Label;
        public bool Protected; // security, syncing, remote work, or part of the laptop itself
        public string Key { get { return Label.ToLowerInvariant(); } }

        static readonly HashSet<string> Shells = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "cmd", "powershell", "powershell_ise", "pwsh", "bash", "sh", "zsh", "wsl", "wslhost", "WindowsTerminal", "OpenConsole", "python", "pythonw", "node", "java", "javaw"
        };

        public static bool IsShell(string process) { return Shells.Contains(process); }

        // Whole words only, so that IntelliJ isn't taken for Intel.
        static readonly Regex Keep = new Regex(@"\b(VPN|WireGuard|Tailscale|ZeroTier|Surfshark|Mullvad|Proton|Cloudflare|Zscaler|GlobalProtect|AnyConnect|" +
            @"Citrix|Horizon|Remote Desktop|AnyDesk|TeamViewer|Parsec|RustDesk|" +
            @"Antivirus|Anti-Virus|Security|Defender|Malwarebytes|Norton|McAfee|Kaspersky|Bitdefender|ESET|Sophos|CrowdStrike|SentinelOne|Avast|AVG|Webroot|" +
            @"OneDrive|Google Drive|Dropbox|iCloud|Box|Syncthing|Nextcloud|Backup|Backblaze|Carbonite|Acronis|Veeam|" +
            @"1Password|Bitwarden|LastPass|KeePass|KeePassXC|Dashlane|" +
            @"AMD|Radeon|NVIDIA|Intel|Realtek|Synaptics|Razer|ASUS|Armoury|Dell|Alienware|HP|Omen|Lenovo|Legion|Acer|Predator|MSI|Dragon Center|Gigabyte|Samsung|LG|" +
            @"NVDA|JAWS|ZoomText|Dragon|Tobii|AutoHotkey)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // From what the exe says about itself. Null for Windows' own programs and anything that isn't an app in its own right.
        public static AppInfo From(string process, string path, string product, string description, string company)
        {
            if (string.IsNullOrEmpty(path) || Names.IsEffect(process) || Names.IsHelper(process) || Names.IsCommon(process) || IsShell(process)) return null;
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (path.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase)) return null;
            product = Clean(product);
            if (Regex.IsMatch(product, @"^(Microsoft )?Windows\b", RegexOptions.IgnoreCase)) return null;
            string known = Names.Friendly(process);
            AppInfo a = new AppInfo();
            a.Label = known != process ? known : product.Length > 1 && product.Length <= 40 && product.IndexOf('\\') < 0 ? product : process;
            a.Label = Regex.Replace(a.Label, @"\.(exe|root)$|\s+(Agent|Desktop App)$", "", RegexOptions.IgnoreCase).Trim();
            if (a.Label.Length == 0) a.Label = process;
            a.Protected = Keep.IsMatch(a.Label) || Keep.IsMatch(product) || Keep.IsMatch(Clean(description)) || Keep.IsMatch(Clean(company));
            return a;
        }

        static string Clean(string s) { return s == null ? "" : Regex.Replace(s, @"[®™©]|\((R|TM|C)\)", "", RegexOptions.IgnoreCase).Replace("  ", " ").Trim(); }

        static readonly Dictionary<string, AppInfo> seen = new Dictionary<string, AppInfo>(StringComparer.OrdinalIgnoreCase); // by path

        // Only ever called on the engine's thread.
        public static AppInfo Of(string process, long pid)
        {
            string path = Native.ProcessPath(pid);
            AppInfo a;
            if (path == null || seen.TryGetValue(path, out a)) return path == null ? null : seen[path];
            try
            {
                FileVersionInfo v = FileVersionInfo.GetVersionInfo(path);
                a = From(process, path, v.ProductName, v.FileDescription, v.CompanyName);
            }
            catch (IOException) { a = From(process, path, null, null, null); }
            if (a != null && !Native.MayClose(pid)) a.Protected = true; // running as administrator
            seen[path] = a;
            return a;
        }
    }

    // How many watts a busy core costs on this laptop, learnt from its own battery. Until there's enough to go on it says
    // nothing, and the pop-up gives a share of a core instead.
    class PowerModel
    {
        const int Enough = 45, Most = 3000;
        double n, x, y, xx, xy;

        // One minute on battery with the GPU asleep.
        public void Add(double cores, double watts)
        {
            if (!(cores >= 0) || !(watts > 0) || watts > 60) return;
            if (n >= Most) { n /= 2; x /= 2; y /= 2; xx /= 2; xy /= 2; } // the recent past counts for more
            n++; x += cores; y += watts; xx += cores * cores; xy += cores * watts;
        }

        public double PerCore
        {
            get
            {
                if (n < Enough) return double.NaN;
                double spread = xx / n - (x / n) * (x / n);
                if (spread < 0.03) return double.NaN;
                double w = (xy / n - x / n * (y / n)) / spread;
                return w >= 0.5 && w <= 8 ? w : double.NaN;
            }
        }

        public string Save() { return Csv.Join(Fmt.N(n, "0.###"), Fmt.N(x, "0.####"), Fmt.N(y, "0.####"), Fmt.N(xx, "0.####"), Fmt.N(xy, "0.####")); }

        public void Load(string[] f)
        {
            if (f.Length < 5) return;
            double[] d = new double[5];
            for (int i = 0; i < 5; i++) { d[i] = Fmt.Dbl(f[i]); if (double.IsNaN(d[i]) || d[i] < 0) return; }
            n = d[0]; x = d[1]; y = d[2]; xx = d[3]; xy = d[4];
        }
    }

    class OfferedApp
    {
        public string Key, Label;
        public double Cores, Watts;     // Watts is NaN if it isn't known yet
        public double UnusedFor;        // seconds awake since it was last in front
        public bool Protected;
    }

    // Something worth asking about.
    class Offer
    {
        public bool Busy;               // one app working hard; otherwise apps that aren't being used
        public bool MoreThanUsual;
        public List<OfferedApp> Apps = new List<OfferedApp>();
        public double DrawNow = double.NaN, RemainWh = double.NaN;

        public string Title
        {
            get
            {
                string a = Apps[0].Label;
                if (Busy) return a + (MoreThanUsual ? " is using more power than usual" : " is using a lot of power");
                return Apps.Count == 1 ? "You haven't used " + a + " for a while" : "You haven't used these " + Apps.Count + " apps for a while";
            }
        }

        public static string Share(double cores)
        {
            double p = cores * 100;
            return (p < 1 ? "under 1" : Math.Round(p).ToString("0", Fmt.Inv)) + "% of a processor core";
        }

        public static string About(double watts) { return "about " + Math.Max(0.1, Math.Round(watts, 1)).ToString("0.0", Fmt.Inv) + " W"; }

        // Minutes more this charge would last. NaN if it isn't known, or is too little to mention.
        public double MinutesMore(double watts)
        {
            if (double.IsNaN(watts) || !(DrawNow > 1) || !(RemainWh > 0)) return double.NaN;
            double after = Math.Max(DrawNow * 0.5, DrawNow - watts), m = (RemainWh / after - RemainWh / DrawNow) * 60;
            return m >= 2 ? m : double.NaN;
        }

        public static string Roughly(double minutes)
        {
            double r = minutes < 10 ? Math.Round(minutes) : Math.Round(minutes / 5) * 5;
            return r.ToString("0", Fmt.Inv) + " more minutes";
        }

        // What closing the chosen ones would do.
        public string Gain(ICollection<string> chosen)
        {
            double watts = 0, cores = 0;
            int n = 0;
            foreach (OfferedApp a in Apps) if (chosen.Contains(a.Key)) { watts += a.Watts; cores += a.Cores; n++; }
            if (n == 0) return "Nothing is ticked.";
            string them = n == 1 ? "Closing it" : "Closing them";
            if (double.IsNaN(watts)) return them + " would free up " + Share(cores) + ".";
            double m = MinutesMore(watts);
            return them + " should save " + About(watts) + (double.IsNaN(m) ? "." : ", or roughly " + Roughly(m) + " on this charge.");
        }

        public string Text
        {
            get
            {
                if (!Busy) return "They're still running in the background.".Replace("They're", Apps.Count == 1 ? "It's" : "They're");
                OfferedApp a = Apps[0];
                return "It's been working in the background for 10 minutes, using " + Share(a.Cores) + (double.IsNaN(a.Watts) ? "." : ", or " + About(a.Watts) + ".");
            }
        }

        public static string Unused(double seconds)
        {
            double h = seconds / 3600;
            return h < 1 ? "not used for " + Math.Round(seconds / 60) + " min" : h < 1.75 ? "not used for over an hour" : "not used for about " + Math.Round(h) + " hours";
        }
    }

    class AppWatch
    {
        const int Window = 10;               // minutes looked at
        const double Settle = 600;           // seconds on battery before saying anything
        const double Between = 3600;         // seconds between one pop-up and the next
        const double Learnt = 3600;          // seconds in the background before "usual" means anything
        public const string Header = "app,background_minutes,average_cores,quiet_until";

        class Use
        {
            public AppInfo Info;
            public double[] Ring = new double[Window + 1];   // core-seconds in each of the last minutes
            public double LastFront = -1, FirstSeen;
            public double Background, BackgroundCores;       // seconds and core-seconds, before this window
            public DateTime QuietUntil = DateTime.MinValue;
            public double Sum() { double s = 0; foreach (double d in Ring) s += d; return s; }
        }

        class Known { public long Created; public AppInfo Info; public bool Script; }

        readonly Settings settings;
        readonly Dictionary<string, Use> uses = new Dictionary<string, Use>();
        readonly Dictionary<long, Known> known = new Dictionary<long, Known>();
        readonly long self = Process.GetCurrentProcess().Id;
        readonly int session = Process.GetCurrentProcess().SessionId;
        public readonly PowerModel Model = new PowerModel();
        internal Func<string, long, AppInfo> Identify = AppInfo.Of; // tests put their own here

        Dictionary<long, ProcInfo> last;
        double lastUp, awake, batterySince, nextAsk, coreSeconds, coreTime;
        readonly Dictionary<string, double> minuteUse = new Dictionary<string, double>(); // core-seconds by name, this minute
        int slot;
        long slotMinute;
        bool wasBattery;

        public AppWatch(Settings settings) { this.settings = settings; }

        // ---------- what each app uses ----------
        // The app a process belongs to. A web view belongs to the app that opened it, and anything run from a command line
        // to nobody: it's part of a job someone started on purpose.
        public AppInfo Who(long pid, Dictionary<long, ProcInfo> procs)
        {
            ProcInfo p;
            if (pid == self || pid <= 4 || !procs.TryGetValue(pid, out p) || (p.Session >= 0 && p.Session != session)) return null; // another session: a Windows service, or another user
            Known k;
            if (known.TryGetValue(pid, out k) && k.Created == p.Created) return k.Info;
            k = new Known();
            k.Created = p.Created;
            known[pid] = k; // before looking at the parents, so a loop can't go round
            ProcInfo child = p, parent;
            long id = p.Parent;
            bool script = false;
            AppInfo host = null;
            for (int i = 0; i < 8 && id > 4 && procs.TryGetValue(id, out parent) && parent.Created <= child.Created; i++)
            {
                if (AppInfo.IsShell(parent.Name)) { script = true; break; }
                if (host == null && !parent.Name.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase)) host = Who(id, procs);
                child = parent;
                id = parent.Parent;
            }
            k.Script = script;
            if (!script) k.Info = p.Name.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase) ? host : Identify(p.Name, pid);
            return k.Info;
        }

        // A name for everything that uses the processor, for the breakdown of what used the battery.
        string Name(long pid, Dictionary<long, ProcInfo> procs)
        {
            if (pid == self) return About.Name;
            AppInfo a = Who(pid, procs);
            if (a != null) return a.Label;
            Known k;
            string n = procs[pid].Name;
            if (AppInfo.IsShell(n) || (known.TryGetValue(pid, out k) && k.Script)) return "Command-line jobs";
            switch (n.ToLowerInvariant())
            {
                case "msmpeng": case "nissrv": case "mpcmdrun": case "mpdefendercoreservice": return "Microsoft Defender";
                case "tiworker": case "trustedinstaller": case "mousocoreworker": case "wuauclt": return "Windows Update";
                case "audiodg": return "Windows sound";
                case "searchindexer": case "searchprotocolhost": case "searchfilterhost": return "Windows search";
            }
            return "Windows and services";
        }

        Use For(AppInfo a)
        {
            Use u;
            if (!uses.TryGetValue(a.Key, out u)) { u = new Use(); uses[a.Key] = u; u.FirstSeen = awake; }
            if (u.Info == null) u.FirstSeen = awake; // remembered from last time, seen now
            u.Info = a;
            return u;
        }

        // The app in front, every second.
        public void Front(long pid, Dictionary<long, ProcInfo> procs)
        {
            AppInfo a = procs == null ? null : Who(pid, procs);
            if (a != null) For(a).LastFront = awake;
        }

        // Each new list of programs.
        public void Add(double up, Dictionary<long, ProcInfo> snap, bool onBattery)
        {
            double dt = up - lastUp;
            if (last != null && dt < 5) return; // they come in bursts when programs start
            Dictionary<long, ProcInfo> prev = last;
            last = snap;
            lastUp = up;
            if (onBattery != wasBattery) { batterySince = awake; wasBattery = onBattery; }
            if (prev == null || dt > 40) // just started, or it's been asleep
            {
                foreach (Use u in uses.Values) Array.Clear(u.Ring, 0, u.Ring.Length);
                batterySince = awake;
                coreSeconds = coreTime = 0;
                minuteUse.Clear();
                return;
            }
            awake += dt;
            Roll();
            foreach (KeyValuePair<long, ProcInfo> kv in snap)
            {
                if (kv.Key == 0) continue; // idle time
                ProcInfo old;
                long used = kv.Value.Cpu - (prev.TryGetValue(kv.Key, out old) && old.Created == kv.Value.Created ? old.Cpu : 0);
                if (used <= 0) continue;
                double s = Math.Min(used / 1e7, dt * Environment.ProcessorCount);
                coreSeconds += s;
                string name = Name(kv.Key, snap);
                double had;
                minuteUse.TryGetValue(name, out had);
                minuteUse[name] = had + s;
                AppInfo a = Who(kv.Key, snap);
                if (a != null) For(a).Ring[slot] += s;
            }
            coreTime += dt;
            if (known.Count > snap.Count + 500)
            {
                List<long> gone = new List<long>();
                foreach (long pid in known.Keys) if (!snap.ContainsKey(pid)) gone.Add(pid);
                foreach (long pid in gone) known.Remove(pid);
            }
        }

        // A new minute: the oldest one drops out of the window and into what's usual for each app.
        void Roll()
        {
            long m = (long)(awake / 60);
            for (; slotMinute < m; slotMinute++)
            {
                slot = (slot + 1) % (Window + 1);
                foreach (Use u in uses.Values)
                {
                    double leaving = u.Ring[slot];
                    u.Ring[slot] = 0;
                    if (leaving <= 0 || awake - u.LastFront < (Window + 2) * 60) continue; // not running, or in use at the time
                    if (u.Background >= 36000) { u.Background /= 2; u.BackgroundCores /= 2; }
                    u.Background += 60;
                    u.BackgroundCores += leaving;
                }
            }
        }

        // A minute of history has closed: learn what a busy core costs, if the GPU was asleep and the screen on (typical). Returns the cores each program kept busy, or null if too little was seen.
        public Dictionary<string, double> MinuteDone(double watts, bool onBattery, bool typical)
        {
            if (onBattery && typical && coreTime >= 40) Model.Add(coreSeconds / coreTime, watts);
            Dictionary<string, double> cores = null;
            if (coreTime >= 20)
            {
                cores = new Dictionary<string, double>();
                foreach (KeyValuePair<string, double> kv in minuteUse) cores[kv.Key] = kv.Value / coreTime;
            }
            coreSeconds = coreTime = 0;
            minuteUse.Clear();
            return cores;
        }

        // ---------- is it worth asking? ----------
        double Cores(Use u) { return u.Sum() / (60 * Window + awake % 60); }

        bool Quiet(Use u, DateTime now, string never) { return u.QuietUntil > now || never.IndexOf("|" + u.Info.Key + "|", StringComparison.Ordinal) >= 0; }

        string Never { get { return "|" + settings.Text("apps.never", "").ToLowerInvariant() + "|"; } }

        public Offer Decide(DateTime now, double drawNow, double remainWh)
        {
            if (!wasBattery || awake - batterySince < Settle || awake < nextAsk) return null;
            string never = Never;
            double perCore = Model.PerCore;
            Offer o = new Offer();
            o.DrawNow = drawNow;
            o.RemainWh = remainWh;
            if (settings.On("notify.busy", true))
            {
                double most = settings.Number("apps.busy_percent", 20, 5, 1600) / 100.0;
                Use worst = null;
                foreach (Use u in uses.Values)
                {
                    if (u.Info == null || awake - u.LastFront < Settle && u.LastFront >= 0 || awake - u.FirstSeen < Settle || Quiet(u, now, never)) continue;
                    double c = Cores(u), latest = u.Ring[(slot + Window) % (Window + 1)] / 60; // the last whole minute: it hasn't just stopped
                    if (c >= most && latest >= most / 2) { most = c; worst = u; }
                }
                if (worst != null)
                {
                    o.Busy = true;
                    o.MoreThanUsual = worst.Background >= Learnt && most >= 2 * worst.BackgroundCores / worst.Background;
                    o.Apps.Add(Make(worst, perCore));
                    return o;
                }
            }
            if (settings.On("notify.unused", true))
            {
                double after = settings.Number("apps.unused_minutes", 60, 10, 1440) * 60, all = 0;
                foreach (Use u in uses.Values)
                {
                    if (u.Info == null || u.Info.Protected || awake - Math.Max(u.LastFront, u.FirstSeen) < after || Quiet(u, now, never)) continue;
                    if (Cores(u) < 0.01 || u.Ring[(slot + Window) % (Window + 1)] <= 0) continue; // costs next to nothing, or has gone
                    o.Apps.Add(Make(u, perCore));
                }
                o.Apps.Sort(delegate(OfferedApp a, OfferedApp b) { return b.Cores.CompareTo(a.Cores); });
                if (o.Apps.Count > 6) o.Apps.RemoveRange(6, o.Apps.Count - 6);
                foreach (OfferedApp a in o.Apps) all += a.Cores;
                if (all >= 0.1) return o; // less than that isn't worth interrupting anyone for
            }
            return null;
        }

        OfferedApp Make(Use u, double perCore)
        {
            OfferedApp a = new OfferedApp();
            a.Key = u.Info.Key;
            a.Label = u.Info.Label;
            a.Protected = u.Info.Protected;
            a.Cores = Cores(u);
            a.Watts = a.Cores * perCore;
            a.UnusedFor = awake - Math.Max(u.LastFront, u.FirstSeen);
            return a;
        }

        // Playing sound, or using the camera or microphone, counts as being used.
        public void InUse(string key)
        {
            Use u;
            if (uses.TryGetValue(key, out u)) u.LastFront = awake;
        }

        // Not a good moment, such as a full-screen film: look again in a minute.
        public void Later() { nextAsk = Math.Max(nextAsk, awake + 60); }

        // The pop-up is up.
        public void Asked() { nextAsk = awake + Between; }

        public void Quieten(IEnumerable<string> keys, DateTime until)
        {
            foreach (string k in keys) { Use u; if (uses.TryGetValue(k, out u) && u.QuietUntil < until) u.QuietUntil = until; }
        }

        // ---------- kept between runs ----------
        public List<string> Save()
        {
            List<string> l = new List<string>();
            l.Add(Header);
            l.Add("(power model)," + Model.Save());
            foreach (KeyValuePair<string, Use> kv in uses)
                if (kv.Value.Background >= 600 || kv.Value.QuietUntil > DateTime.Now)
                    l.Add(Csv.Join(kv.Key, Fmt.N(kv.Value.Background / 60, "0"), Fmt.N(kv.Value.Background > 0 ? kv.Value.BackgroundCores / kv.Value.Background : 0, "0.####"),
                        kv.Value.QuietUntil == DateTime.MinValue ? "" : Fmt.Stamp(kv.Value.QuietUntil)));
            return l;
        }

        public void Load(List<string[]> rows)
        {
            foreach (string[] f in rows)
            {
                if (f.Length == 6 && f[0] == "(power model)") { string[] m = new string[5]; Array.Copy(f, 1, m, 0, 5); Model.Load(m); continue; }
                double minutes, cores;
                if (f.Length < 4 || double.IsNaN(minutes = Fmt.Dbl(f[1])) || double.IsNaN(cores = Fmt.Dbl(f[2])) || minutes < 0 || cores < 0) continue;
                Use u = new Use();
                u.Background = Math.Min(minutes * 60, 36000);
                u.BackgroundCores = u.Background * cores;
                Fmt.Time(f[3], out u.QuietUntil);
                uses[f[0]] = u;
            }
        }
    }
}
