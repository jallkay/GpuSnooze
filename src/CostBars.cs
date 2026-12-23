// The breakdown as bars: a name, how much, and what part of everything above the base that is.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace GpuSnooze
{
    class CostBars : Control, IFlow
    {
        List<Cause> causes;

        public CostBars(List<Cause> causes)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
            AccessibleRole = AccessibleRole.Chart;
            AccessibleName = "What used power above the base";
            Show(causes);
        }

        public void Show(List<Cause> list)
        {
            causes = list;
            List<string> l = new List<string>();
            foreach (Cause c in list) l.Add(c.Label + " " + Fmt.Watts(c.Watts) + ", " + Percent(c));
            AccessibleDescription = string.Join("; ", l.ToArray());
            Invalidate();
        }

        static string Percent(Cause c) { return (100 * c.Share).ToString("0", Fmt.Inv) + "%"; }
        static int RowHeight { get { return Theme.S(26); } }

        public int HeightFor(int width) { return causes.Count * RowHeight; }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int names = Math.Min(Theme.S(210), Width * 2 / 5), figures = Theme.S(112), room = Math.Max(Theme.S(20), Width - names - figures);
            double most = 0;
            foreach (Cause c in causes) most = Math.Max(most, c.Watts);
            for (int i = 0; i < causes.Count; i++)
            {
                Cause c = causes[i];
                Rectangle row = new Rectangle(0, i * RowHeight, Width, RowHeight);
                const TextFormatFlags middle = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
                TextRenderer.DrawText(g, c.Label, Theme.Body, new Rectangle(0, row.Y, names - Theme.S(10), row.Height), Theme.Text, middle);
                int bar = Math.Max(Theme.S(3), most > 0 ? (int)(room * c.Watts / most) : 0), thick = Theme.S(12);
                using (SolidBrush b = new SolidBrush(c.Label == Costs.Gpu ? Theme.Bad : c.Label == Costs.Rest ? Theme.Muted : Theme.Accent))
                using (GraphicsPath p = Theme.Round(new Rectangle(names, row.Y + (row.Height - thick) / 2, bar, thick), Math.Min(Theme.S(3), bar / 2)))
                    g.FillPath(b, p);
                TextRenderer.DrawText(g, Fmt.Watts(c.Watts), Theme.Bold, new Rectangle(Width - figures + Theme.S(8), row.Y, Theme.S(56), row.Height), Theme.Text, middle | TextFormatFlags.Right);
                TextRenderer.DrawText(g, Percent(c), Theme.Body, new Rectangle(Width - Theme.S(44), row.Y, Theme.S(44), row.Height), Theme.Muted, middle | TextFormatFlags.Right);
            }
        }
    }
}
