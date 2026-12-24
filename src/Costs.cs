// What used the battery, above the least the laptop ever draws.
//
// The base is what the quietest tenth of minutes on battery drew: screen, Wi-Fi, memory and so on. For every other
// minute, each program is charged for the processor time it used beyond what it uses in those quiet minutes, at the rate
// this laptop's battery has shown a busy core to cost. What that doesn't explain is put down to the GPU if it was awake,
// and otherwise left as "everything else". So it's an estimate, but one that always adds up to the measured average.
//
// Minutes with the screen off never get here: they draw less than the base could be with it on. See Monitor.CloseMinute.

using System;
using System.Collections.Generic;

namespace GpuSnooze
{
    // One minute on battery: what was drawn, and how many cores each program kept busy.
    class MinuteCost
    {
        public DateTime T;
        public double Watts, GpuSeconds;
        public Dictionary<string, double> Cores = new Dictionary<string, double>();
    }

    class Cause
    {
        public string Label;
        public double Watts;    // on average, over the whole stretch
        public double Share;    // of everything above the base
    }

    // A stretch on battery, taken apart.
    class Breakdown
    {
        public DateTime From;
        public int Minutes;
        public double Average, Base;
        public List<Cause> Causes = new List<Cause>();                                          // biggest first, "everything else" last
        public Dictionary<DateTime, string> Reasons = new Dictionary<DateTime, string>();       // what stood out in a minute

        public double Above { get { return Math.Max(0, Average - Base); } }

        public string Sentence
        {
            get
            {
                string s = "Averaging " + Fmt.Watts(Average) + " over " + Fmt.Dur(Minutes * 60) + " with the screen on. ";
                if (Causes.Count == 0) return s + "That's about as low as this laptop goes, so there's nothing to take apart.";
                return s + "About " + Fmt.Watts(Base) + " of that is the base: the screen, Wi-Fi, memory and whatever else is on even when little is happening. The other " + Fmt.Watts(Above) + " went on:";
            }
        }
    }

    class Costs
    {
        public const string Header = "time,watts,gpu_awake_s,cores_by_app";
        public const string Gpu = "NVIDIA GPU awake", Rest = "Everything else";
        public const int Enough = 15;           // minutes before there's anything to say
        const int Most = 3000, Shown = 6;
        const double UsualPerCore = 2;          // watts, until this laptop's own figure is known

        readonly List<MinuteCost> minutes = new List<MinuteCost>();
        Breakdown last;
        string lastFor;

        public string Add(Minute m, Dictionary<string, double> cores)
        {
            MinuteCost c = new MinuteCost();
            c.T = m.T; c.Watts = m.Watts; c.GpuSeconds = m.AwakeSeconds;
            List<string> parts = new List<string>();
            foreach (KeyValuePair<string, double> kv in cores)
            {
                if (kv.Value < 0.002) continue;
                string name = kv.Key.Replace('|', '/').Replace('=', '-');
                c.Cores[name] = kv.Value;
                parts.Add(name + "=" + kv.Value.ToString("0.###", Fmt.Inv));
            }
            Keep(c);
            return Csv.Join(Fmt.Stamp(c.T), Fmt.N(c.Watts, "0.0"), Fmt.N(c.GpuSeconds, "0"), string.Join("|", parts.ToArray()));
        }

        void Keep(MinuteCost c)
        {
            minutes.Add(c);
            if (minutes.Count > Most + 500) minutes.RemoveRange(0, 500);
        }

        public void Load(List<string[]> rows)
        {
            foreach (string[] f in rows)
            {
                MinuteCost c = new MinuteCost();
                if (f.Length < 4 || !Fmt.Time(f[0], out c.T) || double.IsNaN(c.Watts = Fmt.Dbl(f[1]))) continue;
                c.GpuSeconds = Math.Max(0, Fmt.Int(f[2], 0));
                foreach (string part in f[3].Split('|'))
                {
                    int eq = part.LastIndexOf('=');
                    double v;
                    if (eq > 0 && !double.IsNaN(v = Fmt.Dbl(part.Substring(eq + 1))) && v >= 0) c.Cores[part.Substring(0, eq)] = v;
                }
                Keep(c);
            }
        }

        // Null until there's enough to go on.
        public Breakdown Since(DateTime from, double perCore)
        {
            string key = Fmt.Stamp(from) + "|" + (minutes.Count == 0 ? "" : minutes.Count + "|" + minutes[minutes.Count - 1].T.Ticks);
            if (key != lastFor) { lastFor = key; last = Work(from, double.IsNaN(perCore) ? UsualPerCore : perCore); }
            return last;
        }

        Breakdown Work(DateTime from, double perCore)
        {
            // The base, and what each program does while nothing much is going on.
            List<MinuteCost> quiet = minutes.FindAll(delegate(MinuteCost c) { return c.GpuSeconds == 0; });
            quiet.Sort(delegate(MinuteCost a, MinuteCost b) { return a.Watts.CompareTo(b.Watts); });
            quiet = quiet.GetRange(0, Math.Min(quiet.Count, Math.Max(3, quiet.Count / 10)));
            Breakdown d = new Breakdown();
            Dictionary<string, double> idle = new Dictionary<string, double>();
            foreach (MinuteCost c in quiet)
            {
                d.Base += c.Watts / quiet.Count;
                foreach (KeyValuePair<string, double> kv in c.Cores) Put(idle, kv.Key, kv.Value / quiet.Count);
            }

            Dictionary<string, double> total = new Dictionary<string, double>();
            for (int i = 0; i < minutes.Count; i++)
            {
                MinuteCost c = minutes[i];
                if (c.T < from) continue;
                if (d.Minutes++ == 0) d.From = c.T;
                d.Average += c.Watts;
                double over = c.Watts - d.Base;
                if (over <= 0) continue;
                // The battery's gauge is a few seconds behind, so a wake can show in the minute after it.
                bool gpu = c.GpuSeconds > 0 || (i > 0 && minutes[i - 1].GpuSeconds > 0 && (c.T - minutes[i - 1].T).TotalSeconds < 90);
                Dictionary<string, double> part = Split(c, over, idle, perCore, gpu);
                string most = null;
                foreach (KeyValuePair<string, double> kv in part)
                {
                    Put(total, kv.Key, kv.Value);
                    if (kv.Key != Rest && (most == null || kv.Value > part[most])) most = kv.Key;
                }
                if (most != null && part[most] >= 0.5 && part[most] >= over * 0.4) d.Reasons[c.T] = most == Gpu ? "" : "mostly " + most;
            }
            if (quiet.Count < 3 || d.Minutes < Enough) return null;
            d.Average /= d.Minutes;

            double sum = 0, rest = 0;
            foreach (double v in total.Values) sum += v;
            if (d.Above < 0.15 || sum <= 0) return d;
            List<Cause> all = new List<Cause>();
            foreach (KeyValuePair<string, double> kv in total)
            {
                Cause c = new Cause();
                c.Label = kv.Key; c.Share = kv.Value / sum; c.Watts = c.Share * d.Above; // so that it adds up to what was measured
                if (kv.Key == Rest) rest += c.Share; else all.Add(c);
            }
            all.Sort(delegate(Cause a, Cause b) { return b.Watts != a.Watts ? b.Watts.CompareTo(a.Watts) : string.CompareOrdinal(a.Label, b.Label); });
            foreach (Cause c in all) if (d.Causes.Count < Shown && c.Watts >= 0.05) d.Causes.Add(c); else rest += c.Share;
            if (rest > 0)
            {
                Cause c = new Cause();
                c.Label = Rest; c.Share = rest; c.Watts = rest * d.Above;
                d.Causes.Add(c);
            }
            return d;
        }

        static Dictionary<string, double> Split(MinuteCost c, double over, Dictionary<string, double> idle, double perCore, bool gpu)
        {
            Dictionary<string, double> part = new Dictionary<string, double>();
            double busy = 0;
            foreach (KeyValuePair<string, double> kv in c.Cores)
            {
                double usual;
                idle.TryGetValue(kv.Key, out usual);
                if (kv.Value <= usual) continue;
                part[kv.Key] = kv.Value - usual;
                busy += kv.Value - usual;
            }
            double programs = Math.Min(over, busy * perCore);
            foreach (string name in new List<string>(part.Keys)) part[name] *= programs / busy;
            if (over > programs) Put(part, gpu ? Gpu : Rest, over - programs);
            return part;
        }

        static void Put(Dictionary<string, double> d, string key, double v)
        {
            double had;
            d.TryGetValue(key, out had);
            d[key] = had + v;
        }
    }
}
