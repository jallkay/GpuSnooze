// The battery since it was unplugged: charge above, draw below, on one timeline. Two graphs rather than one with two
// scales, because where two lines cross on different scales means nothing. Time asleep is left out and marked.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace GpuSnooze
{
    class BatteryGraph : Control, IFlow
    {
        // Where each minute goes. Time off is squeezed into a narrow break.
        internal class Track
        {
            public List<Minute> Minutes;
            public double[] At;
            public double Length;
            public List<int> Breaks = new List<int>(); // the minute that comes after each

            static bool Gap(Minute a, Minute b) { return (b.T - a.T).TotalMinutes > 3; }

            public Track(List<Minute> all)
            {
                // A minute or two awake in the middle of the night belongs to the night.
                List<Minute> minutes = new List<Minute>();
                for (int i = 0; i < all.Count; )
                {
                    int end = i + 1;
                    while (end < all.Count && !Gap(all[end - 1], all[end])) end++;
                    if (i == 0 || end == all.Count || end - i > 3) minutes.AddRange(all.GetRange(i, end - i));
                    i = end;
                }
                Minutes = minutes;
                At = new double[minutes.Count];
                for (int i = 1; i < minutes.Count; i++) if (Gap(minutes[i - 1], minutes[i])) Breaks.Add(i);
                double wide = Math.Max(1, minutes.Count * 0.05), x = 0;
                for (int i = 0; i < minutes.Count; i++)
                {
                    if (i > 0) x += Breaks.Contains(i) ? wide : 1;
                    At[i] = x;
                }
                Length = Math.Max(1, x);
            }

            public int Nearest(double at)
            {
                int best = 0;
                for (int i = 1; i < At.Length; i++) if (Math.Abs(At[i] - at) < Math.Abs(At[best] - at)) best = i;
                return best;
            }
        }

        // The top of the scale for watts. A few short peaks shouldn't flatten everything else, so they may go off the top.
        internal static double Highest(List<Minute> minutes)
        {
            List<double> w = new List<double>();
            double sum = 0;
            foreach (Minute m in minutes) if (!double.IsNaN(m.Watts)) { w.Add(m.Watts); sum += m.Watts; }
            if (w.Count == 0) return 10;
            w.Sort();
            double want = Math.Max(w[(int)(w.Count * 0.95)], sum / w.Count * 1.3);
            foreach (double t in new double[] { 10, 20, 30, 40, 60, 80, 100, 150 }) if (want <= t) return t;
            return 200;
        }

        // The latest stretch on battery, oldest first. Being charged while asleep or switched off ends one.
        internal static List<Minute> Spell(List<Minute> all)
        {
            int end = all.Count - 1;
            while (end >= 0 && !all[end].Battery) end--;
            int start = end;
            while (start > 0 && all[start - 1].Battery && !ChargedBetween(all[start - 1], all[start])) start--;
            return end < 0 ? new List<Minute>() : all.GetRange(start, end - start + 1);
        }

        internal static bool ChargedBetween(Minute a, Minute b) { return (b.T - a.T).TotalMinutes > 2.5 && a.Pct >= 0 && b.Pct > a.Pct + 1; }

        Track track;
        double top, average = double.NaN;
        int hover = -1;

        Dictionary<DateTime, string> reasons = new Dictionary<DateTime, string>();

        public BatteryGraph(List<Minute> minutes) : this(minutes, null) { }

        // With what stood out in each minute, for the pointer to say.
        public BatteryGraph(List<Minute> minutes, Breakdown why)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
            AccessibleRole = AccessibleRole.Chart;
            AccessibleName = "Battery and power draw since unplugging";
            Show(minutes, why);
        }

        public void Show(List<Minute> minutes, Breakdown why)
        {
            if (why != null) reasons = why.Reasons;
            track = new Track(minutes);
            top = Highest(minutes);
            average = Average(minutes);
            hover = -1;
            AccessibleDescription = Summary(minutes);
            Invalidate();
        }

        public bool PeaksCut { get { foreach (Minute m in track.Minutes) if (m.Watts > top) return true; return false; } }

        static double Average(List<Minute> m)
        {
            double sum = 0;
            int n = 0;
            foreach (Minute x in m) if (!double.IsNaN(x.Watts)) { sum += x.Watts; n++; }
            return n > 0 ? sum / n : double.NaN;
        }

        public static string Summary(List<Minute> m)
        {
            double mean = Average(m);
            string s = m[0].Pct >= 0 && m[m.Count - 1].Pct >= 0 ? m[0].Pct + "% down to " + m[m.Count - 1].Pct + "% in " : "";
            return s + Fmt.Dur(m.Count * 60) + " of use" + (double.IsNaN(mean) ? "" : ", averaging " + Fmt.Watts(mean)) + ".";
        }

        static int LeftRoom { get { return Theme.S(42); } }
        static int RightRoom { get { return Theme.S(62); } }
        static int Title_ { get { return Theme.S(29); } }
        static int Charge { get { return Theme.S(72); } }
        static int Draw { get { return Theme.S(92); } }
        static int Between { get { return Theme.S(8); } }

        public int HeightFor(int width) { return Title_ * 2 + Charge + Draw + Between + Theme.S(24); }

        Rectangle Plot(bool charge)
        {
            int w = Math.Max(10, Width - LeftRoom - RightRoom);
            return charge ? new Rectangle(LeftRoom, Title_, w, Charge) : new Rectangle(LeftRoom, Title_ * 2 + Charge + Between, w, Draw);
        }

        float X(int i, Rectangle r) { return r.X + (float)(track.At[i] / track.Length * r.Width); }
        float Y(double v, double max, Rectangle r) { return r.Bottom - (float)(Math.Max(0, Math.Min(max, v)) / max * r.Height); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Rectangle r = Plot(true);
            int h = track.Minutes.Count == 0 || e.X < r.X - Theme.S(8) || e.X > r.Right + Theme.S(8) ? -1 : track.Nearest((e.X - r.X) * track.Length / r.Width);
            if (h != hover) { hover = h; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover >= 0) { hover = -1; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            List<Minute> m = track.Minutes;
            Rectangle a = Plot(true), b = Plot(false);
            Label_(g, "Battery", Theme.Bold, Theme.Text, 0, 0, false);
            Label_(g, "Power draw", Theme.Bold, Theme.Text, 0, b.Y - Title_, false);
            Grid(g, a, 100, "%");
            Grid(g, b, top, " W");
            if (m.Count == 0) return;
            foreach (int i in track.Breaks) // a paler strip, so it doesn't look like time in use
                using (SolidBrush s = new SolidBrush(Theme.Hover))
                    foreach (Rectangle r in new Rectangle[] { a, b }) { float x = X(i - 1, r); g.FillRectangle(s, x, r.Y, Math.Max(2, X(i, r) - x), r.Height); }

            float middle = double.IsNaN(average) ? -1 : Y(average, top, b);
            if (middle >= 0)
                using (Pen p = new Pen(Theme.Muted, 1.5f)) { p.DashPattern = new float[] { 4, 3 }; g.DrawLine(p, b.X, middle, b.Right, middle); }
            Line(g, a, 100, delegate(Minute x) { return x.Pct < 0 ? double.NaN : x.Pct; });
            Line(g, b, top, delegate(Minute x) { return x.Watts; });
            using (SolidBrush red = new SolidBrush(Theme.Bad))
                for (int i = 0; i < m.Count; i++) if (m[i].Wakes > 0 || m[i].AwakeSeconds > 0) g.FillRectangle(red, X(i, b) - Theme.S(1), b.Bottom + Theme.S(1), Theme.S(2), Theme.S(5));
            Times(g, b);

            // The latest of each, and the average, by the right-hand end.
            Minute last = m[m.Count - 1];
            int line = TextRenderer.MeasureText("0", Theme.Bold).Height;
            if (last.Pct >= 0) End(g, a, last.Pct + "%", Y(last.Pct, 100, a), true);
            float latest = double.IsNaN(last.Watts) ? -1 : Y(last.Watts, top, b);
            if (latest >= 0) End(g, b, Fmt.Watts(last.Watts), latest, true);
            if (middle >= 0)
            {
                if (latest >= 0 && Math.Abs(middle - latest) < line) middle = middle <= latest && latest - line > b.Y ? latest - line : latest + line;
                End(g, b, "avg " + average.ToString("0.0", Fmt.Inv), middle, false);
            }
            if (hover >= 0 && hover < m.Count) Hover(g, a, b, m[hover]);
        }

        void Grid(Graphics g, Rectangle r, double max, string unit)
        {
            g.SmoothingMode = SmoothingMode.None;
            using (Pen p = new Pen(Theme.Line))
                foreach (double part in new double[] { 0, 0.5, 1 })
                {
                    int y = (int)Math.Round(r.Bottom - part * r.Height);
                    g.DrawLine(p, r.X, y, r.Right, y);
                    Label_(g, (max * part).ToString("0", Fmt.Inv) + (part == 0 ? "" : unit), Theme.Small, Theme.Muted, r.X - Theme.S(6), y - Theme.S(8), true);
                }
            g.SmoothingMode = SmoothingMode.AntiAlias;
        }

        void Line(Graphics g, Rectangle r, double max, Func<Minute, double> value)
        {
            // With more minutes than there's room for, each point is the average of a few.
            int step = Math.Max(1, (int)Math.Ceiling(track.Minutes.Count / (r.Width / 2.0)));
            List<PointF> run = new List<PointF>();
            for (int i = 0; i < track.Minutes.Count; i += step)
            {
                double sum = 0;
                int n = 0, end = Math.Min(track.Minutes.Count, i + step);
                bool stop = false;
                for (int k = i; k < end; k++)
                {
                    if (track.Breaks.Contains(k)) stop = true;
                    double v = value(track.Minutes[k]);
                    if (!double.IsNaN(v)) { sum += v; n++; }
                }
                if (stop) { Stroke(g, r, run); run.Clear(); }
                if (n > 0) run.Add(new PointF(X(i, r), Y(sum / n, max, r)));
            }
            Stroke(g, r, run);
        }

        static void Stroke(Graphics g, Rectangle r, List<PointF> run)
        {
            if (run.Count == 0) return;
            using (Pen p = new Pen(Theme.Accent, Theme.S(2)))
            using (SolidBrush wash = new SolidBrush(Color.FromArgb(26, Theme.Accent)))
            {
                p.LineJoin = LineJoin.Round;
                p.StartCap = p.EndCap = LineCap.Round;
                if (run.Count == 1) { g.DrawLine(p, run[0], new PointF(run[0].X + 0.1f, run[0].Y)); return; }
                List<PointF> area = new List<PointF>(run);
                area.Add(new PointF(run[run.Count - 1].X, r.Bottom));
                area.Add(new PointF(run[0].X, r.Bottom));
                g.FillPolygon(wash, area.ToArray());
                g.DrawLines(p, run.ToArray());
            }
        }

        // Clock times along the bottom, giving way to how long each break was.
        void Times(Graphics g, Rectangle r)
        {
            int y = r.Bottom + Theme.S(8);
            List<Rectangle> taken = new List<Rectangle>();
            foreach (int i in track.Breaks)
                Place(g, Off((track.Minutes[i].T - track.Minutes[i - 1].T).TotalHours), (X(i - 1, r) + X(i, r)) / 2, y, taken, r);
            double each = r.Width / track.Length;
            int every = 240;
            foreach (int c in new int[] { 5, 10, 15, 30, 60, 120 }) if (c * each >= Theme.S(64)) { every = c; break; }
            for (int i = 0; i < track.Minutes.Count; i++)
            {
                DateTime t = track.Minutes[i].T;
                int now = (int)t.TimeOfDay.TotalMinutes, before = i == 0 ? -1 : (int)track.Minutes[i - 1].T.TimeOfDay.TotalMinutes;
                if (i > 0 && now / every != before / every && !track.Breaks.Contains(i)) Place(g, t.Date.AddMinutes(now / every * every).ToString("HH:mm", Fmt.Inv), X(i, r), y, taken, r);
            }
        }

        static string Off(double hours) { return (hours < 1.5 ? Math.Round(hours * 60) + " min" : Math.Round(hours) + " h") + " off"; }

        static void Place(Graphics g, string text, float middle, int y, List<Rectangle> taken, Rectangle r)
        {
            Size s = TextRenderer.MeasureText(text, Theme.Small);
            int x = Math.Max(r.X - Theme.S(20), Math.Min(r.Right + Theme.S(30) - s.Width, (int)middle - s.Width / 2));
            Rectangle here = new Rectangle(x - Theme.S(4), y, s.Width + Theme.S(8), s.Height);
            foreach (Rectangle t in taken) if (t.IntersectsWith(here)) return;
            taken.Add(here);
            TextRenderer.DrawText(g, text, Theme.Small, new Point(x, y), Theme.Muted);
        }

        static void End(Graphics g, Rectangle r, string text, float y, bool latest)
        {
            if (latest) Dot(g, r.Right, y);
            Font f = latest ? Theme.Bold : Theme.Small;
            int h = TextRenderer.MeasureText(text, f).Height;
            TextRenderer.DrawText(g, text, f, new Point(r.Right + Theme.S(6), (int)y - h / 2), latest ? Theme.Text : Theme.Muted);
        }

        static void Dot(Graphics g, float x, float y)
        {
            float d = Theme.S(8), ring = Theme.S(2);
            using (SolidBrush card = new SolidBrush(Theme.Card)) g.FillEllipse(card, x - d / 2 - ring, y - d / 2 - ring, d + 2 * ring, d + 2 * ring);
            using (SolidBrush b = new SolidBrush(Theme.Accent)) g.FillEllipse(b, x - d / 2, y - d / 2, d, d);
        }

        void Hover(Graphics g, Rectangle a, Rectangle b, Minute m)
        {
            float x = X(hover, a);
            using (Pen p = new Pen(Theme.Muted)) { g.DrawLine(p, x, a.Y, x, a.Bottom); g.DrawLine(p, x, b.Y, x, b.Bottom); }
            if (m.Pct >= 0) Dot(g, x, Y(m.Pct, 100, a));
            if (!double.IsNaN(m.Watts)) Dot(g, x, Y(m.Watts, top, b));
            string t = m.T.ToString("HH:mm", Fmt.Inv) + "   " + (m.Pct >= 0 ? m.Pct + "%   " : "") + (double.IsNaN(m.Watts) ? "" : Fmt.Watts(m.Watts)) + (m.AwakeSeconds > 0 ? "   GPU awake " + m.AwakeSeconds.ToString("0", Fmt.Inv) + " s" : "");
            string because;
            if (reasons.TryGetValue(m.T, out because) && because.Length > 0) t += "   " + because;
            Size s = TextRenderer.MeasureText(t, Theme.Bold);
            Label_(g, t, Theme.Bold, Theme.Text, Math.Max(Theme.S(80), Math.Min(Width - s.Width, (int)x - s.Width / 2)), 0, false);
        }

        static void Label_(Graphics g, string text, Font f, Color c, int x, int y, bool right)
        {
            if (right) x -= TextRenderer.MeasureText(text, f).Width - Theme.S(4);
            TextRenderer.DrawText(g, text, f, new Point(x, y), c);
        }
    }
}
