// Colours, sizes and the small set of controls the window is built from.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace GpuSnooze
{
    static class Theme
    {
        public static bool Dark;
        public static Color Back, Card, Line, Text, Muted, Accent, OnAccent, Good, Warn, Bad, Hover;
        public static Font Body, Small, Bold, Heading, Title, Number;
        static float scale = 1;

        public static void Load()
        {
            Dark = false;
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                if (k != null && k.GetValue("AppsUseLightTheme") is int) Dark = (int)k.GetValue("AppsUseLightTheme") == 0;
            Apply(Dark);
        }

        public static void Apply(bool dark)
        {
            Dark = dark;
            Back = dark ? Color.FromArgb(24, 26, 30) : Color.FromArgb(243, 244, 246);
            Card = dark ? Color.FromArgb(35, 38, 43) : Color.White;
            Line = dark ? Color.FromArgb(58, 62, 69) : Color.FromArgb(214, 218, 224);
            Hover = dark ? Color.FromArgb(47, 51, 58) : Color.FromArgb(232, 235, 239);
            Text = dark ? Color.FromArgb(236, 238, 241) : Color.FromArgb(28, 31, 36);
            Muted = dark ? Color.FromArgb(166, 172, 181) : Color.FromArgb(88, 95, 105);
            Accent = dark ? Color.FromArgb(122, 180, 255) : Color.FromArgb(22, 93, 178);
            OnAccent = dark ? Color.FromArgb(14, 22, 34) : Color.White;
            Good = dark ? Color.FromArgb(92, 200, 134) : Color.FromArgb(24, 122, 66);
            Warn = dark ? Color.FromArgb(240, 180, 84) : Color.FromArgb(158, 94, 0);
            Bad = dark ? Color.FromArgb(255, 128, 118) : Color.FromArgb(190, 40, 36);
            if (Body != null) return;
            Body = new Font("Segoe UI", 9.75f);
            Small = new Font("Segoe UI", 9f);
            Bold = new Font("Segoe UI Semibold", 9.75f);
            Heading = new Font("Segoe UI Semibold", 12f);
            Title = new Font("Segoe UI Semibold", 17f);
            Number = new Font("Segoe UI Semibold", 18f);
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
        }

        public static int S(int px) { return (int)Math.Round(px * scale); }

        public static void DarkTitle(Form f)
        {
            int on = Dark ? 1 : 0;
            try { Native.DwmSetWindowAttribute(f.Handle, 20, ref on, 4); } catch (EntryPointNotFoundException) { } catch (DllNotFoundException) { }
        }

        public static GraphicsPath Round(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            int d = Math.Max(1, radius * 2);
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // z on green: asleep. ! on red or amber: awake. The letter means it doesn't rely on colour alone.
        public static Icon TrayIcon(GpuPower power, bool battery, int size)
        {
            Color c = power == GpuPower.Asleep ? Color.FromArgb(36, 140, 78) : power == GpuPower.Unknown ? Color.FromArgb(110, 116, 125) : battery ? Color.FromArgb(207, 48, 42) : Color.FromArgb(190, 115, 10);
            string letter = power == GpuPower.Asleep ? "z" : power == GpuPower.Awake ? "!" : "?";
            using (Bitmap bmp = new Bitmap(size, size))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                using (SolidBrush b = new SolidBrush(c))
                using (Font f = new Font("Segoe UI", size * 0.68f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (GraphicsPath p = Round(new Rectangle(0, 0, size - 1, size - 1), Math.Max(2, size / 4)))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.FillPath(b, p);
                    SizeF s = g.MeasureString(letter, f, 1000, StringFormat.GenericTypographic);
                    g.DrawString(letter, f, Brushes.White, (size - s.Width) / 2f, (size - s.Height) / 2f - (letter == "z" ? size * 0.06f : 0), StringFormat.GenericTypographic);
                }
                IntPtr h = bmp.GetHicon();
                try { using (Icon i = Icon.FromHandle(h)) return (Icon)i.Clone(); }
                finally { Native.DestroyIcon(h); }
            }
        }
    }

    // Something that knows how tall it is at a given width.
    interface IFlow { int HeightFor(int width); }

    // Text that wraps.
    class TextBlock : Label, IFlow
    {
        const TextFormatFlags Flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding;

        public TextBlock(string text, Font font, Color colour)
        {
            AutoSize = false;
            UseMnemonic = false;
            Font = font;
            ForeColor = colour;
            BackColor = Color.Transparent;
            Text = text;
        }

        public int HeightFor(int width) { return Text.Length == 0 ? 0 : TextRenderer.MeasureText(Text, Font, new Size(Math.Max(10, width), 0), Flags).Height + 1; }

        protected override void OnPaint(PaintEventArgs e)
        {
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor, Flags);
        }
    }

    // Lays its children out top to bottom, full width.
    class Stack : Panel, IFlow
    {
        public int Gap = Theme.S(6);

        public Stack()
        {
            DoubleBuffered = true;
            BackColor = Color.Transparent;
            TabStop = false;
        }

        public T Put<T>(T c) where T : Control { Controls.Add(c); return c; }

        static int Height_(Control c, int width)
        {
            IFlow f = c as IFlow;
            return f != null ? f.HeightFor(width) : c.Height;
        }

        public int HeightFor(int width)
        {
            int inner = width - Padding.Horizontal, y = Padding.Top;
            bool any = false;
            foreach (Control c in Controls)
            {
                if (!Wanted(c)) continue;
                y += Height_(c, inner) + Gap;
                any = true;
            }
            return y - (any ? Gap : 0) + Padding.Bottom;
        }

        // Control.Visible is false for everything on a page that isn't showing yet, so hidden items are tagged instead.
        static bool Wanted(Control c) { return !"hidden".Equals(c.Tag); }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e); // works out the scroll bar
            int inner = ClientSize.Width - Padding.Horizontal, y = Padding.Top + AutoScrollPosition.Y;
            if (inner <= 0) return;
            foreach (Control c in Controls)
            {
                if (!Wanted(c)) continue;
                int h = Height_(c, inner);
                int w = c is IFlow || c is CheckBox ? inner : c.Width; // never shrink one to fit: it wouldn't grow back
                c.SetBounds(Padding.Left, y, w, h);
                y += h + Gap;
            }
        }
    }

    // A rounded panel.
    class Card : Stack
    {
        public Color Edge = Color.Empty;

        public Card()
        {
            Padding = new Padding(Theme.S(16), Theme.S(13), Theme.S(16), Theme.S(14));
            SetStyle(ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Back);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath p = Theme.Round(r, Theme.S(7)))
            using (SolidBrush b = new SolidBrush(Theme.Card))
            using (Pen line = new Pen(Theme.Line))
            {
                e.Graphics.FillPath(b, p);
                if (Edge != Color.Empty)
                {
                    e.Graphics.SetClip(p);
                    using (SolidBrush s = new SolidBrush(Edge)) e.Graphics.FillRectangle(s, 0, 0, Theme.S(4), Height);
                    e.Graphics.ResetClip();
                }
                e.Graphics.DrawPath(line, p);
            }
        }
    }

    // Children side by side, equal widths.
    class Columns : Panel, IFlow
    {
        public int Gap = Theme.S(10);

        public Columns() { BackColor = Color.Transparent; DoubleBuffered = true; }

        int Each(int width) { return Controls.Count == 0 ? width : (width - Gap * (Controls.Count - 1)) / Controls.Count; }

        public int HeightFor(int width)
        {
            int h = 0;
            foreach (Control c in Controls) { IFlow f = c as IFlow; h = Math.Max(h, f != null ? f.HeightFor(Each(width)) : c.Height); }
            return h;
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            int each = Each(ClientSize.Width), x = 0;
            foreach (Control c in Controls) { c.SetBounds(x, 0, each, ClientSize.Height); x += each + Gap; }
        }
    }

    // Controls on the left take their own width; the last ones sit at the right-hand end if RightFrom is set.
    class Row : Panel, IFlow
    {
        public int Gap = Theme.S(8);

        public Row() { BackColor = Color.Transparent; }

        public int HeightFor(int width)
        {
            int h = 0, x = 0, y = 0;
            foreach (Control c in Controls)
            {
                if (x > 0 && x + c.Width > width) { y += h + Gap; x = 0; h = 0; }
                x += c.Width + Gap;
                h = Math.Max(h, c.Height);
            }
            return y + h;
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            int x = 0, y = 0, h = 0;
            foreach (Control c in Controls)
            {
                if (x > 0 && x + c.Width > ClientSize.Width) { y += h + Gap; x = 0; h = 0; }
                c.Location = new Point(x, y);
                x += c.Width + Gap;
                h = Math.Max(h, c.Height);
            }
        }
    }

    class FlatButton : Button
    {
        public FlatButton(string text, bool primary, EventHandler click)
        {
            Text = text;
            Font = Theme.Bold;
            FlatStyle = FlatStyle.Flat;
            UseMnemonic = false;
            BackColor = primary ? Theme.Accent : Theme.Card;
            ForeColor = primary ? Theme.OnAccent : Theme.Text;
            FlatAppearance.BorderColor = primary ? Theme.Accent : Theme.Line;
            FlatAppearance.MouseOverBackColor = primary ? ControlPaint.Light(Theme.Accent, 0.15f) : Theme.Hover;
            FlatAppearance.MouseDownBackColor = Theme.Hover;
            Cursor = Cursors.Hand;
            Size t = TextRenderer.MeasureText(text, Font);
            Size = new Size(t.Width + Theme.S(24), t.Height + Theme.S(12));
            if (click != null) Click += click;
        }
    }

    // A tick box with an explanation under it.
    class Option : Stack
    {
        public readonly CheckBox Box;

        public Option(string text, string detail, bool on, Action<bool> changed)
        {
            Gap = Theme.S(1);
            Box = new CheckBox();
            Box.Text = text;
            Box.Font = Theme.Body;
            Box.ForeColor = Theme.Text;
            Box.UseMnemonic = false;
            Box.Checked = on;
            Box.AccessibleDescription = detail;
            Box.CheckedChanged += delegate { changed(Box.Checked); };
            Box.AutoSize = false;
            Size s = TextRenderer.MeasureText(text, Box.Font);
            Box.Size = new Size(s.Width + Theme.S(28), Math.Max(s.Height, Theme.S(18)) + Theme.S(4)); // room for the box itself
            Put(Box);
            if (detail.Length > 0)
            {
                Stack d = new Stack();
                d.Padding = new Padding(Theme.S(18), 0, 0, 0);
                d.Put(new TextBlock(detail, Theme.Small, Theme.Muted));
                Put(d);
            }
        }
    }

    // A big number with a caption.
    class Tile : Card
    {
        public Tile(string value, string caption, Color colour)
        {
            Gap = 0;
            Put(new TextBlock(value, Theme.Number, colour));
            Put(new TextBlock(caption, Theme.Small, Theme.Muted));
        }
    }

    // The last 24 hours: when the laptop was on battery, and every minute in which the GPU was awake.
    class Timeline : Control, IFlow
    {
        readonly List<Minute> minutes;
        readonly DateTime now;

        public Timeline(List<Minute> minutes, DateTime now)
        {
            this.minutes = minutes;
            this.now = now;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
            AccessibleRole = AccessibleRole.Chart;
            AccessibleName = "The last 24 hours";
            int wakes = 0;
            foreach (Minute m in minutes) wakes += m.Wakes;
            AccessibleDescription = Fmt.Count(wakes, "GPU wake", "GPU wakes") + " in the last 24 hours";
        }

        public int HeightFor(int width) { return Theme.S(74); }

        float X(DateTime t) { return (float)(Width * (1 - (now - t).TotalHours / 24)); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            int top = Theme.S(4), bar = Theme.S(40), battery = Theme.S(5);
            using (SolidBrush empty = new SolidBrush(Theme.Hover)) g.FillRectangle(empty, 0, top, Width, bar);
            using (SolidBrush on = new SolidBrush(Theme.Dark ? Color.FromArgb(44, 74, 58) : Color.FromArgb(205, 231, 215)))
            using (SolidBrush awake = new SolidBrush(Theme.Bad))
            using (SolidBrush awakeMains = new SolidBrush(Theme.Warn))
            using (SolidBrush bat = new SolidBrush(Theme.Accent))
            {
                foreach (Minute m in minutes)
                {
                    float x = X(m.T), w = Math.Max(1.2f, Width / 1440f + 0.4f);
                    g.FillRectangle(on, x, top, w, bar);
                    if (m.Battery) g.FillRectangle(bat, x, top + bar, w, battery);
                }
                foreach (Minute m in minutes) // on top, so a single wake isn't painted over by its neighbour
                {
                    if (m.AwakeSeconds <= 0) continue;
                    float h = bar * (float)Math.Min(1, 0.3 + 0.7 * m.AwakeSeconds / 60);
                    g.FillRectangle(m.Battery ? awake : awakeMains, X(m.T), top + bar - h, Math.Max(Theme.S(2), Width / 1440f), h);
                }
            }
            for (DateTime t = now.Date.AddHours(now.Hour - now.Hour % 4); t > now.AddHours(-24); t = t.AddHours(-4))
            {
                string label = t.ToString("HH:mm", Fmt.Inv);
                Size s = TextRenderer.MeasureText(label, Theme.Small);
                int x = (int)X(t) - s.Width / 2;
                if (x >= 0 && x + s.Width <= Width) TextRenderer.DrawText(g, label, Theme.Small, new Point(x, top + bar + battery + Theme.S(3)), Theme.Muted);
            }
        }
    }
}
