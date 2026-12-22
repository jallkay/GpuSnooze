// Works out what wakes the GPU. Pure logic with no Windows calls, so it can be tested with made-up data.
//
// Windows doesn't record who woke a GPU, and by the time anyone looks, the culprit has usually gone. So this counts.
// Every time something happens while the GPU is asleep (an app starts, a sound device connects, you switch window),
// it notes whether the GPU woke within the next few seconds. One match means nothing. "Zoom started 5 times and the
// GPU woke 5 times" means a lot, when a random moment is followed by a wake 3% of the time.
//
// Two traps it has to avoid:
//   - Things that come as a set. If Zoom's updater always starts a crash handler and a security check, all three match
//     every wake. Anything whose matches are explained by a stronger suspect is listed under it, not named itself.
//   - Things a wake causes. A program that starts because the GPU woke also matches every time, so "likely" needs
//     some matches where it was clearly seen before the wake.

using System;
using System.Collections.Generic;

namespace GpuSnooze
{
    class Signal
    {
        public string Key;     // app:zoom, dev:sound, sys:resume, front:chrome
        public string Label;   // Zoom
        public DateTime T;

        public Signal(string key, string label, DateTime t) { Key = key; Label = label; T = t; }

        public bool IsSystem { get { return Key.StartsWith("sys:", StringComparison.Ordinal); } }

        // How it reads in a list of what happened.
        public string Sentence
        {
            get
            {
                if (Key.StartsWith("app:", StringComparison.Ordinal)) return Label + " started";
                if (Key.StartsWith("front:", StringComparison.Ordinal)) return "You switched to " + Label;
                return Label;
            }
        }
    }

    class Wake
    {
        public DateTime Start, End;
        public double AwakeSeconds;
        public bool OnBattery;
        public double ExtraWh = double.NaN;    // energy above the draw just before it
        public string Screens = "";
        public readonly List<string> Before = new List<string>();   // what happened just before (labels)
        public readonly List<string> Holders = new List<string>();  // apps with memory on the GPU
        public readonly List<string> Active = new List<string>();   // apps and services busy at that moment
        internal double BaseW = double.NaN, Extra, ExtraSeconds;
    }

    class Tally
    {
        public string Label;
        public int Total, Hits;
        public int Clear;                                          // hits that clearly came before the wake
        public double Lead;                                        // seconds before the wake, added up over the hits
        public readonly List<DateTime> At = new List<DateTime>();  // the wakes it hit
    }

    enum Confidence { None, Possible, Likely }

    class Suspect
    {
        public string Key, Label;
        public int Total, Hits;
        public int Clear;
        public double Lead;
        public readonly HashSet<DateTime> At = new HashSet<DateTime>();
        public double Chance;          // how often a random moment is followed by a wake, 0-1
        public Confidence Level;
        public readonly List<Suspect> With = new List<Suspect>();  // others that only ever showed up alongside it

        public string Kind { get { int c = Key.IndexOf(':'); return c < 0 ? Key : Key.Substring(0, c); } }
        // Plugging in, waking up and signing in wake the GPU on every laptop. Not something to fix.
        public bool Expected { get { return Kind == "sys"; } }
        public string App { get { return Kind == "app" || Kind == "front" ? Key.Substring(Key.IndexOf(':') + 1) : null; } }

        public string Sentence
        {
            get
            {
                string times = Total == 1 ? "once" : Total == 2 ? "twice" : Total + " times";
                string what = Kind == "app" ? "Started " + times : Kind == "front" ? "You switched to it " + times : "Happened " + times;
                string hit = Hits == Total ? (Total == 1 ? "the GPU woke straight after" : Total == 2 ? "the GPU woke both times" : "the GPU woke every time") : "the GPU woke " + Hits + " of those times";
                return what + "; " + hit + ".";
            }
        }

        // Most of its matches were too close to the wake to say which came first.
        public bool MaybeEffect { get { return Clear * 4 < Hits; } }

        // "Always at the same time: a, b." or null.
        public string Company
        {
            get
            {
                if (With.Count == 0) return null;
                List<string> names = new List<string>();
                foreach (Suspect s in With)
                {
                    string n = s.Kind == "front" ? "you switching to it" : s.Label;
                    if (s.Kind == "front" && s.Label != Label) n = "you switching to " + s.Label;
                    if (!names.Contains(n)) names.Add(n);
                }
                string more = names.Count > 4 ? " and " + (names.Count - 4) + " more" : "";
                return "Seen at the same moments, so it could be one of these instead: " + string.Join(", ", names.GetRange(0, Math.Min(4, names.Count)).ToArray()) + more + ".";
            }
        }
    }

    class WakeAnalyst
    {
        // A wake seen at a tick began since the tick before. Causes are looked for from this long before that.
        public const double LookBack = 5;
        // A wake is over once the GPU has slept this long. It often dozes off and comes straight back, and the battery's
        // reading lags and averages, so a 2-second wake shows as about 12 seconds of high draw.
        public const double MergeGap = 15;
        const double SameSignal = 10;          // 20 browser helpers starting together count once
        public const int DaysKept = 7;
        // A service Windows wouldn't name in time. It could be any of them, so it's listed but never accused.
        public const string UnnamedService = "svc:Windows service host";

        class Recent { public Signal S; public DateTime First; public Tally Count; public bool Hit; } // Count is null if it isn't being counted

        readonly List<Recent> recent = new List<Recent>();
        readonly Dictionary<string, DateTime> lastSeen = new Dictionary<string, DateTime>();
        readonly List<double> quietWatts = new List<double>();
        readonly SortedDictionary<DateTime, Dictionary<string, Tally>> days = new SortedDictionary<DateTime, Dictionary<string, Tally>>();

        DateTime lastTick = DateTime.MinValue, lastAwake = DateTime.MinValue;
        DateTime settleUntil = DateTime.MinValue;
        double quietPart;                      // seconds not yet added to the count
        bool wasAwake;
        Wake current;

        // Raised when a wake is over and its energy has been counted.
        public Action<Wake> Finished;
        // Raised as soon as a wake starts.
        public Action<Wake> Started;

        // Straight after waking, signing in or plugging in, dozens of things start and the GPU wakes anyway. Counting
        // those would blame whatever happens to start with Windows, so they're listed but not counted.
        public void Settle(DateTime until) { if (until > settleUntil) settleUntil = until; }

        public Wake Current { get { return current; } }
        public bool AwakeNow { get { return wasAwake; } }

        Dictionary<string, Tally> Day(DateTime t)
        {
            Dictionary<string, Tally> d;
            if (!days.TryGetValue(t.Date, out d))
            {
                d = new Dictionary<string, Tally>(StringComparer.OrdinalIgnoreCase);
                days[t.Date] = d;
                while (days.Count > 0)
                {
                    DateTime oldest = DateTime.MinValue;
                    foreach (DateTime k in days.Keys) { oldest = k; break; }
                    if (oldest >= t.Date.AddDays(1 - DaysKept)) break;
                    days.Remove(oldest);
                }
            }
            return d;
        }

        static Tally Get(Dictionary<string, Tally> d, string key, string label)
        {
            Tally t;
            if (!d.TryGetValue(key, out t)) { t = new Tally(); d[key] = t; }
            t.Label = label;
            return t;
        }

        // After a gap (just started, or back from sleep) things are settling, whether or not Windows says so.
        const double SettleAfterGap = 90;

        // Call about once a second. signals = what has happened since the last call. details fills in holders,
        // active apps and screens; it's only called when a wake starts or goes on. asleepAt = when the GPU was last
        // seen asleep, if that's later than the last call.
        public void Tick(DateTime now, bool awake, bool onBattery, double watts, IList<Signal> signals, Action<Wake> details, DateTime asleepAt = default(DateTime))
        {
            double dt = lastTick == DateTime.MinValue ? 0 : (now - lastTick).TotalSeconds;
            bool gap = lastTick == DateTime.MinValue || dt > 30 || dt < 0;
            if (gap)
            {
                // Just started, or the laptop has been asleep. Close anything open and start afresh.
                Close();
                recent.Clear();
                quietWatts.Clear();
                wasAwake = false;
                lastAwake = DateTime.MinValue;
                dt = 0;
                Settle(now.AddSeconds(SettleAfterGap));
            }
            if (gap || asleepAt < lastTick) asleepAt = gap ? now.AddSeconds(-2) : lastTick;
            bool quiet = !wasAwake && current == null;
            Dictionary<string, Tally> day = Day(now);

            foreach (Signal s in signals)
            {
                DateTime seen;
                bool repeat = lastSeen.TryGetValue(s.Key, out seen) && Math.Abs((s.T - seen).TotalSeconds) < SameSignal;
                if (!repeat || s.T > seen) lastSeen[s.Key] = s.T;
                if (repeat)
                {
                    // Still one event, but the wake is measured from the latest: a chain of helpers can take a while.
                    for (int i = recent.Count - 1; i >= 0; i--)
                        if (recent[i].S.Key == s.Key) { if (!recent[i].Hit && s.T > recent[i].S.T) recent[i].S = s; break; }
                    continue;
                }
                Recent r = new Recent();
                r.S = s;
                r.First = s.T;
                if (quiet && (s.IsSystem || s.T > settleUntil)) // while the GPU is already awake there's nothing to learn
                {
                    r.Count = Get(day, s.Key, s.Label);
                    r.Count.Total++;
                }
                recent.Add(r);
            }
            if (lastSeen.Count > 2000) lastSeen.Clear();

            if (quiet && !gap)
            {
                quietPart += dt;
                int whole = (int)quietPart;
                quietPart -= whole;
                if (whole > 0) Get(day, "*quiet", "").Total += whole;
            }

            if (awake && !wasAwake)
            {
                if (current == null)
                {
                    current = new Wake();
                    current.Start = now;
                    current.OnBattery = onBattery;
                    current.BaseW = Median(quietWatts);
                    Get(day, "*wakes", "").Total++;
                    DateTime from = asleepAt.AddSeconds(-LookBack);
                    foreach (Recent r in recent)
                    {
                        if (r.S.T < from || r.Hit) continue;
                        r.Hit = true;
                        Tally t = r.Count;
                        if (t != null)
                        {
                            t.Hits++;
                            if (r.First <= asleepAt) t.Clear++;
                            t.Lead += Math.Max(0, Math.Min(2 * LookBack, (now - r.First).TotalSeconds));
                            t.At.Add(new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerMillisecond));
                        }
                        if (!current.Before.Contains(r.S.Sentence)) current.Before.Add(r.S.Sentence);
                    }
                    if (details != null) details(current);
                    if (Started != null) Started(current);
                }
                else if (details != null) details(current);
            }
            else if (awake && details != null) details(current);

            if (awake)
            {
                lastAwake = now;
                current.End = now;
                if (wasAwake) current.AwakeSeconds += dt;
                else current.AwakeSeconds += Math.Min(1, Math.Max(0, (now - asleepAt).TotalSeconds)); // began somewhere since then
            }

            if (current != null)
            {
                if (onBattery && !double.IsNaN(watts) && !double.IsNaN(current.BaseW)) { current.Extra += (watts - current.BaseW) * dt / 3600; current.ExtraSeconds += dt; }
                if (!awake && (now - lastAwake).TotalSeconds > MergeGap) Close();
            }
            else if (!awake && onBattery && !double.IsNaN(watts))
            {
                quietWatts.Add(watts);
                if (quietWatts.Count > 30) quietWatts.RemoveAt(0);
            }
            if (!onBattery) quietWatts.Clear();

            recent.RemoveAll(delegate(Recent r) { return (now - r.S.T).TotalSeconds > 20; });
            wasAwake = awake;
            lastTick = now;
        }

        public void Close()
        {
            Wake w = current;
            current = null;
            if (w == null) return;
            if (w.OnBattery && w.ExtraSeconds > 0 && !double.IsNaN(w.BaseW)) w.ExtraWh = Math.Max(0, w.Extra);
            if (Finished != null) Finished(w);
        }

        static double Median(List<double> v)
        {
            if (v.Count < 3) return double.NaN;
            List<double> s = new List<double>(v);
            s.Sort();
            return s[s.Count / 2];
        }

        // How often a random quiet moment is followed by a wake within the time this looks at.
        public double Chance()
        {
            double quiet = 0, wakes = 0;
            foreach (Dictionary<string, Tally> d in days.Values)
            {
                Tally t;
                if (d.TryGetValue("*quiet", out t)) quiet += t.Total;
                if (d.TryGetValue("*wakes", out t)) wakes += t.Total;
            }
            if (quiet < 60) return 0.5; // too soon to say
            return Math.Min(0.9, Math.Max(0.01, wakes * (LookBack + 0.5) / quiet));
        }

        // Most convincing first. Each one stands for a set of things that happen together (see With).
        public List<Suspect> Suspects()
        {
            double chance = Chance();
            Dictionary<string, Suspect> all = new Dictionary<string, Suspect>(StringComparer.OrdinalIgnoreCase);
            foreach (Dictionary<string, Tally> d in days.Values)
                foreach (KeyValuePair<string, Tally> kv in d)
                {
                    if (kv.Key[0] == '*' || kv.Key == UnnamedService) continue;
                    Suspect s;
                    if (!all.TryGetValue(kv.Key, out s)) { s = new Suspect(); s.Key = kv.Key; s.Chance = chance; all[kv.Key] = s; }
                    s.Label = kv.Value.Label;
                    s.Total += kv.Value.Total;
                    s.Hits += kv.Value.Hits;
                    s.Clear += kv.Value.Clear;
                    s.Lead += kv.Value.Lead;
                    s.At.UnionWith(kv.Value.At);
                }
            List<Suspect> list = new List<Suspect>();
            foreach (Suspect s in all.Values)
            {
                s.Level = Judge(s.Total, s.Hits, s.Clear, chance);
                if (s.Level != Confidence.None) list.Add(s);
            }
            list.Sort(delegate(Suspect a, Suspect b)
            {
                int c = b.Expected.CompareTo(a.Expected);        // waking up and signing in explain a lot by themselves
                if (c == 0) c = b.Level.CompareTo(a.Level);
                if (c == 0) c = Vague(a).CompareTo(Vague(b));    // a program you'd recognise before a Windows helper
                if (c == 0) c = b.Hits.CompareTo(a.Hits);
                if (c == 0) c = ((double)b.Hits / b.Total).CompareTo((double)a.Hits / a.Total);
                if (c == 0) c = (b.Lead / b.Hits).CompareTo(a.Lead / a.Hits); // the one that came first
                return c != 0 ? c : string.CompareOrdinal(a.Key, b.Key);
            });
            List<Suspect> named = new List<Suspect>();
            foreach (Suspect s in list)
            {
                Suspect lead = null;
                foreach (Suspect n in named)
                {
                    int shared = 0;
                    foreach (DateTime t in s.At) if (n.At.Contains(t)) shared++;
                    if (shared == 0) continue;
                    // What's left of the case against it once those wakes are put down to the other one?
                    Confidence alone = Judge(s.Total - shared, s.Hits - shared, Math.Min(s.Clear, s.Hits - shared), chance);
                    if (alone == Confidence.None || shared * 5 >= s.Hits * 4) { lead = n; break; }
                    if (alone < s.Level) s.Level = alone;
                }
                if (lead != null) lead.With.Add(s); else named.Add(s);
            }
            return named;
        }

        // Window switches usually go with the app itself starting; Windows' helpers go with everything.
        static int Vague(Suspect s) { return s.App != null && Names.IsHelper(s.App) ? 2 : s.Kind == "front" || (s.App != null && Names.IsCommon(s.App.Split(' ')[0])) ? 1 : 0; }

        // As below, and "likely" also needs a quarter of the hits to have clearly come before the wake.
        public static Confidence Judge(int total, int hits, int clear, double chance)
        {
            Confidence c = Judge(total, hits, chance);
            return c == Confidence.Likely && (clear == 0 || clear * 4 < hits) ? Confidence.Possible : c;
        }

        // Could this many hits be luck? Many names are being watched at once, so "likely" asks for 1 in 1,000 or better.
        public static Confidence Judge(int total, int hits, double chance)
        {
            if (hits < 2 || total < hits) return Confidence.None;
            double luck = Tail(total, hits, chance), rate = (double)hits / total;
            if (hits >= 3 && luck < 0.001 && rate >= 0.3) return Confidence.Likely;
            return luck < 0.02 && rate >= 0.2 ? Confidence.Possible : Confidence.None;
        }

        // Chance of at least 'hits' successes in 'total' tries.
        public static double Tail(int total, int hits, double p)
        {
            if (hits <= 0) return 1;
            if (p <= 0) return 0;
            if (p >= 1) return 1;
            double sum = 0, log = 0;
            for (int k = 0; k <= total; k++)
            {
                if (k > 0) log += Math.Log(total - k + 1) - Math.Log(k);
                if (k >= hits) sum += Math.Exp(log + k * Math.Log(p) + (total - k) * Math.Log(1 - p));
            }
            return Math.Min(1, sum);
        }

        // ---------- keeping the counts between runs ----------
        // wakes: when, in seconds from the start of the day.
        public const string SignalsHeader = "date,key,label,happened,gpu_woke,clearly_before,seconds_before,wakes";

        public List<string> Save()
        {
            List<string> lines = new List<string>();
            foreach (KeyValuePair<DateTime, Dictionary<string, Tally>> d in days)
                foreach (KeyValuePair<string, Tally> kv in d.Value)
                {
                    List<string> at = new List<string>();
                    foreach (DateTime t in kv.Value.At) at.Add((t - d.Key).TotalSeconds.ToString("0.000", Fmt.Inv));
                    lines.Add(Csv.Join(d.Key.ToString("yyyy-MM-dd", Fmt.Inv), kv.Key, kv.Value.Label, kv.Value.Total.ToString(Fmt.Inv), kv.Value.Hits.ToString(Fmt.Inv),
                        kv.Value.Clear.ToString(Fmt.Inv), kv.Value.Lead.ToString("0.0", Fmt.Inv), string.Join(" ", at.ToArray())));
                }
            return lines;
        }

        public void Load(List<string[]> rows, DateTime today)
        {
            foreach (string[] f in rows)
            {
                DateTime d;
                if (f.Length < 8 || f[1].Length == 0 || !Fmt.Time(f[0], out d) || d < today.Date.AddDays(1 - DaysKept) || d > today) continue;
                Dictionary<string, Tally> day;
                if (!days.TryGetValue(d.Date, out day)) { day = new Dictionary<string, Tally>(StringComparer.OrdinalIgnoreCase); days[d.Date] = day; }
                Tally t = Get(day, f[1], f[2]);
                t.Total = Math.Max(0, Fmt.Int(f[3], 0));
                t.Hits = Math.Max(0, Math.Min(t.Total, Fmt.Int(f[4], 0)));
                t.Clear = Math.Max(0, Math.Min(t.Hits, Fmt.Int(f[5], 0)));
                t.Lead = Fmt.Dbl(f[6]);
                if (double.IsNaN(t.Lead)) t.Lead = 0;
                foreach (string a in f[7].Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    double s = Fmt.Dbl(a);
                    if (s >= 0 && s < 200000 && t.At.Count < t.Hits) t.At.Add(d.Date.AddMilliseconds(Math.Round(s * 1000)));
                }
            }
        }

        // Forget one suspect (after a fix, so its count starts again).
        public void Forget(string key)
        {
            foreach (Dictionary<string, Tally> d in days.Values) d.Remove(key);
        }
    }
}
