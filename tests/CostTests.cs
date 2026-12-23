// Tests for the breakdown of what used power above the base.

using System;
using System.Collections.Generic;

namespace GpuSnooze
{
    static partial class Tests
    {
        // Minutes on battery, each "name=cores" and so on.
        static void Spend(Costs c, double from, int count, double watts, double gpu, params string[] apps)
        {
            for (int i = 0; i < count; i++)
            {
                Minute m = M(from + i, true, 80, watts);
                m.AwakeSeconds = gpu;
                Dictionary<string, double> cores = new Dictionary<string, double>();
                foreach (string a in apps) cores[a.Split('=')[0]] = Fmt.Dbl(a.Split('=')[1]);
                c.Add(m, cores);
            }
        }

        static double Of(Breakdown d, string label) { Cause c = d.Causes.Find(delegate(Cause x) { return x.Label == label; }); return c == null ? 0 : Math.Round(c.Watts, 2); }

        static void Test_what_used_power_above_the_base()
        {
            Costs c = new Costs();
            Same(null, c.Since(T0, 2), "nothing yet");
            Spend(c, 0, 10, 5, 0, "Chrome=0.1", "Windows and services=0.2");
            Same(null, c.Since(T0, 2), "ten minutes isn't enough");
            Spend(c, 10, 10, 7, 0, "Chrome=0.6", "Claude=0.5", "Windows and services=0.2");
            Breakdown d = c.Since(T0, 2);
            Is(Math.Abs(d.Base - 5) < 0.001 && Math.Abs(d.Average - 6) < 0.001, "base 5 W, average 6 W: " + d.Base + ", " + d.Average);
            Same(0.5, Of(d, "Chrome"), "Chrome, for what it did beyond its quiet minutes");
            Same(0.5, Of(d, "Claude"), "Claude");
            Same(2, d.Causes.Count, "nothing for what never changed, and nothing left over");
            Same("mostly Chrome", d.Reasons.ContainsKey(T0.AddMinutes(12)) ? d.Reasons[T0.AddMinutes(12)] : "", "at one minute");
            Is(!d.Reasons.ContainsKey(T0.AddMinutes(3)), "nothing stood out in a quiet one");

            Spend(c, 20, 10, 15, 6, "Chrome=0.1", "Windows and services=0.2");
            d = c.Since(T0, 2);
            Same(Costs.Gpu, d.Causes[0].Label, "the GPU comes first");
            Is(Math.Abs(Of(d, Costs.Gpu) - 100 / 30.0) < 0.01, "ten minutes at 10 W over the base, spread over thirty: " + Of(d, Costs.Gpu));
            Spend(c, 30, 1, 9, 0, "Chrome=0.1", "Windows and services=0.2");
            Is(Of(c.Since(T0, 2), Costs.Rest) == 0, "the minute after a wake still belongs to it");
            Spend(c, 31, 5, 9, 0, "Chrome=0.1", "Windows and services=0.2");
            Is(Of(c.Since(T0, 2), Costs.Rest) > 0.4, "but later ones don't: that's everything else");

            double sum = 0, share = 0;
            d = c.Since(T0, 2);
            foreach (Cause x in d.Causes) { sum += x.Watts; share += x.Share; }
            Is(Math.Abs(sum - (d.Average - d.Base)) < 0.001 && Math.Abs(share - 1) < 0.001, "it adds up to what was measured");
            Same(Costs.Rest, d.Causes[d.Causes.Count - 1].Label, "everything else goes last");
            d = c.Since(T0.AddMinutes(10), 2);
            Same(26, d.Minutes, "only since then");
            Is(Math.Abs(d.Base - 5) < 0.001, "against the base of every minute known: " + d.Base);
        }

        static void Test_the_breakdown_never_overcharges()
        {
            Costs c = new Costs();
            Spend(c, 0, 20, 5, 0, "A=0.1");
            Breakdown d = c.Since(T0, 2);
            Same(0, d.Causes.Count, "at the base there's nothing to take apart");
            Is(d.Sentence.Contains("as low as this laptop goes"), "and it says so");
            string[] many = new string[12];
            for (int i = 0; i < many.Length; i++) many[i] = "App" + i + "=" + (0.2 + i * 0.05).ToString(Fmt.Inv);
            Spend(c, 20, 20, 8, 0, many);          // twelve apps, together good for far more than the 3 W there is
            d = c.Since(T0, double.NaN);
            Same(7, d.Causes.Count, "the six biggest, then the rest");
            Same("App11", d.Causes[0].Label, "biggest first");
            Is(Math.Abs(d.Above - 1.5) < 0.001, "3 W for half the time");
            foreach (Cause x in d.Causes) Is(x.Watts <= 1.5, x.Label + " isn't charged more than there was");
        }

        static void Test_the_breakdown_is_kept()
        {
            Costs a = new Costs(), b = new Costs();
            List<string[]> rows = new List<string[]>();
            for (int i = 0; i < 20; i++)
            {
                Dictionary<string, double> cores = new Dictionary<string, double>();
                cores["Odd|name=1, \"x\""] = i < 10 ? 0 : 0.5; cores["Tiny"] = 0.0001;
                rows.Add(Csv.Split(a.Add(M(i, true, 80, i < 10 ? 5 : 6), cores)));
            }
            rows.Add(new string[] { "rubbish" });
            rows.Add(new string[] { "2026-01-05T09:30:00", "", "0", "A=1" });
            b.Load(rows);
            Same(0.5, Of(b.Since(T0, 2), "Odd/name-1, \"x\""), "names with awkward characters survive");
            Same(a.Since(T0, 2).Sentence, b.Since(T0, 2).Sentence, "the same after a restart");
            Is(rows[15][3].IndexOf("Tiny", StringComparison.Ordinal) < 0, "next to nothing isn't written down");
        }

        static void Test_every_program_gets_a_name()
        {
            AppBench b = new AppBench();
            b.Put(2000, "chrome", "Google Chrome", 0.5);
            b.Put(3000, "powershell", null, 0.3);
            b.Put(3001, "csc", "Compiler", 0.2, 3000, false);
            b.Put(4000, "MsMpEng", null, 0.1);
            b.Put(5000, "svchost", null, 0.1);
            b.Minutes(1);
            Dictionary<string, double> cores = b.W.MinuteDone(8, true, true);
            Is(cores != null, "a minute's worth");
            if (cores == null) return;
            Func<string, double> used = delegate(string n) { double v; return cores.TryGetValue(n, out v) ? Math.Round(v, 2) : 0; };
            Same(0.5, used("Google Chrome"), "an app");
            Same(0.5, used("Command-line jobs"), "a script and what it started");
            Same(0.1, used("Microsoft Defender"), "Defender");
            Same(0.1, used("Windows and services"), "the rest of Windows");
            Is(b.W.MinuteDone(8, true, true) == null, "and it starts again");
        }

        static void Test_the_bars_draw()
        {
            foreach (bool dark in new bool[] { false, true })
            {
                Theme.Apply(dark);
                Costs c = new Costs();
                Spend(c, 0, 10, 5, 0, "Chrome=0.1");
                Spend(c, 10, 10, 9, 5, "Chrome=0.9", "A program with a very long name that can't possibly fit in the space there is=0.4");
                foreach (int width in new int[] { 60, 300, 900 })
                    using (CostBars bars = new CostBars(c.Since(T0, 2).Causes))
                    {
                        bars.Size = new System.Drawing.Size(width, bars.HeightFor(width));
                        using (System.Drawing.Bitmap p = new System.Drawing.Bitmap(width, bars.Height)) bars.DrawToBitmap(p, new System.Drawing.Rectangle(0, 0, width, bars.Height));
                        Is(bars.AccessibleDescription.Contains("Chrome 0."), "read out loud: " + bars.AccessibleDescription);
                    }
            }
            using (CostBars none = new CostBars(new List<Cause>())) Same(0, none.HeightFor(500), "takes no room when there's nothing");
        }
    }
}
