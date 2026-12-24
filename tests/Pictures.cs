// Draws the pictures in the README, with made-up data:  bin\tests.exe --pictures docs\images
// The window is opened off the edge of the screen, so nothing flashes up.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace GpuSnooze
{
    class ExampleMonitor : Monitor
    {
        readonly View view;
        public ExampleMonitor(Settings s, View v) : base(s) { view = v; }
        public override View Look() { return view; }
    }

    static class Pictures
    {
        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);

        static Suspect S(string key, string label, int total, int hits, Confidence level)
        {
            Suspect s = new Suspect();
            s.Key = key; s.Label = label; s.Total = total; s.Hits = s.Clear = hits; s.Chance = 0.03; s.Level = level;
            return s;
        }

        static void AddWake(View v, DateTime t, double seconds, double cost, string before, string holders, string active)
        {
            Wake w = new Wake();
            w.Start = t; w.AwakeSeconds = seconds; w.OnBattery = true; w.ExtraWh = cost;
            if (before != null) w.Before.AddRange(before.Split(';'));
            if (holders != null) w.Holders.AddRange(holders.Split(';'));
            if (active != null) w.Active.AddRange(active.Split(';'));
            v.Wakes.Insert(0, w);
        }

        static View Example()
        {
            DateTime now = DateTime.Now;
            Random r = new Random(3);
            View v = new View();
            v.HasGpu = v.HasOtherGpu = v.OnBattery = true;
            v.GpuName = "NVIDIA GeForce RTX 3070 Laptop GPU";
            v.Power = GpuPower.Asleep;
            v.SaverOn = true;
            v.Pct = 71; v.Watts = 6.4; v.RemainWh = 41.5; v.FullWh = 58.4; v.DesignWh = 61.6; v.Chance = 0.03; v.RefreshNow = 60;
            v.Rates.AddRange(new int[] { 60, 165 });
            ScreenInfo panel = new ScreenInfo();
            panel.Kind = "internal"; panel.Internal = true;
            v.Screens.Add(panel);
            v.Suspects.Add(S("app:zoom", "Zoom", 6, 6, Confidence.Likely));
            v.Suspects.Add(S("dev:sound", "A sound device connected or disconnected", 5, 4, Confidence.Likely));
            v.Suspects.Add(S("front:teams", "Teams", 9, 3, Confidence.Possible));
            AddWake(v, now.AddMinutes(-160), 12, 0.11, "Zoom started", null, "Zoom;Windows Defender");
            AddWake(v, now.AddMinutes(-122), 4, 0.07, "A sound device connected or disconnected;A Bluetooth device connected or disconnected", null, "Windows Audio (Windows service)");
            AddWake(v, now.AddMinutes(-100), 12, 0.10, "Zoom started", null, "Zoom");
            AddWake(v, now.AddMinutes(-74), 3, 0.07, "You switched to Teams", "Teams", "Teams;Edge WebView");
            AddWake(v, now.AddMinutes(-40), 12, 0.12, "Zoom started", null, "Zoom");
            AddWake(v, now.AddMinutes(-18), 4, 0.07, "A sound device connected or disconnected", null, "Windows Audio (Windows service)");

            const double Quietest = 5.6, PerCore = 2.4;
            const int Unplugged = 200; // minutes ago
            List<Minute> minutes = new List<Minute>();
            Costs costs = new Costs();
            for (int i = 24 * 60 * 5; i > 0; i--)
            {
                DateTime t = now.AddMinutes(-i);
                double h = t.TimeOfDay.TotalHours;
                bool latest = i <= Unplugged, battery = latest || (i > 1440 && h > 13 && h < 17);
                if (!latest && (h < 8 || h > 23)) continue; // asleep overnight
                Minute m = new Minute();
                m.T = t; m.Battery = battery; m.Pct = latest ? 71 + i * 25 / Unplugged : 90; m.Watts = double.NaN;
                Wake wake = latest ? v.Wakes.Find(delegate(Wake w) { return Math.Abs((w.Start - t).TotalSeconds) < 1; }) : null;
                if (wake != null) { m.Wakes = 1; m.AwakeSeconds = wake.AwakeSeconds; }
                else if (!latest && r.Next(40) == 0) { m.Wakes = 1; m.AwakeSeconds = 4 + r.Next(12); }
                if (battery)
                {
                    // How many processor cores each app kept busy, and what that comes to.
                    bool call = latest && i <= 100 && i > 76;
                    double browsing = Math.Max(0, 0.22 + 0.2 * Math.Sin(i / 7.0) + 0.25 * (r.NextDouble() - 0.4));
                    Dictionary<string, double> cores = new Dictionary<string, double>();
                    cores["Google Chrome"] = 0.05 + browsing;
                    cores["Zoom"] = call ? 0.8 + 0.3 * r.NextDouble() : 0.03;
                    cores["Microsoft Defender"] = 0.01 + (r.Next(12) == 0 ? 0.3 : 0.03 * r.NextDouble());
                    cores["Windows and services"] = 0.2 + 0.06 * r.NextDouble();
                    double busy = -0.29;
                    foreach (double c in cores.Values) busy += c;
                    m.Watts = Quietest + PerCore * busy + 0.2 * r.NextDouble() + (m.Wakes > 0 ? 4 : 0) + 0.8 * (i / 1440);
                    if (latest) costs.Add(m, cores);
                }
                minutes.Add(m);
            }
            Monitor.Summarise(v, minutes, null, double.NaN, now);
            v.Cost = costs.Since(v.Spell[0].T, PerCore);
            return v;
        }

        static Finding F(Level level, string title, string detail, string evidence, string action)
        {
            Finding f = new Finding();
            f.Id = title; f.Level = level; f.Title = title; f.Detail = detail; f.Evidence = evidence;
            if (action != null) { f.ActionText = action; f.Action = delegate { return null; }; }
            return f;
        }

        // The wording is the real check-up's; only the results are made up.
        static List<Finding> Findings()
        {
            List<Finding> l = new List<Finding>();
            l.Add(F(Level.Fix, "Zoom is waking the GPU", "Started 6 times; the GPU woke every time. A random moment is followed by a wake 3% of the time.", "Measured on this laptop in the last week.", "See what to do"));
            l.Add(F(Level.Fix, "NVIDIA HDMI sound can wake the GPU", "Windows opens every sound device when any of them changes, such as Bluetooth headphones connecting. Opening NVIDIA's HDMI sound device powers up the whole GPU. This turns that device off on battery and back on when you plug in. You'd lose sound to a monitor or TV on the NVIDIA port while on battery, but not the picture.", "Measured: opening it woke the GPU 3 times out of 3. The laptop's own sound chip, 0 out of 3.", "Turn it off on battery"));
            l.Add(F(Level.Fix, "Steam starts with Windows", "Its built-in browser can hold the NVIDIA GPU awake the whole time it's open. This stops it starting by itself. You can still open it whenever you like.", "Measured: Steam and Epic running in the background kept the GPU awake at about 11 W.", "Stop it starting"));
            l.Add(F(Level.Good, "Your screen runs on the built-in graphics", "The NVIDIA GPU is free to sleep.", null, null));
            l.Add(F(Level.Good, "The NVIDIA App isn't running", "Its background service is a common cause of regular wakes.", null, null));
            return l;
        }

        static void Save(Form f, string path)
        {
            using (Bitmap b = new Bitmap(f.Width, f.Height))
            {
                using (Graphics g = Graphics.FromImage(b)) { IntPtr dc = g.GetHdc(); PrintWindow(f.Handle, dc, 2); g.ReleaseHdc(dc); }
                int edge = SystemInformation.FrameBorderSize.Width + 4; // the invisible resize border
                using (Bitmap c = b.Clone(new Rectangle(edge, 0, b.Width - 2 * edge, b.Height - edge), b.PixelFormat)) c.Save(path, ImageFormat.Png);
            }
            Console.WriteLine(path);
        }

        static void Settle(int ms)
        {
            DateTime end = DateTime.Now.AddMilliseconds(ms);
            while (DateTime.Now < end) { Application.DoEvents(); System.Threading.Thread.Sleep(15); }
        }

        internal static OfferedApp App(string label, double cores, double watts, double hours, bool keep)
        {
            OfferedApp a = new OfferedApp();
            a.Label = label; a.Key = label.ToLowerInvariant(); a.Cores = cores; a.Watts = watts; a.UnusedFor = hours * 3600; a.Protected = keep;
            return a;
        }

        static void Popups(string dir, bool dark)
        {
            Theme.Apply(dark);
            Offer busy = new Offer(), kept = new Offer(), unused = new Offer(), one = new Offer();
            foreach (Offer o in new Offer[] { busy, kept, unused, one }) { o.DrawNow = 8.8; o.RemainWh = 41.5; }
            busy.Busy = busy.MoreThanUsual = kept.Busy = true;
            busy.Apps.Add(App("Microsoft Edge", 0.26, 0.5, 2, false));
            kept.Apps.Add(App("iCloud for Windows", 0.31, double.NaN, 5, true));
            unused.Apps.Add(App("Logi Options+", 0.06, 0.12, 3, false));
            unused.Apps.Add(App("Zoom", 0.043, 0.09, 1.4, false));
            unused.Apps.Add(App("ChatGPT Classic", 0.035, 0.07, 20, false));
            unused.Apps.Add(App("WhatsApp", 0.02, 0.04, 2, false));
            one.Apps.Add(App("Spotify", 0.12, 0.24, 1.2, false));
            Dictionary<string, Outcome> r = new Dictionary<string, Outcome>();
            r["zoom"] = r["whatsapp"] = Outcome.Closed; r["logi options+"] = Outcome.StillRunning; r["chatgpt classic"] = Outcome.Asking;
            string end = dark ? "-dark.png" : ".png";
            foreach (KeyValuePair<string, Offer> kv in new Dictionary<string, Offer> { { "popup-busy", busy }, { "popup-kept", kept }, { "popup-unused", unused }, { "popup-one", one } })
                using (Popup p = new Popup(kv.Value)) Snap(p, Path.Combine(dir, kv.Key + end), null);
            using (Popup p = new Popup(unused)) Snap(p, Path.Combine(dir, "popup-done" + end), delegate { p.Done(r); });
            using (ChromePopup p = new ChromePopup(true, delegate { return null; })) Snap(p, Path.Combine(dir, "popup-chrome" + end), null);
            using (ChromePopup p = new ChromePopup(true, delegate { return null; })) Snap(p, Path.Combine(dir, "popup-chrome-done" + end), delegate { p.Done(true, null); });
            GpuUser game = new GpuUser();
            game.Label = "Age of Empires II";
            using (GpuPopup p = new GpuPopup(game, delegate { return null; }, delegate { })) Snap(p, Path.Combine(dir, "popup-gpu" + end), null);
        }

        static void Snap(Form p, string path, Action after)
        {
            p.Location = new Point(-6000, 0);
            p.Show();
            if (after != null) { after(); p.Location = new Point(-6000, 0); }
            Settle(200);
            using (Bitmap b = new Bitmap(p.Width, p.Height))
            {
                p.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); // each control draws itself, so nothing is missed off screen
                b.Save(path, ImageFormat.Png);
            }
            Console.WriteLine(path);
        }

        public static int Make(string dir)
        {
            string data = Path.Combine(Path.GetTempPath(), "GpuSnooze-pictures-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Paths.Data = data;
            Directory.CreateDirectory(dir);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                Settings s = new Settings(Paths.Settings);
                View v = Example();
                foreach (bool dark in new bool[] { false, true }) Popups(dir, dark);
                foreach (bool dark in new bool[] { false, true })
                {
                    ExampleMonitor monitor = new ExampleMonitor(s, v);
                    monitor.Guard.Status = "Keeping apps off it"; // shown only where the block is installed
                    using (MainForm f = new MainForm(s, monitor, null, "Razer Blade 16"))
                    {
                        f.UseTheme(dark);
                        f.StartPosition = FormStartPosition.Manual;
                        f.ShowInTaskbar = false;
                        f.Location = new Point(-6000, 0);
                        f.Checks = Findings;
                        f.FindTask = delegate(string app, string path)
                        {
                            List<TaskInfo> l = new List<TaskInfo>();
                            if (app != "zoom") return l;
                            TaskInfo t = new TaskInfo();
                            t.Path = "\\Example"; t.Name = "ZoomUpdateTaskUser"; t.Every = "every hour"; t.Enabled = true;
                            l.Add(t);
                            return l;
                        };
                        f.Go("now");
                        f.Show();
                        Size usual = f.ClientSize;
                        foreach (string page in new string[] { "now", "wakes", "checkup", "saver", "keyboard", "settings" })
                        {
                            f.ClientSize = new Size(usual.Width, page == "now" ? Theme.S(822) : usual.Height); // tall enough for the graph and what used the power
                            f.Go(page);
                            Settle(500);
                            Save(f, Path.Combine(dir, page + (dark ? "-dark" : "") + ".png"));
                        }
                    }
                }
            }
            finally { Directory.Delete(data, true); }
            return 0;
        }
    }
}
