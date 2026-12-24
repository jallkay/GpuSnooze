// The window: Now, What wakes it, Check-up, Battery saver, Keyboard (Razer only) and Settings.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace GpuSnooze
{
    class MainForm : Form
    {
        readonly Settings settings;
        readonly Monitor monitor;
        readonly KeyLights lights;       // null if this laptop's keyboard isn't one GpuSnooze knows
        readonly string razer;           // Razer model name, or null
        readonly Panel nav, host;
        readonly Dictionary<string, Button> tabs = new Dictionary<string, Button>();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        Stack page;
        string current = "", signature = "";
        Action<View> live;               // updates the numbers on the page showing, without rebuilding it
        internal Func<List<Finding>> Checks;             // the example pictures swap in made-up results here,
        internal Func<string, string, List<TaskInfo>> FindTask = Tasks.Starting; // and here
        int generation;                  // goes up when the page changes, so late background results are dropped

        public MainForm(Settings settings, Monitor monitor, KeyLights lights, string razer)
        {
            this.settings = settings;
            this.monitor = monitor;
            this.lights = lights;
            this.razer = razer;
            Checks = delegate { return Checkup.Run(monitor.Look(), settings, monitor); };
            Theme.Load();
            Text = About.Name;
            Font = Theme.Body;
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
            ClientSize = new Size(Math.Min(Theme.S(980), area.Width - 40), Math.Min(Theme.S(720), area.Height - 60));
            MinimumSize = new Size(Math.Min(Theme.S(720), area.Width), Math.Min(Theme.S(480), area.Height));
            Icon = Theme.TrayIcon(GpuPower.Asleep, false, 32);
            KeyPreview = true;

            host = new Panel();
            host.Dock = DockStyle.Fill;
            nav = new Panel();
            nav.BackColor = Color.Empty;
            nav.Dock = DockStyle.Left;
            nav.Width = Theme.S(172);
            nav.Padding = new Padding(Theme.S(10), Theme.S(14), Theme.S(10), Theme.S(10));
            Controls.Add(host);
            Controls.Add(nav);

            List<string[]> items = new List<string[]>();
            items.Add(new string[] { "now", "Now" });
            items.Add(new string[] { "wakes", "What wakes it" });
            items.Add(new string[] { "checkup", "Check-up" });
            items.Add(new string[] { "saver", "Battery saver" });
            if (razer != null || lights != null) items.Add(new string[] { "keyboard", "Keyboard" });
            items.Add(new string[] { "settings", "Settings" });
            int y = nav.Padding.Top;
            foreach (string[] i in items)
            {
                string id = i[0];
                Button b = new Button();
                b.Text = i[1];
                b.TextAlign = ContentAlignment.MiddleLeft;
                b.Padding = new Padding(Theme.S(8), 0, 0, 0);
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderSize = 0;
                b.FlatAppearance.MouseOverBackColor = Theme.Hover;
                b.Cursor = Cursors.Hand;
                b.SetBounds(nav.Padding.Left, y, nav.Width - nav.Padding.Horizontal, Theme.S(36));
                b.Click += delegate { Go(id); };
                nav.Controls.Add(b);
                tabs[id] = b;
                y += Theme.S(40);
            }

            timer.Interval = 2000;
            timer.Tick += delegate { Refresh_(); };
            timer.Start();
        }

        // Light or dark, whatever Windows is set to. For pictures, and for when Windows' own setting changes.
        internal void UseTheme(bool dark)
        {
            Theme.Apply(dark);
            BackColor = Theme.Back;
            ForeColor = Theme.Text;
            foreach (Button b in tabs.Values) b.FlatAppearance.MouseOverBackColor = Theme.Hover;
            if (IsHandleCreated) Theme.DarkTitle(this);
            if (current.Length > 0) Go(current);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != 0x001A) return; // a Windows setting changed: perhaps light or dark
            bool was = Theme.Dark;
            Theme.Load();
            if (Theme.Dark != was) Later(delegate { UseTheme(Theme.Dark); });
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.DarkTitle(this); }

        protected override void OnFormClosed(FormClosedEventArgs e) { timer.Stop(); timer.Dispose(); generation++; base.OnFormClosed(e); }

        protected override bool ProcessCmdKey(ref Message msg, Keys keys)
        {
            if (keys == Keys.F5) { Go(current); return true; }
            if (keys == Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref msg, keys);
        }

        void Refresh_()
        {
            if (WindowState == FormWindowState.Minimized || !Visible) return;
            View v = monitor.Look();
            if (current == "now" && Signature(v) != signature) { Go("now"); return; }
            if (live != null) live(v);
        }

        static string Signature(View v) { return v.OnBattery + "|" + (v.Wakes.Count > 0 ? v.Wakes[0].Start.Ticks : 0) + "|" + v.Suspects.Count + "|" + v.SaverOn + "|" + v.Minutes.Count / 5 + "|" + v.HasGpu; }

        // ---------- pages ----------
        public void Go(string id)
        {
            generation++;
            int keep = page != null && id == current ? -page.AutoScrollPosition.Y : 0;
            current = id;
            live = null;
            foreach (KeyValuePair<string, Button> t in tabs)
            {
                bool on = t.Key == id;
                t.Value.BackColor = on ? Theme.Hover : Theme.Back;
                t.Value.ForeColor = Theme.Text;
                t.Value.Font = on ? Theme.Bold : Theme.Body;
            }
            Stack p = new Stack();
            p.BackColor = Theme.Back;
            p.Dock = DockStyle.Fill;
            p.AutoScroll = true;
            p.Gap = Theme.S(10);
            p.Padding = new Padding(Theme.S(14), Theme.S(18), Theme.S(22), Theme.S(22));
            p.SuspendLayout();
            View v = monitor.Look();
            if (id == "now") Now(p, v);
            else if (id == "wakes") Wakes(p, v);
            else if (id == "checkup") CheckupPage(p, v);
            else if (id == "saver") SaverPage(p, v);
            else if (id == "keyboard") KeyboardPage(p);
            else SettingsPage(p, v);
            p.ResumeLayout(false);
            Stack old = page;
            page = p;
            host.Controls.Add(p);
            p.BringToFront();
            FixScroll(p);
            p.Resize += delegate { FixScroll(p); };
            if (keep > 0) p.AutoScrollPosition = new Point(0, keep);
            if (old != null) { host.Controls.Remove(old); old.Dispose(); }
        }

        void FixScroll(Stack p)
        {
            p.AutoScrollMinSize = new Size(0, p.HeightFor(p.ClientSize.Width));
            p.PerformLayout();
        }

        void Changed() { if (page != null) FixScroll(page); }

        static TextBlock Say(string text) { return new TextBlock(text, Theme.Body, Theme.Text); }
        static TextBlock Quiet(string text) { return new TextBlock(text, Theme.Small, Theme.Muted); }
        static TextBlock Head(string text) { return new TextBlock(text, Theme.Heading, Theme.Text); }
        static TextBlock Big(string text) { return new TextBlock(text, Theme.Title, Theme.Text); }

        static Row Buttons(params Control[] list)
        {
            Row r = new Row();
            r.Controls.AddRange(list);
            return r;
        }

        // ---------- Now ----------
        static string Headline(View v)
        {
            if (!v.HasGpu) return "No NVIDIA GPU found";
            return v.CardHeld ? "The GPU is asleep, but its card still has power" : v.Power == GpuPower.Asleep ? "The NVIDIA GPU is asleep" : v.Power == GpuPower.Awake ? "The NVIDIA GPU is awake" : "Windows isn't saying whether the GPU is awake";
        }

        static string SubHeadline(View v)
        {
            List<string> bits = new List<string>();
            if (v.CardHeld) bits.Add(Checkup.HeldAdvice);
            if (v.Power == GpuPower.Awake)
            {
                bool screen = false;
                foreach (ScreenInfo s in v.Screens) if (s.OnNvidia) screen = true;
                string why = screen ? "it's driving a screen" : v.Holders.Count > 0 ? "in use by " + string.Join(", ", v.Holders.ToArray()) : "no app shows as using it";
                bits.Add("For " + Fmt.Dur((DateTime.Now - v.AwakeSince).TotalSeconds) + ": " + why + ".");
            }
            if (v.Pct >= 0)
            {
                string b = v.OnBattery ? "On battery, " + v.Pct + "%" : "Plugged in, " + v.Pct + "%";
                if (v.OnBattery && !double.IsNaN(v.Watts)) b += ", using " + Fmt.Watts(v.Watts);
                if (!double.IsNaN(v.HoursLeft)) b += ", about " + Fmt.Dur(v.HoursLeft * 3600) + " left at this rate";
                bits.Add(b + ".");
            }
            return string.Join(" ", bits.ToArray());
        }

        void Now(Stack p, View v)
        {
            signature = Signature(v);
            TextBlock head = p.Put(Big(Headline(v))), sub = p.Put(Say(SubHeadline(v)));
            live = delegate(View n)
            {
                string h = Headline(n), s = SubHeadline(n);
                if (head.Text != h) head.Text = h;
                if (sub.Text != s) { sub.Text = s; Changed(); }
            };

            Usage u = v.OnBattery && v.SinceUnplugged.Seconds >= 300 ? v.SinceUnplugged : v.Today.Seconds >= 300 ? v.Today : v.Days.Count > 0 ? v.Days[0] : null;
            if (u == null)
            {
                Card c = new Card();
                c.Put(Head("Nothing to show yet"));
                c.Put(Say("Unplug and use the laptop as normal for half an hour or so. This page then shows how often the GPU wakes, what that costs, and how long a full charge would last."));
                p.Put(c);
            }
            else
            {
                string when = u == v.SinceUnplugged ? "since you unplugged at " + u.From.ToString("HH:mm", Fmt.Inv) : u.From.Date == DateTime.Now.Date ? "on battery today" : "on battery on " + u.From.ToString("d MMM", Fmt.Inv);
                Columns tiles = new Columns();
                tiles.Controls.Add(new Tile(u.Wakes.ToString(Fmt.Inv), u.Wakes == 1 ? "GPU wake " + when : "GPU wakes " + when, u.Wakes == 0 ? Theme.Good : Theme.Text));
                string cost = double.IsNaN(v.CostPerWake) || double.IsNaN(v.FullWh) ? "?" : (100 * u.Wakes * v.CostPerWake / v.FullWh).ToString("0.0", Fmt.Inv) + "%";
                tiles.Controls.Add(new Tile(cost, cost == "?" ? "of a full charge spent on wakes (needs a few more wakes to measure)" : "of a full charge spent on those wakes", Theme.Text));
                tiles.Controls.Add(new Tile(Fmt.Watts(u.AvgWatts), "average draw " + when, Theme.Text));
                double hours = v.HoursFromFull(u.AvgWatts);
                tiles.Controls.Add(new Tile(double.IsNaN(hours) ? "?" : Fmt.Dur(hours * 3600), "from a full charge at that average", Theme.Text));
                p.Put(tiles);
            }

            if (v.Spell.Count >= 3)
            {
                Card c = new Card();
                c.Put(Head(SpellTitle(v)));
                TextBlock how = c.Put(Say(BatteryGraph.Summary(v.Spell)));
                BatteryGraph graph = c.Put(new BatteryGraph(v.Spell, v.Cost));
                c.Put(Quiet("Point at the graph for the figures at any minute. Red marks: the GPU was awake." + (graph.PeaksCut ? " The highest peaks go off the top." : "")));
                p.Put(c);
                Action<View> before = live;
                int shownMinutes = v.Spell.Count;
                live = delegate(View now)
                {
                    before(now);
                    if (now.Spell.Count <= shownMinutes) return; // once a minute
                    shownMinutes = now.Spell.Count;
                    graph.Show(now.Spell, now.Cost);
                    how.Text = BatteryGraph.Summary(now.Spell);
                };
            }

            if (v.Spell.Count >= 3)
            {
                Card c = new Card();
                c.Put(Head("What used power above the base"));
                TextBlock said = c.Put(Say(CostSentence(v)));
                CostBars bars = c.Put(new CostBars(v.Cost == null ? new List<Cause>() : v.Cost.Causes));
                c.Put(Quiet("Worked out from how hard each program worked and what a busy processor costs on this laptop, so it's a good estimate rather than a measurement."));
                p.Put(c);
                Action<View> before = live;
                Breakdown shownCost = v.Cost;
                live = delegate(View now)
                {
                    before(now);
                    if (now.Cost == shownCost) return;
                    shownCost = now.Cost;
                    said.Text = CostSentence(now);
                    bars.Show(now.Cost == null ? new List<Cause>() : now.Cost.Causes);
                    Changed();
                };
            }

            if (v.Minutes.Count > 0)
            {
                Card c = new Card();
                c.Put(Head("Last 24 hours"));
                c.Put(new Timeline(v.Minutes, DateTime.Now));
                c.Put(Quiet("Green: BladeBattery was watching. Red: the GPU was awake on battery. Amber: awake while plugged in. Blue line: on battery."));
                p.Put(c);
            }

            Card w = new Card();
            w.Put(Head("What's waking it"));
            int shown = 0;
            foreach (Suspect s in v.Suspects)
            {
                if (s.Expected || shown == 3) continue;
                w.Put(Say(s.Label + ". " + s.Sentence + (s.Level == Confidence.Possible ? " (Not certain yet.)" : "")));
                shown++;
            }
            if (shown == 0) w.Put(Say(v.Wakes.Count == 0 ? "No wakes recorded yet." : "Nothing stands out yet. It takes at least three wakes with the same cause to name one."));
            w.Put(Buttons(new FlatButton("See every wake", false, delegate { Go("wakes"); }), new FlatButton("Run the check-up", true, delegate { Go("checkup"); })));
            p.Put(w);

            if (v.Days.Count > 1)
            {
                Card d = new Card();
                d.Put(Head("Battery use by day"));
                d.Put(Cells(Theme.Small, Theme.Muted, "Day", "On battery", "Average draw", "From full", "GPU wakes an hour"));
                for (int i = 0; i < v.Days.Count && i < 10; i++)
                {
                    Usage day = v.Days[i];
                    if (day.Seconds < 600) continue;
                    double h = v.HoursFromFull(day.AvgWatts);
                    d.Put(Cells(Theme.Body, Theme.Text, day.From.ToString("ddd d MMM", Fmt.Inv), Fmt.Dur(day.Seconds), Fmt.Watts(day.AvgWatts), double.IsNaN(h) ? "?" : Fmt.Dur(h * 3600), Fmt.N(day.WakesPerHour, "0.0")));
                }
                p.Put(d);
            }
            if (v.SleepText != null) p.Put(Quiet(v.SleepText));
        }

        static string CostSentence(View v)
        {
            if (v.Cost == null) return "This needs about " + Costs.Enough + " minutes on battery first.";
            return ((v.Cost.From - v.Spell[0].T).TotalMinutes > 5 ? "From " + v.Cost.From.ToString("HH:mm", Fmt.Inv) + ", when this began to be recorded. " : "") + v.Cost.Sentence;
        }

        static string SpellTitle(View v)
        {
            DateTime from = v.Spell[0].T, to = v.Spell[v.Spell.Count - 1].T;
            string f = from.ToString(from.Date == DateTime.Now.Date ? "HH:mm" : "ddd HH:mm", Fmt.Inv);
            return v.OnBattery ? "Since you unplugged at " + f : "Last time on battery: " + f + " to " + to.ToString(to.Date == from.Date ? "HH:mm" : "ddd HH:mm", Fmt.Inv);
        }

        static Columns Cells(Font font, Color colour, params string[] text)
        {
            Columns c = new Columns();
            foreach (string t in text) c.Controls.Add(new TextBlock(t, font, colour));
            return c;
        }

        // ---------- What wakes it ----------
        void Wakes(Stack p, View v)
        {
            p.Put(Big("What wakes the GPU"));
            p.Put(Say("Windows doesn't record what woke the GPU, so BladeBattery counts. It notes what happened just before each wake, and how often the same thing happens without one. That's good evidence, not proof: it can miss a program that starts and finishes within a second, and name another that ran at the same moment."));
            int n = 0;
            foreach (Suspect s in v.Suspects)
            {
                if (s.Expected) continue;
                p.Put(SuspectCard(s));
                n++;
            }
            if (n == 0)
            {
                Card c = new Card();
                c.Put(Head("No clear cause yet"));
                c.Put(Say(v.Wakes.Count < 3 ? "There haven't been enough wakes to compare. Leave BladeBattery running and look again later." : "The wakes so far don't share a cause. That often means something inside Windows or the driver. The check-up covers the usual ones."));
                c.Put(Buttons(new FlatButton("Run the check-up", true, delegate { Go("checkup"); })));
                p.Put(c);
            }

            Card r = new Card();
            r.Put(Head("Recent wakes"));
            if (v.Wakes.Count == 0) r.Put(Say("None yet."));
            for (int i = 0; i < v.Wakes.Count && i < 20; i++)
            {
                Wake w = v.Wakes[i];
                string top = w.Start.ToString("ddd HH:mm:ss", Fmt.Inv) + "  " + (w.OnBattery ? "on battery" : "plugged in") + ", awake " + Fmt.Dur(Math.Max(1, w.AwakeSeconds)) +
                             (double.IsNaN(w.ExtraWh) ? "" : ", cost " + w.ExtraWh.ToString("0.00", Fmt.Inv) + " Wh");
                List<string> why = new List<string>();
                if (w.Before.Count > 0) why.Add("Just before: " + Some(w.Before, 5) + ".");
                if (w.Holders.Count > 0) why.Add("Using the GPU: " + Some(w.Holders, 5) + ".");
                if (w.Active.Count > 0) why.Add("Busy at the time: " + Some(w.Active, 4) + ".");
                Stack item = new Stack();
                item.Gap = Theme.S(1);
                item.Padding = new Padding(0, Theme.S(4), 0, Theme.S(2));
                item.Put(new TextBlock(top, Theme.Bold, Theme.Text));
                item.Put(Quiet(why.Count > 0 ? string.Join(" ", why.ToArray()) : "Nothing seen starting or changing just before."));
                r.Put(item);
            }
            p.Put(r);
        }

        static string Some(List<string> list, int max)
        {
            string s = string.Join(", ", list.GetRange(0, Math.Min(max, list.Count)).ToArray());
            return list.Count > max ? s + " and " + (list.Count - max) + " more" : s;
        }

        Control SuspectCard(Suspect s)
        {
            Card c = new Card();
            c.Edge = s.Level == Confidence.Likely ? Theme.Bad : Theme.Warn;
            c.Put(Head(s.Label));
            c.Put(new TextBlock(s.Level == Confidence.Likely ? "Likely cause" : "Possible cause, not certain yet", Theme.Bold, s.Level == Confidence.Likely ? Theme.Bad : Theme.Warn));
            c.Put(Say(s.Sentence + " A random moment is followed by a wake " + (100 * s.Chance).ToString("0", Fmt.Inv) + "% of the time."));
            if (s.MaybeEffect) c.Put(Quiet("It shows up in the same instant as the wake, so the wake may be what starts it, not the other way round."));
            if (s.Company != null) c.Put(Quiet(s.Company));
            Stack more = new Stack();
            c.Put(more);
            Row row = new Row();
            if (s.Kind == "dev") row.Controls.Add(new FlatButton("Check HDMI sound", true, delegate { Go("checkup"); }));
            string app = s.App, path = app == null ? null : monitor.PathOf(app);
            if (path != null && path.IndexOf("\\Windows\\", StringComparison.OrdinalIgnoreCase) < 0)
            {
                Change done = Undo.Find("graphics", path);
                if (done != null) row.Controls.Add(new FlatButton("Undo the built-in graphics choice", false, Job(delegate { return Undo.One(done); }, "wakes")));
                else if (!GraphicsChoice.IsPowerSaving(path))
                {
                    more.Put(Quiet("Windows can be told to give this app the built-in graphics. It works for apps that use the NVIDIA GPU to draw. It may not stop one that only looks for graphics cards as it starts. The app needs restarting afterwards."));
                    row.Controls.Add(new FlatButton("Use the built-in graphics for it", true, Job(delegate { GraphicsChoice.SetPowerSaving(path, s.Label); return null; }, "wakes")));
                }
            }
            row.Controls.Add(new FlatButton("Start its count again", false, delegate { monitor.Forget(s.Key); Go("wakes"); }));
            c.Put(row);
            if (s.Kind == "app") FindTasks(more, path == null ? s.App : Path.GetFileNameWithoutExtension(path), path);
            return c;
        }

        // Updaters usually come back through a scheduled task. Reading them all takes a second or so, so it's done in the background.
        void FindTasks(Stack into, string exeName, string path)
        {
            int mine = generation;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<TaskInfo> tasks = FindTask(exeName, path);
                if (tasks.Count == 0) return;
                Later(delegate
                {
                    if (mine != generation) return;
                    foreach (TaskInfo t in tasks)
                    {
                        TaskInfo task = t;
                        Change c = Undo.Find("task", t.Path);
                        if (t.Enabled)
                        {
                            into.Put(Say("A scheduled task called '" + t.Name + "' starts it" + (t.Every == null ? "" : " " + t.Every) + ". If that's an updater, turning it off means the app updates only when you open it, so open it now and then."));
                            into.Put(Buttons(new FlatButton("Turn off that task", true, Job(delegate { Tasks.TurnOff(task); return null; }, "wakes"))));
                        }
                        else if (c != null)
                        {
                            into.Put(Say("The scheduled task '" + t.Name + "' that started it is turned off."));
                            into.Put(Buttons(new FlatButton("Turn it back on", false, Job(delegate { return Undo.One(c); }, "wakes"))));
                        }
                    }
                    Changed();
                });
            });
        }

        void Later(Action a)
        {
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); }
            catch (InvalidOperationException) { } // the window closed in the meantime
        }

        // Runs something off the window's thread, then says what went wrong or shows the page again.
        EventHandler Job(Func<string> work, string then)
        {
            return delegate(object sender, EventArgs e)
            {
                Control b = sender as Control;
                if (b != null) b.Enabled = false;
                int mine = generation;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    string message;
                    try { message = work(); }
                    catch (UnauthorizedAccessException) { message = "Windows wouldn't allow that without admin rights. Nothing was changed."; }
                    catch (Exception ex) { message = "That didn't work: " + ex.Message; Log.Write(ex.ToString()); }
                    Later(delegate
                    {
                        if (message != null && message.StartsWith("page:")) { Go("wakes"); return; }
                        if (message != null) MessageBox.Show(this, message, About.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                        if (mine == generation) Go(then);
                    });
                });
            };
        }

        // ---------- Check-up ----------
        void CheckupPage(Stack p, View v)
        {
            p.Put(Big("Check-up"));
            TextBlock summary = p.Put(Say("Checking..."));
            int mine = generation;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<Finding> found = null;
                string error = null;
                try { found = Checks(); }
                catch (Exception ex) { error = ex.Message; Log.Write("Check-up: " + ex); }
                Later(delegate
                {
                    if (mine != generation) return;
                    if (found == null) { summary.Text = "The check-up couldn't finish: " + error; Changed(); return; }
                    int fix = 0;
                    foreach (Finding f in found) if (f.Level == Level.Fix) fix++;
                    summary.Text = (fix == 0 ? "Nothing to fix." : Fmt.Count(fix, "thing", "things") + " worth changing.") + " Nothing changes unless you press a button, and everything can be undone.";
                    p.SuspendLayout();
                    foreach (Finding f in found) p.Put(FindingCard(f));
                    p.Put(Buttons(new FlatButton("Check again", false, delegate { Go("checkup"); })));
                    p.ResumeLayout(false);
                    Changed();
                });
            });
        }

        Control FindingCard(Finding f)
        {
            Card c = new Card();
            Color colour = f.Level == Level.Fix ? Theme.Warn : f.Level == Level.Good ? Theme.Good : Theme.Accent;
            c.Edge = colour;
            c.Put(Head(f.Title));
            c.Put(new TextBlock(f.Level == Level.Fix ? "Worth changing" : f.Level == Level.Good ? "Good" : "For information", Theme.Bold, colour));
            c.Put(Say(f.Detail));
            if (f.Evidence != null) c.Put(Quiet(f.Evidence));
            if (f.Action != null)
            {
                EventHandler run = Job(f.Action, "checkup");
                c.Put(Buttons(new FlatButton(f.ActionText, true, delegate(object s, EventArgs e)
                {
                    if (f.Confirm == null || MessageBox.Show(this, f.Confirm, f.Title, MessageBoxButtons.OKCancel, MessageBoxIcon.Information) == DialogResult.OK) run(s, e);
                })));
            }
            if (f.Undo != null) c.Put(Buttons(new FlatButton(f.UndoText, false, Job(f.Undo, "checkup"))));
            return c;
        }

        // ---------- Battery saver ----------
        Control Number(string label, string key, int fallback, int low, int high, string unit, Action after)
        {
            Row r = new Row();
            Label l = new Label();
            l.Text = label;
            l.Font = Theme.Body;
            l.ForeColor = Theme.Text;
            l.AutoSize = false;
            l.TextAlign = ContentAlignment.MiddleLeft;
            NumericUpDown n = new NumericUpDown();
            n.Font = Theme.Body;
            n.Minimum = low;
            n.Maximum = high;
            n.Value = settings.Number(key, fallback, low, high);
            n.Width = Theme.S(64);
            n.BackColor = Theme.Card;
            n.ForeColor = Theme.Text;
            n.AccessibleName = label;
            n.ValueChanged += delegate { settings.Set(key, (int)n.Value); after(); };
            l.Size = new Size(Theme.S(290), n.Height);
            Label un = new Label();
            un.Text = unit;
            un.Font = Theme.Body;
            un.ForeColor = Theme.Muted;
            un.AutoSize = false;
            un.TextAlign = ContentAlignment.MiddleLeft;
            un.Size = new Size(Theme.S(220), n.Height);
            r.Controls.AddRange(new Control[] { l, n, un });
            return r;
        }

        void SaverPage(Stack p, View v)
        {
            p.Put(Big("Battery saver"));
            p.Put(Say("Changes battery settings only. Plugged in, the laptop runs as normal. It works by switching Windows to its own copy of your power plan, and removes the copy when you turn it off."));
            Card c = new Card();
            c.Edge = v.SaverOn ? Theme.Good : Theme.Line;
            c.Put(Head(v.SaverOn ? "On" + (v.OnBattery ? "" : ", waiting for battery") : "Off"));
            c.Put(Buttons(new FlatButton(v.SaverOn ? "Turn off" : "Turn on", !v.SaverOn, Job(delegate
            {
                monitor.Saver.Switch(!v.SaverOn);
                monitor.Resync();
                for (int i = 0; i < 20 && monitor.Look().SaverOn == v.SaverOn; i++) Thread.Sleep(150);
                return monitor.Look().SaverOn == v.SaverOn ? "Windows didn't accept the change. Details are in the log (Settings, Open the data folder)." : null;
            }, "saver"))));
            p.Put(c);

            Action apply = delegate { monitor.Resync(); };
            Card o = new Card();
            o.Gap = Theme.S(10);
            o.Put(Head("What it changes on battery"));
            o.Put(new Option("Turn CPU boost off", "The biggest saving in busy moments, and the one you'll notice. The processor stays at its base speed.", settings.On("saver.cpu_boost_off", true), delegate(bool on) { settings.Set("saver.cpu_boost_off", on); apply(); }));
            o.Put(Number("Screen brightness", "saver.screen_brightness", 40, 0, 100, "%  (0 leaves it alone)", apply));
            o.Put(Number("Turn the screen off after", "saver.screen_off_minutes", 5, 0, 600, "minutes  (0 leaves it alone)", apply));
            o.Put(Number("Sleep after", "saver.sleep_minutes", 15, 0, 600, "minutes  (0 leaves it alone)", apply));
            o.Put(new Option("Save power on Wi-Fi", "Can slow Wi-Fi slightly.", settings.On("saver.wifi", true), delegate(bool on) { settings.Set("saver.wifi", on); apply(); }));
            string es = v.EnergySaver ? "It's on now." : v.OnBattery && v.SaverOn && settings.On("saver.energy_saver", true) ? "It's off now. Windows doesn't always act on this. If it stays off, use the Energy saver button in Quick Settings (Win+A)." : "It's off now.";
            o.Put(new Option("Ask Windows to use its own Energy Saver", "Holds back background work and updates. " + es, settings.On("saver.energy_saver", true), delegate(bool on) { settings.Set("saver.energy_saver", on); apply(); }));
            p.Put(o);

            if (v.HasGpu && v.HasOtherGpu) p.Put(GpuCard());

            Card h = new Card();
            string held = monitor.Updates.Holding;
            h.Put(new Option("Hold app updates until I plug in", "Works whether or not the saver is on. Only apps' own updaters: not Windows, and never security software." + (held.Length > 0 ? " Held now: " + held + "." : ""), settings.On("updates.hold", false), delegate(bool on)
            {
                Job(delegate { return Checkup.Hold(settings, monitor, on); }, "saver")(null, EventArgs.Empty);
            }));
            p.Put(h);

            if (v.Rates.Count > 1)
            {
                Card r = new Card();
                r.Put(new Option("Lower the screen's refresh rate on battery", "Works whether or not the saver is on. " + ScreenRate.Pick(v.Rates, settings.Number("refresh.battery", 0, 0, 1000), true) + " Hz on battery, " +
                    ScreenRate.Pick(v.Rates, settings.Number("refresh.mains", 0, 0, 1000), false) + " Hz plugged in.", settings.On("refresh.enabled", false), delegate(bool on)
                    {
                        string m = ScreenRate.Choose(settings, on, monitor.Gpu);
                        if (on) apply();
                        if (m != null) MessageBox.Show(this, m, About.Name);
                    }));
                p.Put(r);
            }
        }

        Card GpuCard()
        {
            Card c = new Card();
            c.Gap = Theme.S(8);
            c.Put(Head("Keep apps off the NVIDIA GPU on battery"));
            if (!Block.Installed)
            {
                c.Put(Say("Apps that try to open it are told it isn't supported, so they use the built-in graphics and the GPU stays asleep. You choose which apps are allowed. Plugged in, nothing changes."));
                c.Put(Quiet("New, and tested on one laptop. A few apps may show an error instead of using the built-in graphics. Some wakes still get through: OpenCL, and programs that ask Windows for a list of video cards."));
                c.Put(Buttons(new FlatButton("Turn it on", true, Job(delegate
                {
                    int code;
                    settings.Set("gpu.block", true);
                    return Admin.Do("block-on", out code);
                }, "saver"))));
                c.Put(Quiet("Windows will ask for permission, to add a small helper. It only works while BladeBattery is running."));
                return c;
            }
            TextBlock status = Say(monitor.Guard.Status + ".");
            Action<View> before = live;
            live = delegate(View now) { if (before != null) before(now); string t = monitor.Guard.Status + "."; if (status.Text != t) { status.Text = t; Changed(); } };
            c.Put(new Option("On", "", settings.On("gpu.block", true), delegate(bool on) { settings.Set("gpu.block", on); monitor.Resync(); }));
            c.Put(status);
            if (Admin.BlockHelperIsOld) { c.Put(Quiet("This version has a newer helper than the one in use.")); c.Put(Buttons(new FlatButton("Update the helper", true, Job(delegate { int code; return Admin.Do("block-on", out code); }, "saver")))); }
            List<string> allowed = monitor.Guard.Allowed;
            c.Put(Say(allowed.Count == 0 ? "No apps are allowed yet. You'll be asked when you open a game." : "Allowed on battery:"));
            foreach (string a in allowed)
            {
                string path = a;
                Row r = Buttons(new FlatButton("Remove", false, delegate { monitor.Guard.Forget(path); Go("saver"); }));
                TextBlock name = Say(GpuGuard.NameOf(path));
                name.Size = new Size(Theme.S(300), name.HeightFor(Theme.S(300)));
                r.Controls.Add(name);
                c.Put(r);
            }
            c.Put(Buttons(new FlatButton("Allow an app", false, delegate
            {
                using (OpenFileDialog d = new OpenFileDialog())
                {
                    d.Title = "Choose the app's program file";
                    d.Filter = "Programs (*.exe)|*.exe";
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    string problem = monitor.Guard.Allow(d.FileName);
                    if (problem != null) MessageBox.Show(this, problem, About.Name);
                    Go("saver");
                }
            }), new FlatButton("Remove the helper", false, Job(delegate { int code; return Admin.Do("block-off", out code); }, "saver"))));
            return c;
        }

        // ---------- Keyboard ----------
        void KeyboardPage(Stack p)
        {
            p.Put(Big("Keyboard lights"));
            if (lights == null)
            {
                Card n = new Card();
                n.Put(Head("Not supported on this laptop yet"));
                n.Put(Say("This is a " + razer + ". BladeBattery's keyboard lighting has only been tested on the " + string.Join(", ", KeyLights.TestedNames) + ", so it sends nothing to yours. Everything else in BladeBattery should still work."));
                p.Put(n);
                return;
            }
            p.Put(Say("A small replacement for Synapse's lighting: it sets your colours and keeps them. Close Synapse first, or the two will fight over the keyboard."));
            Card c = new Card();
            c.Gap = Theme.S(10);
            bool on = settings.On("keyboard.enabled", false);
            TextBlock status = Quiet("Keyboard: " + lights.Status);
            c.Put(new Option("Let BladeBattery control the keyboard lights", "", on, delegate(bool yes)
            {
                settings.Set("keyboard.enabled", yes);
                if (yes) lights.Start(); else lights.Stop();
                Go("keyboard");
            }));
            c.Put(status);
            live = delegate { string t = "Keyboard: " + lights.Status; if (status.Text != t) { status.Text = t; Changed(); } };
            p.Put(c);
            if (!on) return;

            Action apply = delegate { lights.Apply(true); };
            Card o = new Card();
            o.Gap = Theme.S(10);
            o.Put(Head("Colours and brightness"));
            o.Put(Buttons(new FlatButton("Pick one colour for every key", false, delegate
            {
                using (ColorDialog d = new ColorDialog())
                {
                    d.FullOpen = true;
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    settings.Set("keys.all", "#" + d.Color.R.ToString("X2") + d.Color.G.ToString("X2") + d.Color.B.ToString("X2"));
                    settings.Reload();
                    apply();
                }
            }), new FlatButton("Set keys one by one", false, delegate { EditKeys(); })));
            o.Put(Quiet("\"One by one\" opens settings.ini. Under [keys], a line such as  W A S D = #00FF00  colours those keys. Save the file and it applies within a few seconds."));
            o.Put(Number("Brightness plugged in", "keyboard.brightness_mains", 100, 0, 100, "%", apply));
            o.Put(Number("Brightness on battery", "keyboard.brightness_battery", 30, 0, 100, "%", apply));
            o.Put(new Option("Keep the lights on while plugged in", "Otherwise the keyboard turns them off after a short rest.", settings.On("keyboard.keep_lit_on_mains", true), delegate(bool yes) { settings.Set("keyboard.keep_lit_on_mains", yes); apply(); }));
            p.Put(o);
        }

        void EditKeys()
        {
            if (settings.KeyColours.Count == 0) { Ini.SetValue(settings.FilePath, "keys", "all", "#FFFFFF"); settings.Reload(); }
            OpenFile("notepad.exe", "\"" + settings.FilePath + "\"");
        }

        void OpenFile(string exe, string argument)
        {
            try { using (Process.Start(exe, argument)) { } }
            catch (Exception ex) { MessageBox.Show(this, "Couldn't open that: " + ex.Message, About.Name); }
        }

        // ---------- Settings ----------
        void SettingsPage(Stack p, View v)
        {
            p.Put(Big("Settings"));
            Card c = new Card();
            c.Gap = Theme.S(10);
            string exe = Setup.InstalledExe;
            if (File.Exists(exe)) c.Put(new Option("Start with Windows", "Runs quietly in the tray. It needs to be running to notice wakes.", Startup.SelfOn(exe), delegate(bool on) { Startup.SetSelf(exe, on); }));
            else
            {
                c.Put(Say("BladeBattery is running without being installed, so it won't start with Windows."));
                c.Put(Buttons(new FlatButton("Install it", true, delegate { Setup.InstallFromApp(this); })));
            }
            c.Put(new Option("Tell me when it finds what's waking the GPU", "Once for each cause.", settings.On("notify.culprit", true), delegate(bool on) { settings.Set("notify.culprit", on); }));
            c.Put(new Option("Tell me when the GPU stays awake on battery", "After a minute awake, with the apps using it.", settings.On("notify.stuck", true), delegate(bool on) { settings.Set("notify.stuck", on); }));
            c.Put(new Option("Tell me if sleep used a lot of battery", "After an hour or more asleep, if it lost 5% or more.", settings.On("notify.sleep", true), delegate(bool on) { settings.Set("notify.sleep", on); }));
            c.Put(new Option("Tell me when an app uses a lot of power in the background", "On battery, after 10 minutes of hard work while you're using something else.", settings.On("notify.busy", true), delegate(bool on) { settings.Set("notify.busy", on); }));
            c.Put(new Option("Offer to close apps I'm not using", "On battery, once they've gone unused for an hour. Nothing closes unless you say so.", settings.On("notify.unused", true), delegate(bool on) { settings.Set("notify.unused", on); }));
            if (Block.Installed) c.Put(new Option("Ask when I open a game on battery", "Whether it may use the NVIDIA GPU, while apps are being kept off it.", settings.On("notify.gpu", true), delegate(bool on) { settings.Set("notify.gpu", on); }));
            string never = settings.Text("apps.never", "").Trim('|');
            if (never.Length > 0)
            {
                c.Put(Quiet("Never asks about: " + never.Replace("|", ", ") + "."));
                c.Put(Buttons(new FlatButton("Ask about them again", false, delegate { settings.Set("apps.never", ""); Go("settings"); })));
            }
            p.Put(c);

            Card m = new Card();
            m.Put(Head("Changes BladeBattery has made"));
            List<Change> changes = Journal.InPlace();
            foreach (Change x in changes)
            {
                Change change = x;
                m.Put(Say(x.Label + " (" + x.T.ToString("d MMM HH:mm", Fmt.Inv) + ")"));
                m.Put(Buttons(new FlatButton("Undo", false, Job(delegate { return Undo.One(change); }, "settings"))));
            }
            if (Admin.HdmiInstalled) m.Put(Say("NVIDIA HDMI sound is switched off on battery. Undo it on the Check-up page."));
            if (Block.Installed) m.Put(Say("A helper keeps apps off the NVIDIA GPU on battery. Remove it on the Battery saver page."));
            if (v.SaverOn) m.Put(Say("The battery saver is on. Turn it off on its own page."));
            if (settings.On("refresh.enabled", false)) m.Put(Say("The screen's refresh rate changes with the power source. Undo it on the Check-up page."));
            if (changes.Count == 0 && !Admin.HdmiInstalled && !Block.Installed && !v.SaverOn && !settings.On("refresh.enabled", false)) m.Put(Say("None at the moment."));
            p.Put(m);

            Card a = new Card();
            a.Put(Head(About.Name + " " + About.Version));
            a.Put(Say("Free and open source, under the MIT licence. It never goes online: no accounts, no telemetry, no update checks. Its logs stay in one folder on this laptop."));
            Row row = Buttons(new FlatButton("Open the data folder", false, delegate { Log.Flush(); OpenFile("explorer.exe", "\"" + Paths.Data + "\""); }),
                              new FlatButton("Copy a report for a bug", false, delegate { CopyReport(); }));
            if (File.Exists(exe)) row.Controls.Add(new FlatButton("Uninstall", false, delegate { Setup.UninstallFromApp(this); }));
            a.Put(row);
            a.Put(Quiet("The report lists your laptop model, graphics, the check-up results and the names of apps that woke the GPU. It leaves out your user name, computer name and folders. Read it before you post it."));
            p.Put(a);
        }

        void CopyReport()
        {
            try
            {
                Clipboard.SetText(Report.Build(monitor.Look(), settings, monitor));
                MessageBox.Show(this, "The report is on the clipboard. Paste it somewhere and read it through before you share it.", About.Name);
            }
            catch (Exception ex) { MessageBox.Show(this, "Couldn't make the report: " + ex.Message, About.Name); }
        }
    }
}
