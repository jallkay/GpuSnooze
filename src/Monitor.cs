// The engine. Every second, on its own thread: is the GPU awake, what has just happened, what is the battery doing.
// In between it peeks at the GPU a few times, to time the start of a wake. It also keeps the history, and applies the
// refresh-rate switch and the battery saver when the power source changes.
//
// Cost on a Ryzen 9 5900HX: about 0.5% of one core on battery with CPU boost off, with 330 programs running.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace GpuSnooze
{
    // One minute of history.
    class Minute
    {
        public DateTime T;
        public bool Battery;
        public int Pct = -1, Wakes, Screen = -1;
        public double Watts = double.NaN, AwakeSeconds;
        public bool Saver, Dark;   // Dark: the screen was off for some of it. Not saved
    }

    // Battery use over a stretch of time.
    class Usage
    {
        public DateTime From;
        public double Seconds, WattSeconds, WattTime, AwakeSeconds;
        public int Wakes;
        public double AvgWatts { get { return WattTime >= 60 ? WattSeconds / WattTime : double.NaN; } }
        public double WakesPerHour { get { return Seconds >= 600 ? Wakes * 3600.0 / Seconds : double.NaN; } }

        public void Add(Minute m)
        {
            if (Seconds == 0) From = m.T;
            Seconds += 60;
            if (!double.IsNaN(m.Watts)) { WattSeconds += m.Watts * 60; WattTime += 60; }
            AwakeSeconds += m.AwakeSeconds;
            Wakes += m.Wakes;
        }
    }

    // A copy of everything the window shows, so drawing never waits for the engine.
    class View
    {
        public bool HasGpu, HasOtherGpu, OnBattery, SaverOn, EnergySaver;
        public string GpuName = "NVIDIA GPU", SaverStatus = "", SleepText;
        public GpuPower Power;
        public bool CardHeld;                                   // the GPU is asleep, but another part of the card isn't
        public int Pct = -1, Cycles, RefreshNow;
        public double Watts = double.NaN, RemainWh = double.NaN, FullWh = double.NaN, DesignWh = double.NaN, CostPerWake = double.NaN, Chance;
        public DateTime AwakeSince = DateTime.MinValue, Started;
        public List<string> Holders = new List<string>();
        public List<ScreenInfo> Screens = new List<ScreenInfo>();
        public List<int> Rates = new List<int>();
        public List<Suspect> Suspects = new List<Suspect>();
        public List<Wake> Wakes = new List<Wake>();             // newest first
        public List<Minute> Minutes = new List<Minute>();       // oldest first
        public List<Usage> Days = new List<Usage>();            // battery use by day, newest first
        public Breakdown Cost;                                  // what used power above the base, or null if it's too soon
        public Usage SinceUnplugged = new Usage(), Recent = new Usage(), Today = new Usage();
        public List<Minute> Spell = new List<Minute>();         // the latest stretch on battery, oldest first
        public double WhToday = double.NaN;                     // what today's wakes cost

        public double HoursLeft
        {
            get
            {
                double w = !double.IsNaN(Recent.AvgWatts) ? Recent.AvgWatts : Watts;
                return OnBattery && w > 0 && !double.IsNaN(RemainWh) ? RemainWh / w : double.NaN;
            }
        }

        public double HoursFromFull(double watts) { return watts > 0 && !double.IsNaN(FullWh) ? FullWh / watts : double.NaN; }
    }

    // The little the tray icon needs, ready made every second.
    class Glance
    {
        public bool Ready, HasGpu, OnBattery;
        public GpuPower Power;
        public bool CardHeld;
        public double Watts = double.NaN, HoursLeft = double.NaN;
    }

    // What one look at the laptop found. Taken without the lock, because parts of it can be slow.
    class Reading
    {
        public DateTime Now, AsleepAt;
        public bool OnBattery, Changed;                   // Changed: plugged in or unplugged since the last look, or this is the first
        public int Pct;
        public BatteryStatus Battery;                     // null: not read this time
        public GpuPower Power;
        public bool? PartOn;                              // another part of the NVIDIA card is awake; null: not looked at this time
        public Dictionary<long, ProcInfo> Procs;          // null: nothing has started since the last one
        public List<long> Holders;                        // null: the GPU is asleep, so they weren't read
    }

    class Monitor
    {
        const int TickMs = 1000;
        const int PeekMs = 250;            // how closely wakes and starting programs are timed; a program that comes and goes between peeks is missed
        const int QuickLooks = 8;          // looks at the start of a wake, a peek apart: whatever woke it is often gone two seconds later
        const int ProcsEvery = 10;         // seconds between full lists of programs when nothing has started
        const int BatteryEvery = 2;        // the battery's own gauge doesn't update any faster
        const string WakesHeader = "time,awake_s,on_battery,extra_wh,just_before,using_gpu,busy,screens";
        const string HistoryHeader = "time,on_battery,pct,watts,gpu_awake_s,wakes,screen_pct,saver";

        readonly Settings settings;
        readonly object gate = new object();
        readonly Gpu gpu = new Gpu();
        readonly Battery battery = new Battery();
        readonly ProcSnapshot procs = new ProcSnapshot();
        readonly WakeAnalyst analyst = new WakeAnalyst();
        readonly List<Signal> pushed = new List<Signal>();
        readonly List<Wake> wakes = new List<Wake>();
        readonly List<Minute> minutes = new List<Minute>();
        readonly Costs costs = new Costs();
        readonly Dictionary<string, string> exePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        readonly AutoResetEvent hurry = new AutoResetEvent(false);
        readonly DateTime started = DateTime.Now;
        public readonly Saver Saver;
        internal readonly AppWatch Apps;
        public readonly Updates Updates;
        public readonly ChromeSaver Chrome;
        public readonly GpuGuard Guard;
        readonly ProcSnapshot closing = new ProcSnapshot(); // for the pop-up's thread
        Thread thread;

        // Raised on the engine's thread: title, text, page to open.
        public Action<string, string, string> Notify;
        // Some apps are worth asking about. Raised on the engine's thread.
        public Action<Offer> Ask;
        // tests put their own here
        internal Func<bool> CanInterrupt = InUse.CanInterrupt;
        internal Func<List<long>> Sounding = InUse.Sounding;
        internal Func<List<string>> Recording = InUse.Recording;
        Offer offer;
        // settings.ini was edited by hand. Raised on the engine's thread.
        public Action SettingsEdited;

        Dictionary<long, ProcInfo> lastProcs;
        Dictionary<long, List<string[]>> services = new Dictionary<long, List<string[]>>();
        DateTime servicesRead = DateTime.MinValue, healthDay = DateTime.MinValue, awakeSince = DateTime.MinValue, asleepAt = DateTime.MinValue, frontAt = DateTime.MinValue;
        // For "how long since": seconds that don't jump when the clock is changed.
        static readonly Stopwatch clock = Stopwatch.StartNew();
        internal Func<double> Clock = delegate { return clock.Elapsed.TotalSeconds; }; // tests put their own here
        double Up { get { return Clock(); } }
        double procsDue, screensDue, saverDue, healthDue, saveDue = 600, lastUp, stuckFrom, resumedUp;
        GpuPower? peeked;
        long frontPid;
        class Fresh { public string Key, Label; public DateTime T; public long Created; }
        readonly Dictionary<long, Fresh> fresh = new Dictionary<long, Fresh>(); // apps that have just started, by process id
        public volatile Glance Latest = new Glance();
        List<ScreenInfo> screens = new List<ScreenInfo>();
        List<string> holders = new List<string>();
        List<int> rates = new List<int>();
        BatteryStatus status = new BatteryStatus();
        GpuPower power;
        string front;
        string sleepText;
        const double PartEvery = 10, HeldAfter = 30, TellHeldAfter = 150; // seconds; the HDMI helper puts it right within about a minute and a half
        List<string> parts;
        double partsDue, heldFrom = -1;
        bool toldHeld;
        bool onBattery, first = true, toldStuck, powerDue, dark;
        int pct = -1, refreshNow, refreshTries, awakeLooks, errors, ticks;
        volatile bool resync = true;

        // the minute being collected
        Minute minute;
        double minuteWattSeconds, minuteWattTime, minuteSeen;

        class Before { public DateTime T; public bool Battery; public int Pct; public double Wh; }
        Before sleep;
        DateTime resumed = DateTime.MinValue;

        public Monitor(Settings settings)
        {
            this.settings = settings;
            Saver = new Saver(settings);
            Apps = new AppWatch(settings);
            Updates = new Updates(settings);
            Chrome = new ChromeSaver(settings);
            Guard = new GpuGuard(settings);
            analyst.Finished = OnWakeFinished;
            analyst.Started = delegate(Wake w) { OpenMinute(w.Start); minute.Wakes++; };
        }

        public Gpu Gpu { get { return gpu; } }

        public void Start()
        {
            gpu.Find();
            procs.Measure();
            LoadHistory();
            thread = new Thread(Run);
            thread.IsBackground = true;
            thread.Name = "BladeBattery monitor";
            thread.Start();
        }

        public void Stop()
        {
            stop.Set();
            if (thread != null) thread.Join(4000);
            lock (gate)
            {
                analyst.Close();
                CloseMinute(DateTime.Now);
                SaveSignals();
            }
            Guard.Close();
            battery.Dispose();
            Log.Flush();
        }

        // Something happened that only the window thread hears about.
        public void Push(string key, string label)
        {
            lock (pushed) if (pushed.Count < 200) pushed.Add(new Signal(key, label, DateTime.Now));
        }

        // Settings changed: apply the refresh rate and saver again now.
        public void Resync() { resync = true; hurry.Set(); }

        public string PathOf(string app)
        {
            string p;
            lock (gate) return exePaths.TryGetValue(app, out p) ? p : null;
        }

        public void Forget(string key)
        {
            lock (gate) { analyst.Forget(key); SaveSignals(); }
        }

        void Run()
        {
            WaitHandle[] handles = new WaitHandle[] { stop, hurry };
            while (true)
            {
                try
                {
                    Reading r = Read();
                    lock (gate) Tick(r);
                    // Not under the lock: changing the screen or plan makes Windows message every window, ours included.
                    if (powerDue) { powerDue = false; ApplyPower(); }
                    else if (refreshTries > 0) SwitchRefresh();
                    Saver.Tick(Up);
                    Updates.Tick(Up, onBattery);
                    Chrome.Tick(Up, onBattery);
                    if (Guard.RedoScreens && !Block.Holding) { Guard.RedoScreens = false; Native.RedetectScreens(); }
                    Offer o = offer;
                    offer = null;
                    if (o != null) Consider(o);
                }
                catch (Exception ex) { if (errors++ < 20) Log.Write("Monitor error: " + ex); }
                if (Wait(handles)) return;
            }
        }

        // Waits for the next look, or until the GPU wakes or a program starts. True when it's time to stop. Knowing when
        // a wake began to within a quarter of a second is what tells its cause from the things it set off.
        bool Wait(WaitHandle[] handles)
        {
            // An approved app has to be let through before it chooses its graphics, so look more often while that could matter.
            int each = Guard.Watching ? 60 : PeekMs;
            for (int waited = 0; waited < TickMs; waited += each)
            {
                int which = WaitHandle.WaitAny(handles, each);
                if (which == 0) return true;
                if (which == 1) return false;
                PeekFront();
                bool begun = procs.CanPeek && procs.AnyNew();
                if (power != GpuPower.Awake && gpu.InstanceId != null)
                {
                    DateTime t = DateTime.Now;
                    GpuPower p = gpu.Power();
                    if (p == GpuPower.Awake) { peeked = p; return false; }
                    asleepAt = t;
                }
                if (begun || (awakeLooks > 0 && awakeLooks < QuickLooks)) return false;
            }
            return false;
        }

        void PeekFront()
        {
            long pid = Native.ForegroundPid();
            if (pid == 0 || pid == frontPid) return;
            frontPid = pid;
            frontAt = DateTime.Now;
        }

        BatteryStatus ReadBattery(bool full) { lock (battery) return battery.Read(full); }

        Reading Read()
        {
            if (ticks % 2 == 0 && settings.Reload())
            {
                resync = true;
                if (!first && SettingsEdited != null) SettingsEdited();
            }
            if (gpu.InstanceId == null) gpu.Find();

            Reading r = new Reading();
            r.OnBattery = Native.OnBattery(out r.Pct);
            r.Changed = first || onBattery != r.OnBattery;
            if (r.Changed || ticks++ % BatteryEvery == 0) r.Battery = ReadBattery(false);
            if (r.Changed || Up >= screensDue) ReadScreens();
            PeekFront();

            // The GPU first, then the programs: anything that started before the wake is then sure to be in the list.
            r.Now = DateTime.Now;
            r.AsleepAt = asleepAt;
            r.Power = peeked ?? gpu.Power();
            peeked = null;
            if (r.Power != GpuPower.Awake) asleepAt = r.Now;
            if (gpu.InstanceId != null && (r.Changed || Up >= partsDue))
            {
                if (parts == null || r.Changed) parts = NvidiaCard.OtherParts();
                r.PartOn = parts.Exists(NvidiaCard.IsOn);
                partsDue = Up + PartEvery;
            }
            bool waking = r.Power == GpuPower.Awake && power != GpuPower.Awake;
            if (!procs.CanPeek || waking || Up >= procsDue || procs.AnyNew()) { r.Procs = procs.Take(); procsDue = Up + ProcsEvery; }
            if (r.Power != GpuPower.Awake) awakeLooks = 0;
            else
            {
                awakeLooks++;                // 1 ms a time, apart from the very first
                r.Holders = gpu.Holders();
                if (r.Holders.Count == 0 && awakeLooks % QuickLooks == 1) { gpu.ReadLuids(); r.Holders = gpu.Holders(); }
            }
            return r;
        }

        internal void Tick(Reading r)
        {
            DateTime now = r.Now;
            double up = Up, dt = first ? 1 : Math.Min(5, up - lastUp);
            lastUp = up;
            onBattery = r.OnBattery;
            if (r.Pct >= 0) pct = r.Pct;
            bool changed = r.Changed;
            BatteryStatus b = r.Battery;
            if (b != null)
            {
                b.FullWh = status.FullWh; b.DesignWh = status.DesignWh; b.Cycles = status.Cycles;
                if (!onBattery) b.Watts = double.NaN;
                status = b;
            }
            if (changed && !first)
            {
                Push("sys:power", onBattery ? "Unplugged" : "Plugged in");
                analyst.Settle(now.AddSeconds(30));
            }

            if (changed || resync) { resync = false; powerDue = true; }
            if (up >= saverDue) { saverDue = up + 30; Saver.Watch(); }

            bool awake = r.Power == GpuPower.Awake;
            Dictionary<long, ProcInfo> snap = r.Procs, prev = lastProcs;
            List<Signal> signals = Signals(now, snap);
            if (r.Holders != null) ReadHolders(r.Holders, snap ?? lastProcs);
            analyst.Tick(now, awake, onBattery, status.Watts, signals, delegate(Wake w) { Details(w, prev, snap); }, r.AsleepAt);
            if (snap != null) lastProcs = snap;
            Apps.Front(frontPid, lastProcs);
            bool nvidiaScreen = false, otherScreen = false;
            foreach (ScreenInfo s in screens) { nvidiaScreen |= s.OnNvidia; otherScreen |= !s.Internal; }
            Guard.Tick(up, onBattery, lastProcs, frontPid, nvidiaScreen, otherScreen);
            if (snap != null) Apps.Add(up, snap, onBattery);

            if (awake && power != GpuPower.Awake) awakeSince = now;
            if ((awake && power != GpuPower.Awake) || changed) { stuckFrom = up; toldStuck = false; }
            if (!awake) holders.Clear();
            power = r.Power;
            if (awake && onBattery && !toldStuck && up - stuckFrom >= 60) TellStuck(now);
            if (awake || !onBattery || r.PartOn == false) { heldFrom = -1; toldHeld = false; }
            else if (r.PartOn == true && heldFrom < 0) heldFrom = up;
            if (heldFrom >= 0 && !toldHeld && up - heldFrom >= TellHeldAfter) TellHeld();

            Collect(now, awake, dt);
            if (resumed != DateTime.MinValue && up - resumedUp >= 10) FinishSleep(now);
            if (now.Date != healthDay && up >= healthDue) { healthDue = up + 60; CheckHealth(now); }
            if (up >= saveDue) { saveDue = up + 600; SaveSignals(); Log.Flush(); }
            first = false;

            Glance g = new Glance();
            g.Ready = true;
            g.HasGpu = gpu.InstanceId != null;
            g.OnBattery = onBattery;
            g.Power = power;
            g.CardHeld = CardHeld;
            g.Watts = status.Watts;
            View v = new View();
            v.OnBattery = onBattery; v.Watts = status.Watts; v.RemainWh = status.RemainWh;
            v.Recent = LastQuarterHour(minutes, OpenSoFar(minute, OpenWatts, now), now);
            g.HoursLeft = v.HoursLeft;
            Latest = g;
            offer = snap != null && Ask != null ? Apps.Decide(now, v.Recent.AvgWatts, status.RemainWh) : null;
        }

        double OpenWatts { get { return minuteWattTime > 0 ? minuteWattSeconds / minuteWattTime : double.NaN; } }

        // ---------- what has just happened ----------
        List<Signal> Signals(DateTime now, Dictionary<long, ProcInfo> snap)
        {
            List<Signal> list = new List<Signal>();
            lock (pushed) { list.AddRange(pushed); pushed.Clear(); }
            if (snap != null && lastProcs != null)
            {
                Dictionary<long, ProcInfo> begun = new Dictionary<long, ProcInfo>();
                foreach (KeyValuePair<long, ProcInfo> kv in snap)
                {
                    ProcInfo old;
                    if (lastProcs.TryGetValue(kv.Key, out old) && old.Created == kv.Value.Created) continue;
                    if (kv.Value.Name == About.Name || Names.IsEffect(kv.Value.Name)) continue;
                    begun.Add(kv.Key, kv.Value);
                }
                HashSet<long> done = new HashSet<long>();
                foreach (long pid in begun.Keys) Begin(pid, begun, done, now, list);
                if (fresh.Count > 0)
                {
                    List<long> stale = new List<long>();
                    foreach (KeyValuePair<long, Fresh> kv in fresh) if (Math.Abs((now - kv.Value.T).TotalSeconds) > 30) stale.Add(kv.Key);
                    foreach (long pid in stale) fresh.Remove(pid);
                }
            }
            ProcInfo f;
            snap = snap ?? lastProcs;
            if (snap != null && snap.TryGetValue(frontPid, out f))
            {
                string name = Identify(frontPid, f.Name);
                if (name != front)
                {
                    if (front != null && f.Name != About.Name) list.Add(new Signal("front:" + name.ToLowerInvariant(), Names.Friendly(name), frontAt));
                    front = name;
                }
            }
            return list;
        }

        // One new process, after the one that launched it if that's new too: they can carry the same start time.
        void Begin(long pid, Dictionary<long, ProcInfo> begun, HashSet<long> done, DateTime now, List<Signal> list)
        {
            ProcInfo p;
            if (!begun.TryGetValue(pid, out p) || !done.Add(pid)) return;
            Begin(p.Parent, begun, done, now, list);
            DateTime t = now;
            try { t = DateTime.FromFileTime(p.Created); } catch (ArgumentOutOfRangeException) { }
            if (Math.Abs((now - t).TotalSeconds) > 20) return; // was running already, or the clock moved
            string service = ServiceName(pid, p.Name, t);
            list.Add(service != null ? new Signal("svc:" + service, service + " (Windows service) started", t) : Started(pid, p, Identify(pid, p.Name), t));
        }

        // An app that has just started. If another app that had only just started itself launched it, it counts as part
        // of that one: "Zoom", not Zoom and its crash handler and its updater.
        Signal Started(long pid, ProcInfo p, string name, DateTime t)
        {
            Fresh f = new Fresh(), parent;
            f.T = t;
            f.Created = p.Created;
            if (fresh.TryGetValue(p.Parent, out parent) && parent.Created <= p.Created && (t - parent.T).TotalSeconds < 10) { f.Key = parent.Key; f.Label = parent.Label; }
            else { f.Key = "app:" + name.ToLowerInvariant(); f.Label = Names.Friendly(name); }
            // Whatever a console, script or "Update.exe" launches is more telling than the launcher.
            if (!Names.IsHelper(p.Name) && !Names.IsCommon(p.Name)) fresh[pid] = f;
            return new Signal(f.Key, f.Label, t);
        }

        // The name to know a program by, remembering where it is on disk.
        string Identify(long pid, string process)
        {
            bool common = Names.IsCommon(process);
            if (!common && exePaths.ContainsKey(process)) return process;
            string path = Native.ProcessPath(pid), name = Names.WithFolder(process, path);
            if (path != null) exePaths[name] = path;
            return name;
        }

        // For a svchost process: the Windows service inside it. Null for anything else.
        string ServiceName(long pid, string process, DateTime began)
        {
            if (!process.Equals("svchost", StringComparison.OrdinalIgnoreCase)) return null;
            List<string[]> s;
            DateTime now = DateTime.Now;
            if (servicesRead <= began || servicesRead > now || (!services.TryGetValue(pid, out s) && (now - servicesRead).TotalSeconds >= 2))
            {
                services = Native.ServicesByPid();
                servicesRead = now;
            }
            if (!services.TryGetValue(pid, out s) || s.Count == 0) return "Windows service host";
            return s[0][1] + (s.Count > 1 ? " +" + (s.Count - 1) : "");
        }

        void ReadHolders(List<long> pids, Dictionary<long, ProcInfo> snap)
        {
            holders = new List<string>();
            foreach (long pid in pids)
            {
                ProcInfo pi;
                if (snap == null || !snap.TryGetValue(pid, out pi) || Names.IsEffect(pi.Name)) continue;
                string name = Names.Friendly(Identify(pid, pi.Name));
                if (!holders.Contains(name)) holders.Add(name);
            }
        }

        // Fills in who was using the GPU and what was busy. Only called while the GPU is awake.
        void Details(Wake w, Dictionary<long, ProcInfo> prev, Dictionary<long, ProcInfo> snap)
        {
            foreach (string h in holders) if (!w.Holders.Contains(h)) w.Holders.Add(h);
            if (w.Active.Count == 0 && prev != null && snap != null)
            {
                List<KeyValuePair<long, long>> busy = new List<KeyValuePair<long, long>>();
                foreach (KeyValuePair<long, ProcInfo> kv in snap)
                {
                    ProcInfo old;
                    long used = kv.Value.Cpu - (prev.TryGetValue(kv.Key, out old) && old.Created == kv.Value.Created ? old.Cpu : 0);
                    if (used >= 200000 && !Names.IsEffect(kv.Value.Name)) busy.Add(new KeyValuePair<long, long>(used, kv.Key)); // 20 ms or more
                }
                busy.Sort(delegate(KeyValuePair<long, long> a, KeyValuePair<long, long> b) { return b.Key.CompareTo(a.Key); });
                foreach (KeyValuePair<long, long> kv in busy)
                {
                    string name = snap[kv.Value].Name;
                    name = ServiceName(kv.Value, name, DateTime.MinValue) ?? Names.Friendly(name);
                    if (!w.Active.Contains(name)) w.Active.Add(name);
                    if (w.Active.Count >= 4) break;
                }
            }
            if (w.Screens.Length == 0) w.Screens = ScreenText();
        }

        string ScreenText()
        {
            StringBuilder sb = new StringBuilder();
            foreach (ScreenInfo s in screens) sb.Append(sb.Length > 0 ? "; " : "").Append(s.Kind).Append(s.OnNvidia ? " on NVIDIA" : " on built-in graphics");
            return sb.ToString();
        }

        void OnWakeFinished(Wake w)
        {
            wakes.Add(w);
            if (wakes.Count > 500) wakes.RemoveAt(0);
            Csv.Append(Paths.Wakes, WakesHeader, Csv.Join(Fmt.Stamp(w.Start), Fmt.N(w.AwakeSeconds, "0"), w.OnBattery ? "1" : "0", Fmt.N(w.ExtraWh, "0.000"),
                string.Join("; ", w.Before.ToArray()), string.Join("; ", w.Holders.ToArray()), string.Join("; ", w.Active.ToArray()), w.Screens));
            TellSuspects();
        }

        // ---------- apps you could close ----------
        // The last checks before a pop-up. Not under the lock, because Windows can be slow to answer them.
        internal void Consider(Offer o)
        {
            List<long> sounding = CanInterrupt() ? Sounding() : null;
            lock (gate)
            {
                if (sounding == null) { Apps.Later(); return; }
                List<string> recording = Recording();
                for (int i = o.Apps.Count - 1; i >= 0; i--)
                    if (Occupied(o.Apps[i].Key, sounding, recording)) { Apps.InUse(o.Apps[i].Key); o.Apps.RemoveAt(i); }
                double cores = 0;
                foreach (OfferedApp a in o.Apps) cores += a.Cores;
                if (o.Apps.Count == 0 || cores < 0.1) return;
                Apps.Asked();
            }
            List<string> names = new List<string>();
            foreach (OfferedApp a in o.Apps) names.Add(a.Label + " " + Math.Round(a.Cores * 100) + "%");
            Log.Write("Asked about " + (o.Busy ? "an app busy in the background: " : "unused apps: ") + string.Join(", ", names.ToArray()) + ".");
            Ask(o);
        }

        // Playing sound, or with the camera or microphone open.
        bool Occupied(string key, List<long> sounding, List<string> recording)
        {
            if (lastProcs == null) return true;
            foreach (KeyValuePair<long, ProcInfo> kv in lastProcs)
            {
                AppInfo a = Apps.Who(kv.Key, lastProcs);
                if (a == null || a.Key != key) continue;
                if (sounding.Contains(kv.Key)) return true;
                if (recording.Count == 0) continue;
                string path = Native.ProcessPath(kv.Key);
                foreach (string r in recording) if (path != null && SameProgram(path, r)) return true;
            }
            return false;
        }

        // Windows lists desktop programs by path, and store apps by package: Name_code, installed in ...\Name_version_...
        internal static bool SameProgram(string path, string recorded)
        {
            if (recorded.IndexOf('\\') >= 0) return path.Equals(recorded, StringComparison.OrdinalIgnoreCase);
            int cut = recorded.LastIndexOf('_');
            return cut > 0 && path.IndexOf("\\WindowsApps\\" + recorded.Substring(0, cut) + "_", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // Everything an app is running at this moment. Called from the pop-up's thread.
        public Dictionary<long, ProcInfo> ProcessesOf(string key)
        {
            Dictionary<long, ProcInfo> mine = new Dictionary<long, ProcInfo>();
            lock (gate)
            {
                Dictionary<long, ProcInfo> all = closing.Take();
                if (all == null) return mine;
                foreach (long pid in all.Keys) { AppInfo a = Apps.Who(pid, all); if (a != null && a.Key == key) mine[pid] = all[pid]; }
            }
            return mine;
        }

        public Outcome CloseApp(string key, string label)
        {
            Outcome r = Closer.Close(delegate { return ProcessesOf(key); }, 8000);
            Log.Write("Asked " + label + " to close, as you chose: " + (r == Outcome.Closed ? "closed." : r == Outcome.Asking ? "it still has a window open." : "it's still running."));
            return r;
        }

        public void Quieten(List<string> keys, double hours)
        {
            lock (gate) { Apps.Quieten(keys, DateTime.Now.AddHours(hours)); SaveSignals(); }
        }

        public void NeverAsk(List<string> keys)
        {
            string now = settings.Text("apps.never", "");
            foreach (string k in keys) if (("|" + now + "|").IndexOf("|" + k + "|", StringComparison.OrdinalIgnoreCase) < 0) now = (now + "|" + k).Trim('|');
            settings.Set("apps.never", now);
        }

        // ---------- notices: only things you can act on ----------
        void TellStuck(DateTime now)
        {
            toldStuck = true;
            foreach (ScreenInfo s in screens) if (s.OnNvidia) return; // it has to be awake to drive a screen
            string who = holders.Count > 0 ? string.Join(", ", holders.ToArray()) : "Windows doesn't show which app";
            Log.Write("GPU still awake after a minute on battery. Using it: " + who + ".");
            if (settings.On("notify.stuck", true) && Notify != null)
                Notify("The NVIDIA GPU is staying awake", holders.Count > 0 ? "Using it: " + who + ". Close it if you don't need it." : "It's draining the battery, but no app shows as using it.", "wakes");
        }

        bool CardHeld { get { return heldFrom >= 0 && Up - heldFrom >= HeldAfter; } }

        void TellHeld()
        {
            toldHeld = true;
            Log.Write("The GPU is asleep, but another part of the NVIDIA card has stayed on, which keeps the card powered.");
            if (settings.On("notify.stuck", true) && Notify != null) Notify("The NVIDIA card is still using power", Checkup.HeldAdvice, "checkup");
        }

        void TellSuspects()
        {
            if (!settings.On("notify.culprit", true) || Notify == null) return;
            string told = "|" + settings.Text("notify.told", "") + "|";
            foreach (Suspect s in analyst.Suspects())
            {
                if (s.Level != Confidence.Likely || s.Expected || told.IndexOf("|" + s.Key + "|", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                settings.Set("notify.told", (settings.Text("notify.told", "") + "|" + s.Key).Trim('|'));
                Log.Write("Likely cause found: " + s.Label + ". " + s.Sentence);
                Notify("Found something waking the GPU", s.Label + ": " + s.Sentence, "wakes");
                return;
            }
        }

        // ---------- power source: refresh rate and saver ----------
        void ReadScreens()
        {
            screensDue = Up + 30;
            gpu.ReadLuids();
            screens = Screens.Read(gpu);
            rates = ScreenRate.Rates(ScreenRate.LaptopScreen(screens), out refreshNow);
        }

        void ApplyPower()
        {
            Saver.Sync(onBattery);
            refreshTries = settings.On("refresh.enabled", false) ? 5 : 0;
            if (refreshTries > 0) SwitchRefresh();
        }

        // Straight after plugging in or waking, the screen driver can refuse for a few seconds. Try again at the next tick.
        void SwitchRefresh()
        {
            refreshTries--;
            string device = ScreenRate.LaptopScreen(screens);
            if (device == null) { if (refreshTries > 0) screens = Screens.Read(gpu); return; }
            int current;
            List<int> r = ScreenRate.Rates(device, out current);
            int want = ScreenRate.Pick(r, settings.Number(onBattery ? "refresh.battery" : "refresh.mains", 0, 0, 1000), onBattery);
            if (want == 0) return;
            if (ScreenRate.Set(device, want)) { refreshTries = 0; refreshNow = want; }
        }

        // ---------- history ----------
        void Collect(DateTime now, bool awake, double dt)
        {
            if (minute != null && ((now - minute.T).TotalSeconds >= 60 || minute.Battery != onBattery || (now - minute.T).TotalSeconds < 0)) CloseMinute(now);
            OpenMinute(now);
            minute.Pct = pct;
            minuteSeen += dt;
            if (awake) minute.AwakeSeconds = Math.Min(60, minute.AwakeSeconds + dt);
            if (!double.IsNaN(status.Watts)) { minuteWattSeconds += status.Watts * dt; minuteWattTime += dt; } // looks aren't evenly spaced
        }

        void OpenMinute(DateTime now)
        {
            if (minute != null) return;
            minute = new Minute();
            minute.T = now;
            minute.Battery = onBattery;
            minute.Dark = dark;
            minuteWattSeconds = minuteWattTime = minuteSeen = 0;
        }

        void CloseMinute(DateTime now)
        {
            Minute m = minute;
            minute = null;
            if (m == null || (now - m.T).TotalSeconds < 20) return; // too short to mean anything
            // Asleep for most of it: a few seconds of getting ready to sleep aren't a minute's draw. Its wakes still count.
            m.Watts = minuteSeen < 20 ? double.NaN : OpenWatts;
            m.Screen = PowerPlan.ScreenBrightness(m.Battery);
            m.Saver = Saver.On;
            // With the screen off the laptop draws a good deal less for the same work, so those minutes would spoil both the
            // base and what a busy core seems to cost.
            Dictionary<string, double> cores = Apps.MinuteDone(m.Watts, m.Battery, !m.Dark && (gpu.InstanceId == null || (m.AwakeSeconds == 0 && (minutes.Count == 0 || minutes[minutes.Count - 1].AwakeSeconds == 0))));
            if (m.Battery && !m.Dark && cores != null && !double.IsNaN(m.Watts)) Csv.Append(Paths.Usage, Costs.Header, costs.Add(m, cores));
            minutes.Add(m);
            if (minutes.Count > 25000) minutes.RemoveRange(0, 5000);
            Csv.Append(Paths.History, HistoryHeader, Csv.Join(Fmt.Stamp(m.T), m.Battery ? "1" : "0", m.Pct.ToString(Fmt.Inv), Fmt.N(m.Watts, "0.0"), Fmt.N(m.AwakeSeconds, "0"),
                m.Wakes.ToString(Fmt.Inv), m.Screen.ToString(Fmt.Inv), m.Saver ? "1" : "0"));
        }

        void SaveSignals()
        {
            try
            {
                List<string> lines = analyst.Save();
                lines.Insert(0, WakeAnalyst.SignalsHeader);
                Files.Replace(Paths.Signals, lines);
                Files.Replace(Paths.Apps, Apps.Save());
            }
            catch (Exception ex) { Log.Write("Couldn't save signals.csv or apps.csv: " + ex.Message); }
        }

        void LoadHistory()
        {
            lock (gate)
            {
                Apps.Load(Csv.Read(Paths.Apps, 5000));
                costs.Load(Csv.Read(Paths.Usage, 3000));
                foreach (string[] f in Csv.Read(Paths.History, 20000))
                {
                    Minute m = new Minute();
                    if (f.Length < 8 || !Fmt.Time(f[0], out m.T)) continue;
                    m.Battery = f[1] == "1";
                    m.Pct = Fmt.Int(f[2], -1);
                    m.Watts = Fmt.Dbl(f[3]);
                    m.AwakeSeconds = Math.Max(0, Fmt.Int(f[4], 0));
                    m.Wakes = Math.Max(0, Fmt.Int(f[5], 0));
                    m.Screen = Fmt.Int(f[6], -1);
                    m.Saver = f[7] == "1";
                    minutes.Add(m);
                }
                foreach (string[] f in Csv.Read(Paths.Wakes, 500))
                {
                    Wake w = new Wake();
                    if (f.Length < 8 || !Fmt.Time(f[0], out w.Start)) continue;
                    w.AwakeSeconds = Fmt.Dbl(f[1]);
                    w.OnBattery = f[2] == "1";
                    w.ExtraWh = Fmt.Dbl(f[3]);
                    AddParts(w.Before, f[4]);
                    AddParts(w.Holders, f[5]);
                    AddParts(w.Active, f[6]);
                    w.Screens = f[7];
                    wakes.Add(w);
                }
                analyst.Load(Csv.Read(Paths.Signals, 20000), DateTime.Now);
                List<string[]> sleeps = Csv.Read(Paths.Sleeps, 100);
                BlankAsleep(minutes, sleeps);
                if (sleeps.Count > 0 && sleeps[sleeps.Count - 1].Length >= 8) sleepText = SleepSentence(sleeps[sleeps.Count - 1]);
            }
        }

        // Up to 0.15.0, the last few seconds before a sleep were logged as a whole minute. Leaves out what they said was drawn.
        internal static void BlankAsleep(List<Minute> minutes, List<string[]> sleeps)
        {
            foreach (string[] f in sleeps)
            {
                DateTime from, to;
                if (f.Length < 2 || !Fmt.Time(f[0], out from) || !Fmt.Time(f[1], out to)) continue;
                from = from.AddSeconds(-2); to = to.AddSeconds(-2); // the look and the news of the sleep can be a moment apart
                foreach (Minute m in minutes) if (m.T >= from && m.T < to) m.Watts = double.NaN;
            }
        }

        static void AddParts(List<string> list, string joined)
        {
            foreach (string p in joined.Split(new string[] { "; " }, StringSplitOptions.RemoveEmptyEntries)) list.Add(p);
        }

        // ---------- sleep ----------
        public void OnSuspend()
        {
            lock (gate)
            {
                DateTime now = DateTime.Now;
                // Some laptops wake for a moment and go straight back down (to hibernate, say). Log the first part now.
                if (resumed != DateTime.MinValue) FinishSleep(now);
                BatteryStatus b = ReadBattery(false);
                sleep = new Before();
                sleep.T = now;
                sleep.Battery = Native.OnBattery(out pct);
                sleep.Pct = pct;
                sleep.Wh = b == null ? double.NaN : b.RemainWh;
                CloseMinute(now);
                SaveSignals();
            }
            Log.Write("Going to sleep.");
            Log.Flush();
        }

        public void OnResume()
        {
            lock (gate)
            {
                resumed = DateTime.Now;
                resumedUp = Up;
                analyst.Settle(resumed.AddSeconds(90));
                screensDue = 0;
                resync = true;
            }
            Push("sys:resume", "The laptop woke from sleep");
        }

        public void OnScreen() { lock (gate) { Guard.ScreenArrived(); screensDue = 0; } hurry.Set(); }

        public void OnLit(bool on)
        {
            lock (gate)
            {
                if (dark != on) return; // nothing new
                dark = !on;
                if (minute != null) minute.Dark = true; // off for some of it, either way
            }
        }

        public void OnUnlock()
        {
            Push("sys:unlock", "You signed in or unlocked");
            lock (gate) analyst.Settle(DateTime.Now.AddSeconds(30));
        }

        void FinishSleep(DateTime now)
        {
            Before b = sleep;
            DateTime woke = resumed;
            sleep = null;
            resumed = DateTime.MinValue;
            if (b == null || (woke - b.T).TotalMinutes < 5) return;
            if (b.Battery && (pct > b.Pct + 1 || status.RemainWh > b.Wh + 0.5)) b.Battery = false; // it was charged in the meantime
            double minutesAsleep = (woke - b.T).TotalMinutes, used = b.Battery ? b.Wh - status.RemainWh : double.NaN;
            string[] row = new string[] { Fmt.Stamp(b.T), Fmt.Stamp(woke), minutesAsleep.ToString("0", Fmt.Inv), b.Battery ? "1" : "0", b.Pct.ToString(Fmt.Inv), pct.ToString(Fmt.Inv),
                Fmt.N(used, "0.00"), Fmt.N(used / (minutesAsleep / 60), "0.00") };
            Csv.Append(Paths.Sleeps, "asleep,awake,minutes,on_battery,pct_before,pct_after,wh_used,avg_watts", Csv.Join(row));
            if (!b.Battery) return;
            sleepText = SleepSentence(row);
            Log.Write(sleepText);
            if (settings.On("notify.sleep", true) && minutesAsleep >= 60 && b.Pct - pct >= 5 && Notify != null) Notify("Battery used while asleep", sleepText, "now");
        }

        static string SleepSentence(string[] f)
        {
            DateTime from, to;
            if (f[3] != "1" || !Fmt.Time(f[0], out from) || !Fmt.Time(f[1], out to)) return null;
            return "Last sleep on battery: " + from.ToString("ddd HH:mm", Fmt.Inv) + " to " + to.ToString("HH:mm", Fmt.Inv) + ", " + f[4] + "% to " + f[5] + "%" +
                   (f[7].Length > 0 ? " (about " + f[7] + " W)" : "") + ".";
        }

        // ---------- battery wear: read daily, logged weekly ----------
        void CheckHealth(DateTime now)
        {
            BatteryStatus b = ReadBattery(true);
            if (b == null || double.IsNaN(b.FullWh) || double.IsNaN(b.DesignWh)) return; // no battery, or it didn't answer: ask again in a minute
            healthDay = now.Date;
            if (!onBattery) b.Watts = double.NaN;
            status = b;
            DateTime last = DateTime.MinValue;
            foreach (string[] f in Csv.Read(Paths.Health, 1)) Fmt.Time(f[0], out last);
            if ((now.Date - last).TotalDays < 7) return;
            Csv.Append(Paths.Health, "date,full_wh,design_wh,health_pct,cycles", Csv.Join(now.ToString("yyyy-MM-dd", Fmt.Inv), Fmt.N(b.FullWh, "0.00"), Fmt.N(b.DesignWh, "0.00"),
                Fmt.N(100 * b.FullWh / b.DesignWh, "0.0"), b.Cycles.ToString(Fmt.Inv)));
        }

        // ---------- for the window ----------
        public virtual View Look()
        {
            lock (gate)
            {
                DateTime now = DateTime.Now;
                View v = new View();
                v.Started = started;
                v.HasGpu = gpu.InstanceId != null;
                v.HasOtherGpu = gpu.HasOtherGpu;
                v.GpuName = gpu.Name;
                v.Power = power;
                v.CardHeld = CardHeld;
                v.AwakeSince = awakeSince;
                v.OnBattery = onBattery;
                v.Pct = pct;
                v.Watts = status.Watts;
                v.RemainWh = status.RemainWh;
                v.FullWh = status.FullWh;
                v.DesignWh = status.DesignWh;
                v.Cycles = status.Cycles;
                v.Holders.AddRange(holders);
                v.Screens.AddRange(screens);
                v.Rates.AddRange(rates);
                v.RefreshNow = refreshNow;
                v.SaverOn = Saver.On;
                v.SaverStatus = Saver.Status;
                v.EnergySaver = Native.EnergySaverOn();
                v.Suspects = analyst.Suspects();
                v.Chance = analyst.Chance();
                v.SleepText = sleepText;
                for (int i = wakes.Count - 1; i >= 0; i--) v.Wakes.Add(wakes[i]);
                Summarise(v, minutes, minute, OpenWatts, now);
                if (v.Spell.Count > 0) v.Cost = costs.Since(v.Spell[0].T, Apps.Model.PerCore);
                return v;
            }
        }

        // The minute being collected, as if it were finished. Null if it's too young to mean anything.
        static Minute OpenSoFar(Minute open, double watts, DateTime now)
        {
            if (open == null || (now - open.T).TotalSeconds < 20) return null;
            Minute m = new Minute();
            m.T = open.T; m.Battery = open.Battery; m.Pct = open.Pct; m.Wakes = open.Wakes; m.AwakeSeconds = open.AwakeSeconds; m.Watts = watts;
            return m;
        }

        static Usage LastQuarterHour(List<Minute> minutes, Minute open, DateTime now)
        {
            Usage u = new Usage();
            for (int i = Math.Max(0, minutes.Count - 20); i < minutes.Count; i++)
                if (minutes[i].Battery && minutes[i].T > now.AddMinutes(-15)) u.Add(minutes[i]);
            if (open != null && open.Battery) u.Add(open);
            return u;
        }

        public static void Summarise(View v, List<Minute> minutes, Minute open, double openWatts, DateTime now)
        {
            List<Minute> all = new List<Minute>(minutes);
            open = OpenSoFar(open, openWatts, now);
            if (open != null) all.Add(open);
            v.Recent = LastQuarterHour(minutes, open, now);
            SortedDictionary<DateTime, Usage> days = new SortedDictionary<DateTime, Usage>();
            foreach (Minute m in all)
            {
                if (m.T > now.AddHours(-24)) v.Minutes.Add(m);
                if (!m.Battery) continue;
                Usage u;
                if (!days.TryGetValue(m.T.Date, out u)) { u = new Usage(); days[m.T.Date] = u; }
                u.Add(m);
            }
            foreach (KeyValuePair<DateTime, Usage> d in days) v.Days.Insert(0, d.Value);
            if (v.Days.Count > 0 && v.Days[0].From.Date == now.Date) v.Today = v.Days[0];
            v.Spell = BatteryGraph.Spell(all);
            for (int i = all.Count - 1; i >= 0 && all[i].Battery; i--)
            {
                // More charge after a gap: it was plugged in while asleep or switched off.
                if (i + 1 < all.Count && BatteryGraph.ChargedBetween(all[i], all[i + 1])) break;
                v.SinceUnplugged.Add(all[i]);
                v.SinceUnplugged.From = all[i].T;
            }

            // What a wake costs: the middle value of the ones measured on battery.
            List<double> costs = new List<double>();
            double known = 0;
            int unknown = 0;
            foreach (Wake w in v.Wakes)
            {
                if (!w.OnBattery) continue;
                bool today = w.Start.Date == now.Date;
                if (!double.IsNaN(w.ExtraWh)) { costs.Add(w.ExtraWh); if (today) known += w.ExtraWh; }
                else if (today) unknown++;
            }
            if (costs.Count >= 3) { costs.Sort(); v.CostPerWake = costs[costs.Count / 2]; }
            if (known > 0 || (unknown == 0 && costs.Count > 0)) v.WhToday = known + (double.IsNaN(v.CostPerWake) ? 0 : unknown * v.CostPerWake);
        }
    }
}
