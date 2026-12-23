// Tests for the battery graph.

using System;
using System.Collections.Generic;
using System.Drawing;

namespace GpuSnooze
{
    static partial class Tests
    {
        static Minute M(double at, bool battery, int pct, double watts)
        {
            Minute m = new Minute();
            m.T = T0.AddMinutes(at); m.Battery = battery; m.Pct = pct; m.Watts = battery ? watts : double.NaN;
            return m;
        }

        static void Test_the_latest_stretch_on_battery()
        {
            List<Minute> l = new List<Minute>();
            Same(0, BatteryGraph.Spell(l).Count, "nothing yet");
            for (int i = 0; i < 5; i++) l.Add(M(i, true, 90 - i, 9));
            for (int i = 5; i < 9; i++) l.Add(M(i, false, 90 + i, 0));
            Same(5, BatteryGraph.Spell(l).Count, "plugged in now: the last time it was unplugged");
            for (int i = 9; i < 19; i++) l.Add(M(i, true, 99 - i, 9));
            Same(10, BatteryGraph.Spell(l).Count, "on battery now: since it was unplugged");
            for (int i = 0; i < 3; i++) l.Add(M(500 + i, true, 78 - i, 9));
            Same(13, BatteryGraph.Spell(l).Count, "asleep and still unplugged: carries on");
            for (int i = 0; i < 4; i++) l.Add(M(900 + i, true, 100 - i, 9));
            Same(4, BatteryGraph.Spell(l).Count, "charged while it was off: starts again");
            for (int i = 0; i < 4; i++) l.Add(M(904 + i, false, 97, 0));
            Same(4, BatteryGraph.Spell(l).Count, "and that's the last one once plugged in");
        }

        static void Test_time_asleep_is_squeezed()
        {
            List<Minute> l = new List<Minute>();
            for (int i = 0; i < 50; i++) l.Add(M(i, true, 90, 9));
            for (int i = 0; i < 50; i++) l.Add(M(1100 + i, true, 80, 9));
            BatteryGraph.Track t = new BatteryGraph.Track(l);
            Same(1, t.Breaks.Count, "one break");
            Same(50, t.Breaks[0], "in the right place");
            Is(t.Length < 110, "18 hours asleep takes little room: " + t.Length);
            for (int i = 1; i < l.Count; i++) if (t.At[i] <= t.At[i - 1]) Is(false, "always moves to the right");
            Same(0, t.Nearest(-5), "before the start");
            Same(99, t.Nearest(1e6), "after the end");
            Same(20, t.Nearest(20.4), "the nearest minute");
            l.Insert(50, M(400, true, 85, 40));
            t = new BatteryGraph.Track(l);
            Same(1, t.Breaks.Count, "a minute awake in the night doesn't split it");
            Same(100, t.Minutes.Count, "and is left out");
        }

        static void Test_the_scale_for_watts()
        {
            List<Minute> l = new List<Minute>();
            for (int i = 0; i < 60; i++) l.Add(M(i, true, 90, 7 + i % 3));
            Same(20.0, BatteryGraph.Highest(l), "round, with some room above");
            l[5].Watts = 44;
            Same(20.0, BatteryGraph.Highest(l), "one peak doesn't flatten the rest");
            foreach (Minute m in l) m.Watts = 35;
            Same(60.0, BatteryGraph.Highest(l), "a heavy load");
            foreach (Minute m in l) m.Watts = double.NaN;
            Same(10.0, BatteryGraph.Highest(l), "no readings");
            Same("90% down to 90% in 1 h 00 min of use.", BatteryGraph.Summary(l), "summary without watts");
            foreach (Minute m in l) m.Watts = 8;
            l[59].Pct = 78;
            Same("90% down to 78% in 1 h 00 min of use, averaging 8.0 W.", BatteryGraph.Summary(l), "summary");
        }

        // Draws it at several sizes, with awkward data, and checks that the lines are where they should be.
        static void Test_the_graph_draws()
        {
            Theme.Apply(false);
            Random r = new Random(5);
            foreach (int n in new int[] { 1, 2, 40, 3000 })
                foreach (int width in new int[] { 60, 700, 1600 })
                {
                    List<Minute> l = new List<Minute>();
                    for (int i = 0; i < n; i++)
                    {
                        Minute m = M(i + (i > n / 2 ? 900 : 0), true, i % 7 == 3 ? -1 : 100 - 60 * i / n, i % 11 == 5 ? double.NaN : r.Next(5, 60));
                        m.AwakeSeconds = i % 20 == 0 ? 4 : 0;
                        l.Add(m);
                    }
                    using (BatteryGraph g = new BatteryGraph(l))
                    {
                        g.Size = new Size(width, g.HeightFor(width));
                        using (Bitmap b = new Bitmap(g.Width, g.Height)) g.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height));
                    }
                }
            List<Minute> flat = new List<Minute>();
            for (int i = 0; i < 100; i++) flat.Add(M(i, true, 50, 10));
            using (BatteryGraph g = new BatteryGraph(flat))
            {
                g.Size = new Size(700, g.HeightFor(700));
                using (Bitmap b = new Bitmap(g.Width, g.Height))
                {
                    g.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height));
                    int found = 0, x = 300;
                    List<int> at = new List<int>();
                    for (int y = 0; y < b.Height; y++) { Color c = b.GetPixel(x, y); if (Math.Abs(c.R - Theme.Accent.R) + Math.Abs(c.G - Theme.Accent.G) + Math.Abs(c.B - Theme.Accent.B) < 40) { if (at.Count == 0 || y > at[at.Count - 1] + 2) found++; at.Add(y); } }
                    Same(2, found, "one line in each graph");
                    double scale = Theme.S(100) / 100.0;
                    Is(at.Count > 0 && Math.Abs(at[0] - (29 + 36) * scale) <= 3, "50% is half way up: " + (at.Count > 0 ? at[0].ToString() : "none"));
                }
            }
        }
    }
}
