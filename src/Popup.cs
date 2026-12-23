// The small window by the clock that asks about apps. It never takes the keyboard away from what you're doing, and goes
// away by itself after a minute.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace GpuSnooze
{
    class Popup : Form
    {
        readonly Offer offer;
        readonly HashSet<string> ticked = new HashSet<string>();
        readonly Stack body = new Stack();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        TextBlock gain;
        FlatButton close, never;
        int left = 60;
        bool answered, closing;

        // Asked for by the buttons. All but Close are called on this window's thread; Close on one of its own.
        public Func<string, Outcome> CloseApp;
        public Action<List<string>, double> Quiet = delegate { };  // these apps, for this many hours
        public Action<List<string>> Never = delegate { };

        public Popup(Offer offer)
        {
            this.offer = offer;
            foreach (OfferedApp a in offer.Apps) ticked.Add(a.Key);
            Text = offer.Title;
            Font = Theme.Body;
            BackColor = Theme.Card;
            ForeColor = Theme.Text;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            KeyPreview = true;
            body.Dock = DockStyle.Fill;
            body.BackColor = Theme.Card;
            body.Gap = Theme.S(9);
            body.Padding = new Padding(Theme.S(18), Theme.S(15), Theme.S(18), Theme.S(16));
            Controls.Add(body);
            Question();
            Fit();
            timer.Interval = 1000;
            timer.Tick += delegate { Second(); };
            timer.Start();
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams p = base.CreateParams;
                p.ExStyle |= 0x88;         // always on top, and not in Alt+Tab
                p.ClassStyle |= 0x20000;   // a shadow
                return p;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int round = 2;
            try { Native.DwmSetWindowAttribute(Handle, 33, ref round, 4); } catch (EntryPointNotFoundException) { } catch (DllNotFoundException) { }
        }

        void Fit()
        {
            int width = Theme.S(436);
            ClientSize = new Size(width, body.HeightFor(width));
            Rectangle r = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(r.Right - Width - Theme.S(14), r.Bottom - Height - Theme.S(14));
        }

        void Question()
        {
            OfferedApp first = offer.Apps[0];
            bool canClose = !offer.Busy || !first.Protected;
            body.Put(new TextBlock(offer.Title, Theme.Heading, Theme.Text));
            body.Put(new TextBlock(offer.Text, Theme.Body, Theme.Text));
            if (!offer.Busy)
                foreach (OfferedApp a in offer.Apps)
                {
                    OfferedApp app = a;
                    string detail = "Using " + Offer.Share(a.Cores) + ", " + Offer.Unused(a.UnusedFor);
                    if (offer.Apps.Count == 1) body.Put(new TextBlock(detail, Theme.Small, Theme.Muted));
                    else body.Put(new Option(a.Label, detail, true, delegate(bool on) { if (on) ticked.Add(app.Key); else ticked.Remove(app.Key); Ticks(); }));
                }
            gain = body.Put(new TextBlock("", Theme.Body, Theme.Text));
            Row r = new Row();
            if (canClose) r.Controls.Add(close = new FlatButton("Close all 6 apps", true, delegate { CloseThem(); }));
            FlatButton no = new FlatButton(canClose ? "Not now" : "OK", !canClose, delegate { Answer(4); });
            r.Controls.Add(no);
            CancelButton = no;
            r.Controls.Add(never = new FlatButton("Never ask about these 6", false, delegate { Never(Chosen()); Answer(0); }));
            body.Put(r);
            Ticks();
        }

        List<string> Chosen()
        {
            List<string> l = new List<string>();
            foreach (OfferedApp a in offer.Apps) if (ticked.Contains(a.Key)) l.Add(a.Key);
            return l;
        }

        static void Rename(FlatButton b, string text)
        {
            b.Text = text;
            b.Width = TextRenderer.MeasureText(text, b.Font).Width + Theme.S(24);
        }

        void Ticks()
        {
            OfferedApp first = offer.Apps[0];
            int n = ticked.Count;
            if (offer.Busy && first.Protected) gain.Text = "BladeBattery won't offer to close it, because closing security, syncing, remote work or hardware software can cause trouble. If you don't need it, quit it yourself.";
            else gain.Text = offer.Gain(ticked) + (offer.Busy ? " If it's in the middle of something, that will stop." : "");
            if (close != null) { Rename(close, offer.Apps.Count == 1 ? "Close it" : n == 1 ? "Close 1 app" : "Close " + n + " apps"); close.Enabled = n > 0; }
            string whom = n == 1 ? "this app" : "these " + n;
            foreach (OfferedApp a in offer.Apps) if (n == 1 && offer.Apps.Count > 1 && ticked.Contains(a.Key) && a.Label.Length <= 16) whom = a.Label;
            Rename(never, (offer.Busy && first.Protected ? "Never tell me about " : "Never ask about ") + (n == 0 ? "these" : whom));
            never.Enabled = n > 0;
            if (Created) { body.PerformLayout(); Fit(); }
        }

        void Second()
        {
            if (closing) return;
            if (Bounds.Contains(Cursor.Position) || ContainsFocus) { left = Math.Max(left, 15); return; } // still being read
            if (--left > 0) return;
            if (!answered) Answer(1); else Close();
        }

        void Answer(double hours)
        {
            answered = true;
            if (hours > 0) { List<string> all = new List<string>(); foreach (OfferedApp a in offer.Apps) all.Add(a.Key); Quiet(all, hours); }
            Close();
        }

        void CloseThem()
        {
            List<string> keys = Chosen();
            if (keys.Count == 0 || closing) return;
            answered = closing = true;
            Replace("Closing...", "Asking " + (keys.Count == 1 ? "it" : "them") + " to close. If one asks about saving, answer it as usual.", false);
            Dictionary<string, Outcome> results = new Dictionary<string, Outcome>();
            Thread t = new Thread(delegate()
            {
                foreach (string k in keys)
                {
                    try { results[k] = CloseApp(k); }
                    catch (Exception ex) { Log.Write("Couldn't close an app: " + ex); results[k] = Outcome.StillRunning; }
                }
                try { BeginInvoke(new Action(delegate { Done(results); })); } catch (InvalidOperationException) { } // GpuSnooze is closing
            });
            t.IsBackground = true;
            t.Start();
        }

        internal void Done(Dictionary<string, Outcome> results)
        {
            closing = false;
            left = 15;
            List<string> open = new List<string>();
            foreach (KeyValuePair<string, Outcome> r in results) if (r.Value != Outcome.Closed) open.Add(r.Key);
            if (open.Count > 0) Quiet(open, 4);
            Replace(open.Count == 0 ? "Done" : open.Count == results.Count ? "Still running" : "Mostly done", Summary(offer, results), true);
        }

        internal static string Summary(Offer offer, Dictionary<string, Outcome> results)
        {
            List<string> closed = new List<string>(), asking = new List<string>(), still = new List<string>();
            foreach (OfferedApp a in offer.Apps)
            {
                Outcome r;
                if (results.TryGetValue(a.Key, out r)) (r == Outcome.Closed ? closed : r == Outcome.Asking ? asking : still).Add(a.Label);
            }
            List<string> t = new List<string>();
            if (closed.Count > 0) t.Add("Closed " + And(closed) + ".");
            if (asking.Count > 0) t.Add(And(asking) + (asking.Count == 1 ? " still has a window open. It" : " still have windows open. They") + " may be asking you about saving.");
            if (still.Count > 0) t.Add(And(still) + (still.Count == 1 ? " is still running. If you want it closed, right-click its icon" : " are still running. If you want them closed, right-click their icons") + " by the clock.");
            return string.Join(" ", t.ToArray());
        }

        static string And(List<string> l)
        {
            if (l.Count == 1) return l[0];
            return string.Join(", ", l.GetRange(0, l.Count - 1).ToArray()) + " and " + l[l.Count - 1];
        }

        void Replace(string title, string text, bool ok)
        {
            List<Control> old = new List<Control>();
            foreach (Control c in body.Controls) old.Add(c);
            body.Controls.Clear();
            foreach (Control c in old) c.Dispose();
            close = never = null;
            Text = title;
            body.Put(new TextBlock(title, Theme.Heading, Theme.Text));
            body.Put(new TextBlock(text, Theme.Body, Theme.Text));
            if (ok)
            {
                Row r = new Row();
                FlatButton b = new FlatButton("OK", true, delegate { Close(); });
                r.Controls.Add(b);
                CancelButton = b;
                body.Put(r);
            }
            body.PerformLayout();
            Fit();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }
}
