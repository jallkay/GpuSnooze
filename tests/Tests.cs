// A plain console test runner, so the project needs nothing but the compiler that comes with Windows.
// None of these tests change Windows settings. Files go in a temporary folder.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Xml;
using Microsoft.Win32;

namespace GpuSnooze
{
    static partial class Tests
    {
        static int checks, failures;
        static string test = "";

        static void Is(bool ok, string what)
        {
            checks++;
            if (ok) return;
            failures++;
            Console.WriteLine("  FAILED  " + test + ": " + what);
        }

        static void Same(object want, object got, string what) { Is(Equals(want, got), what + " (wanted <" + want + ">, got <" + got + ">)"); }

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--pictures") return Pictures.Make(args[1]);
            if (args.Length == 1 && (args[0] == "--closing" || args[0] == "--tasks"))
            {
                if (args[0] == "--tasks") HoldingForReal(); else ClosingForReal();
                Console.WriteLine(checks + " checks, " + failures + " failed.");
                return failures == 0 ? 0 : 1;
            }
            if (args.Length == 1 && args[0] == "--admin-install") // part of install-test.ps1
            {
                if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") { Console.WriteLine("Only on GitHub Actions."); return 1; }
                return Admin.PutInPlace("battery");
            }
            bool plans = Array.IndexOf(args, "--plans") >= 0; // also makes, changes and deletes two unused power plans
            string dir = Path.Combine(Path.GetTempPath(), "GpuSnooze-tests-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Paths.Data = dir;
            try
            {
                foreach (MethodInfo m in typeof(Tests).GetMethods(BindingFlags.NonPublic | BindingFlags.Static))
                {
                    if (!m.Name.StartsWith("Test_", StringComparison.Ordinal)) continue;
                    test = m.Name.Substring(5).Replace('_', ' ');
                    try { m.Invoke(null, null); }
                    catch (TargetInvocationException ex) { failures++; Console.WriteLine("  CRASHED " + test + ": " + ex.InnerException); }
                }
            }
            finally { Directory.Delete(dir, true); }
            if (plans) { test = "power plans"; PowerPlans(); }
            Console.WriteLine(checks + " checks, " + failures + " failed.");
            return failures == 0 ? 0 : 1;
        }

        // ---------- finding the culprit ----------
        static readonly DateTime T0 = new DateTime(2026, 1, 5, 9, 0, 0);

        // Plays made-up events through the analyst, two seconds at a time.
        class Scene
        {
            public readonly WakeAnalyst A = new WakeAnalyst();
            public readonly List<Wake> Done = new List<Wake>();
            public DateTime Now;
            public bool Battery = true;
            readonly Dictionary<DateTime, List<Signal>> signals = new Dictionary<DateTime, List<Signal>>();
            readonly List<DateTime[]> awake = new List<DateTime[]>();

            public Scene(DateTime start) { Now = start; A.Finished = delegate(Wake w) { Done.Add(w); }; }

            public void Event(string key, string label, DateTime t)
            {
                DateTime slot = Now.AddSeconds(2 * Math.Ceiling((t - Now).TotalSeconds / 2));
                List<Signal> s;
                if (!signals.TryGetValue(slot, out s)) { s = new List<Signal>(); signals[slot] = s; }
                s.Add(new Signal(key, label, t));
            }

            public void Wake(DateTime from, double seconds) { awake.Add(new DateTime[] { from, from.AddSeconds(seconds) }); }

            public void Run(DateTime until)
            {
                while (Now < until)
                {
                    bool on = false;
                    foreach (DateTime[] a in awake) if (Now >= a[0] && Now < a[1]) on = true;
                    List<Signal> s;
                    if (!signals.TryGetValue(Now, out s)) s = new List<Signal>();
                    A.Tick(Now, on, Battery, on ? 32 : 9, s, null);
                    Now = Now.AddSeconds(2);
                }
            }

            public Suspect Find(string key) { foreach (Suspect s in A.Suspects()) if (s.Key == key) return s; return null; }
        }

        static void Test_an_hourly_updater_is_named()
        {
            Scene s = new Scene(T0);
            for (int h = 0; h < 5; h++)
            {
                DateTime t = T0.AddMinutes(18 + 60 * h);
                s.Event("app:zoom", "Zoom", t);
                s.Wake(t.AddSeconds(2), 12);
            }
            s.Run(T0.AddHours(5));
            Suspect z = s.Find("app:zoom");
            Is(z != null, "found");
            if (z == null) return;
            Same(Confidence.Likely, z.Level, "level");
            Same(5, z.Total, "times started");
            Same(5, z.Hits, "times followed by a wake");
            Same("Started 5 times; the GPU woke every time.", z.Sentence, "sentence");
            Same("zoom", z.App, "app name");
            Same(5, s.Done.Count, "wakes");
        }

        static void Test_a_bystander_is_not_blamed()
        {
            // Something starts every minute. The GPU wakes every 20 minutes for its own reasons.
            Scene s = new Scene(T0);
            for (int m = 0; m < 240; m++) s.Event("app:sync", "Sync", T0.AddMinutes(m).AddSeconds(7));
            for (int m = 10; m < 240; m += 20) s.Wake(T0.AddMinutes(m).AddSeconds(10), 4);
            s.Run(T0.AddHours(4));
            Same(null, s.Find("app:sync"), "no verdict");
        }

        static void Test_one_coincidence_is_not_enough()
        {
            Scene s = new Scene(T0);
            s.Event("app:x", "X", T0.AddMinutes(30));
            s.Wake(T0.AddMinutes(30).AddSeconds(2), 4);
            s.Run(T0.AddHours(1));
            Same(null, s.Find("app:x"), "no verdict");
            Same(1, s.Done.Count, "still logged");
            Same("X started", s.Done[0].Before[0], "and shown as what came before");
        }

        static void Test_innocent_noise_with_random_wakes()
        {
            // 40 programs starting at random for 8 hours, 60 random wakes. Nobody should be called likely.
            Random r = new Random(7);
            Scene s = new Scene(T0);
            for (int i = 0; i < 600; i++) { int app = r.Next(40); s.Event("app:p" + app, "P" + app, T0.AddSeconds(60 + r.Next(28700))); }
            for (int i = 0; i < 60; i++) s.Wake(T0.AddSeconds(60 + r.Next(28700)), 2 + r.Next(6));
            s.Run(T0.AddHours(8));
            foreach (Suspect x in s.A.Suspects()) Is(x.Level != Confidence.Likely, x.Key + " wrongly blamed: " + x.Hits + " of " + x.Total);
        }

        static void Test_things_happening_while_awake_do_not_count()
        {
            Scene s = new Scene(T0);
            s.Wake(T0.AddMinutes(5), 600);
            for (int i = 0; i < 5; i++) s.Event("app:game", "Game", T0.AddMinutes(6 + i));
            s.Run(T0.AddMinutes(30));
            string saved = string.Join("\n", s.A.Save().ToArray());
            Is(saved.IndexOf("app:game", StringComparison.Ordinal) < 0, "not counted");
        }

        static void Test_a_burst_of_helpers_counts_once()
        {
            Scene s = new Scene(T0);
            for (int i = 0; i < 8; i++) s.Event("app:chrome", "Chrome", T0.AddMinutes(5).AddSeconds(i * 0.5));
            s.Run(T0.AddMinutes(10));
            Is(string.Join("\n", s.A.Save().ToArray()).Contains("app:chrome,Chrome,1,0"), "one start");
        }

        static void Test_after_sign_in_programs_are_not_counted()
        {
            Scene s = new Scene(T0);
            s.Run(T0.AddMinutes(2));
            s.A.Settle(T0.AddMinutes(3));
            s.Event("app:tray", "Tray app", T0.AddMinutes(2.5));
            s.Event("sys:unlock", "You signed in", T0.AddMinutes(2.5));
            s.Wake(T0.AddMinutes(2.5).AddSeconds(2), 4);
            s.Run(T0.AddMinutes(10));
            string saved = string.Join("\n", s.A.Save().ToArray());
            Is(!saved.Contains("app:tray"), "the program isn't");
            Is(saved.Contains("sys:unlock"), "the sign-in is");
            Is(s.Done[0].Before.Contains("Tray app started"), "but it's still listed");
        }

        static void Test_close_wakes_are_one_wake()
        {
            Scene s = new Scene(T0);
            s.Wake(T0.AddMinutes(5), 4);
            s.Wake(T0.AddMinutes(5).AddSeconds(10), 4);
            s.Wake(T0.AddMinutes(8), 4);
            s.Run(T0.AddMinutes(12));
            Same(2, s.Done.Count, "wakes");
        }

        static void Test_the_cost_of_a_wake()
        {
            Scene s = new Scene(T0);
            s.Wake(T0.AddMinutes(5), 12); // 12 s at 23 W more than usual
            s.Run(T0.AddMinutes(8));
            Is(Math.Abs(s.Done[0].ExtraWh - 23 * 12 / 3600.0) < 0.002, "energy, got " + s.Done[0].ExtraWh);
            Scene m = new Scene(T0);
            m.Battery = false;
            m.Wake(T0.AddMinutes(5), 12);
            m.Run(T0.AddMinutes(8));
            Is(double.IsNaN(m.Done[0].ExtraWh), "none claimed while plugged in");
        }

        static void Test_sleep_is_not_a_long_wake()
        {
            Scene s = new Scene(T0);
            s.Wake(T0.AddMinutes(5), 100000);
            s.Run(T0.AddMinutes(6));
            s.Now = T0.AddHours(8);           // the lid was shut
            s.Run(T0.AddHours(8).AddSeconds(4));
            Same(1, s.Done.Count, "closed when the laptop went to sleep");
            Is(s.Done[0].AwakeSeconds < 70, "awake about a minute, got " + s.Done[0].AwakeSeconds);
        }

        static void Test_counts_survive_a_restart()
        {
            Scene s = new Scene(T0);
            for (int i = 1; i <= 3; i++) { s.Event("app:a,b", "A, \"b\"", T0.AddMinutes(30 * i)); s.Wake(T0.AddMinutes(30 * i).AddSeconds(2), 4); }
            s.Run(T0.AddHours(3));
            List<string[]> rows = new List<string[]>();
            foreach (string l in s.A.Save()) rows.Add(Csv.Split(l));
            WakeAnalyst again = new WakeAnalyst();
            again.Load(rows, T0.AddHours(4));
            Same(1, again.Suspects().Count, "suspects");
            Same(3, again.Suspects()[0].Hits, "hits");
            Same("A, \"b\"", again.Suspects()[0].Label, "label");
            again.Forget("app:a,b");
            Same(0, again.Suspects().Count, "after starting its count again");
            WakeAnalyst late = new WakeAnalyst();
            late.Load(rows, T0.AddDays(8));
            Same(0, late.Suspects().Count, "after a week");
        }

        static void Test_the_odds()
        {
            Is(Math.Abs(WakeAnalyst.Tail(10, 5, 0.5) - 0.623046875) < 1e-9, "10 tosses, 5 or more heads");
            Is(Math.Abs(WakeAnalyst.Tail(3, 3, 0.1) - 0.001) < 1e-12, "3 out of 3 at 10%");
            Is(WakeAnalyst.Tail(100000, 10, 0.0001) > 0.4, "large numbers don't overflow");
            Same(Confidence.None, WakeAnalyst.Judge(1, 1, 0.01), "1 of 1");
            Same(Confidence.Possible, WakeAnalyst.Judge(2, 2, 0.05), "2 of 2");
            Same(Confidence.Likely, WakeAnalyst.Judge(3, 3, 0.03), "3 of 3");
            Same(Confidence.None, WakeAnalyst.Judge(100, 6, 0.05), "6 of 100");
            Same(Confidence.None, WakeAnalyst.Judge(10, 4, 0.25), "4 of 10 when a quarter of moments are followed by a wake");
        }

        static void Test_companions_are_grouped_under_one_cause()
        {
            Scene s = new Scene(T0);
            for (int h = 0; h < 5; h++)
            {
                DateTime t = T0.AddMinutes(18 + 60 * h);
                s.Event("app:smartscreen", "Windows SmartScreen", t.AddSeconds(-0.6));
                s.Event("app:zoom", "Zoom", t);
                s.Event("app:conhost", "Console window", t.AddSeconds(0.2));
                s.Event("app:crashpad", "Crash handler", t.AddSeconds(0.4));
                s.Event("front:zoom", "Zoom", t.AddSeconds(0.5));
                s.Wake(t.AddSeconds(4), 12);
            }
            s.Run(T0.AddHours(5));
            List<Suspect> found = s.A.Suspects();
            Same(1, found.Count, "one cause named");
            Same("app:zoom", found[0].Key, "the app, not a Windows helper");
            Same(4, found[0].With.Count, "the rest listed with it");
            Is(found[0].Company.Contains("Crash handler") && found[0].Company.Contains("you switching to it"), "and shown: " + found[0].Company);
        }

        static void Test_two_separate_causes_are_both_named()
        {
            Scene s = new Scene(T0);
            for (int h = 0; h < 5; h++)
            {
                s.Event("app:zoom", "Zoom", T0.AddMinutes(18 + 60 * h));
                s.Wake(T0.AddMinutes(18 + 60 * h).AddSeconds(2), 6);
                s.Event("dev:sound", "Sound", T0.AddMinutes(40 + 60 * h));
                s.Wake(T0.AddMinutes(40 + 60 * h).AddSeconds(2), 6);
            }
            s.Run(T0.AddHours(5));
            Same(2, s.A.Suspects().Count, "both");
            foreach (Suspect x in s.A.Suspects()) Same(Confidence.Likely, x.Level, x.Key);
        }

        static void Test_sharing_one_wake_does_not_hide_a_second_cause()
        {
            Scene s = new Scene(T0);
            for (int h = 0; h < 6; h++)
            {
                s.Event("app:zoom", "Zoom", T0.AddMinutes(18 + 60 * h));
                s.Wake(T0.AddMinutes(18 + 60 * h).AddSeconds(2), 6);
                if (h > 0) { s.Event("app:teams", "Teams", T0.AddMinutes(40 + 60 * h)); s.Wake(T0.AddMinutes(40 + 60 * h).AddSeconds(2), 6); }
            }
            s.Event("app:teams", "Teams", T0.AddMinutes(18)); // once, both together
            s.Run(T0.AddHours(6));
            Same(2, s.A.Suspects().Count, "both are named");
        }

        static void Test_order_decides_likely()
        {
            Same(Confidence.Likely, WakeAnalyst.Judge(8, 8, 8, 0.03), "always before");
            Same(Confidence.Likely, WakeAnalyst.Judge(8, 8, 2, 0.03), "a quarter clearly before");
            Same(Confidence.Possible, WakeAnalyst.Judge(8, 8, 1, 0.03), "hardly ever clearly before");
            Same(Confidence.Possible, WakeAnalyst.Judge(3, 3, 0, 0.03), "never clearly before");
        }

        static void Test_new_programs_are_noticed_cheaply()
        {
            ProcSnapshot p = new ProcSnapshot();
            p.Measure();
            Dictionary<long, ProcInfo> all = p.Take();
            long me = System.Diagnostics.Process.GetCurrentProcess().Id;
            Is(all.ContainsKey(me) && all[me].Name == About.Name && all.ContainsKey(all[me].Parent), "this program and what started it are listed");
            using (System.Diagnostics.Process x = new System.Diagnostics.Process())
            {
                x.StartInfo = new System.Diagnostics.ProcessStartInfo("ping.exe", "-n 3 127.0.0.1");
                x.StartInfo.UseShellExecute = false; x.StartInfo.CreateNoWindow = true; x.StartInfo.RedirectStandardOutput = true;
                x.Start();
                Is(p.AnyNew(), "a new program is noticed");
                all = p.Take();
                Is(all.ContainsKey(x.Id) && all[x.Id].Parent == me && all[x.Id].Name.Equals("ping", StringComparison.OrdinalIgnoreCase), "with its name and parent");
                x.WaitForExit();
            }
        }

        static void Test_what_a_wake_starts_is_not_its_cause()
        {
            // The GPU wakes for its own reasons and something starts 0.3 s later, 20 times. Looks are a second apart, on the half second.
            WakeAnalyst a = new WakeAnalyst();
            int n = 0;
            for (DateTime t = T0; t < T0.AddHours(4); t = t.AddSeconds(1))
            {
                double into = (t - T0).TotalSeconds % 700;
                List<Signal> s = new List<Signal>();
                if (into == 600) { s.Add(new Signal("app:after", "After", t.AddSeconds(-0.1))); n++; }
                a.Tick(t, into >= 600 && into < 605, true, 9, s, null, t.AddSeconds(-0.4));
            }
            Suspect x = a.Suspects()[0];
            Same(n, x.Hits, "matched every wake");
            Same(Confidence.Possible, x.Level, "but not called likely");
            Is(x.MaybeEffect, "and says why");
        }

        static void Test_a_slow_chain_of_helpers_is_still_caught()
        {
            Scene s = new Scene(T0);
            for (int h = 0; h < 6; h++)
            {
                DateTime t = T0.AddMinutes(18 + 60 * h);
                for (int i = 0; i < 4; i++) s.Event("app:setup", "Setup", t.AddSeconds(4 * i)); // the first is 14 s before the wake
                s.Wake(t.AddSeconds(14), 6);
            }
            s.Run(T0.AddHours(6));
            Suspect x = s.Find("app:setup");
            Is(x != null && x.Total == 6 && x.Hits == 6 && x.Level == Confidence.Likely, "6 of 6" + (x == null ? ", got nothing" : ", got " + x.Hits + " of " + x.Total));
        }

        static void Test_start_up_and_resume_programs_are_not_blamed()
        {
            // GpuSnooze starts at sign-in, or the laptop wakes without Windows saying so. Either way, other things start too.
            Scene s = new Scene(T0);
            for (int day = 0; day < 5; day++)
            {
                DateTime t = T0.AddDays(day);
                s.Now = t;
                s.Event("app:onedrive", "OneDrive", t.AddSeconds(20));
                s.Event("app:background", "Background", t);
                s.Wake(t, 4);
                s.Wake(t.AddSeconds(22), 4);
                s.Run(t.AddMinutes(30));
            }
            Same(0, s.A.Suspects().Count, "nobody blamed");
            Same(10, s.Done.Count, "but the wakes are logged");
        }

        static void Test_midnight_keeps_hits_with_their_starts()
        {
            Scene s = new Scene(T0.Date.AddDays(1).AddMinutes(-10));
            DateTime midnight = T0.Date.AddDays(1);
            s.Event("app:late", "Late", midnight.AddSeconds(-0.5));
            s.Wake(midnight.AddSeconds(2), 4);
            s.Run(midnight.AddMinutes(5));
            foreach (string l in s.A.Save()) if (l.Contains("app:late")) Is(l.Contains(",Late,1,1,1,"), "one start, one hit, on one line: " + l);
        }

        static void Test_groups_survive_a_restart()
        {
            Scene s = new Scene(T0);
            for (int i = 1; i <= 4; i++)
            {
                s.Event("app:zoom", "Zoom", T0.AddMinutes(30 * i));
                s.Event("app:conhost", "Console window", T0.AddMinutes(30 * i));
                s.Wake(T0.AddMinutes(30 * i).AddSeconds(2), 4);
            }
            s.Run(T0.AddHours(3));
            List<string[]> rows = new List<string[]>();
            foreach (string l in s.A.Save()) rows.Add(Csv.Split(l));
            WakeAnalyst again = new WakeAnalyst();
            again.Load(rows, T0.AddHours(4));
            Same(1, again.Suspects().Count, "one cause");
            Same(1, again.Suspects()[0].With.Count, "with its companion");
            Same(Confidence.Likely, again.Suspects()[0].Level, "still likely");
        }

        // ---------- the engine, fed made-up readings ----------
        class Bench
        {
            public readonly Settings S = new Settings(Paths.Settings);
            public readonly Monitor M;
            public readonly List<string> Told = new List<string>();
            public readonly Dictionary<long, ProcInfo> Running = new Dictionary<long, ProcInfo>();
            public DateTime Now = T0;
            public bool Battery = true, Awake;
            public bool? Part;
            public int Pct = 80;
            public double Step = 1, Watts = 9;
            double up;
            bool was, started;

            public Bench()
            {
                M = new Monitor(S);
                M.Clock = delegate { return up; };
                M.Notify = delegate(string title, string text, string page) { Told.Add(title + ": " + text); };
            }

            public void Start(long pid, string name, long parent) { Start(pid, name, parent, Now.AddSeconds(-0.5)); }

            public void Start(long pid, string name, long parent, DateTime t)
            {
                ProcInfo p = new ProcInfo();
                p.Name = name; p.Parent = parent; p.Created = t.ToFileTime();
                Running[pid] = p;
            }

            public void Go(double seconds)
            {
                for (int i = 0; i < seconds; i++)
                {
                    Reading r = new Reading();
                    r.Now = Now;
                    r.AsleepAt = Now.AddSeconds(-0.25);
                    r.OnBattery = Battery;
                    r.Changed = !started || was != Battery;
                    r.Pct = Pct;
                    r.Power = Awake ? GpuPower.Awake : GpuPower.Asleep;
                    r.PartOn = Part;
                    r.Procs = new Dictionary<long, ProcInfo>(Running);
                    if (Awake) r.Holders = new List<long>();
                    r.Battery = new BatteryStatus();
                    r.Battery.Watts = Watts; r.Battery.RemainWh = 45;
                    M.Tick(r);
                    was = Battery; started = true;
                    Now = Now.AddSeconds(Step);
                    up += Step;
                }
            }
        }

        static void Test_an_app_is_credited_with_what_it_launches()
        {
            Bench b = new Bench();
            b.Start(900000, "explorer", 1, T0.AddHours(-1));
            b.Go(200);
            for (int i = 0; i < 4; i++)
            {
                long pid = 900010 + 10 * i;
                b.Start(pid + 1, "CptHost", pid); // same start time, and listed first
                b.Start(pid, "Zoom", 900000);
                b.Go(1);
                b.Start(pid + 2, "zCrashReport", pid + 1);
                b.Go(1);
                b.Awake = true; b.Go(5);
                b.Awake = false; b.Go(200);
            }
            List<Suspect> found = b.M.Look().Suspects;
            Same(1, found.Count, "suspects");
            if (found.Count == 0) return;
            Same("app:zoom", found[0].Key, "the app that was opened");
            Same(0, found[0].With.Count, "its own helpers aren't listed apart from it");
            Same("4 of 4", found[0].Hits + " of " + found[0].Total, "count");
            Same(1, b.Told.Count, "one notice");
            Is(b.Told.Count > 0 && b.Told[0].Contains("Zoom"), "about Zoom");
        }

        static void Test_the_staying_awake_notice()
        {
            Bench b = new Bench();
            b.Battery = false;
            b.Go(100);
            b.Awake = true;
            b.Go(300);
            Same(0, b.Told.Count, "nothing while plugged in");
            b.Battery = true;
            b.Go(30);
            Same(0, b.Told.Count, "nor straight after unplugging");
            b.Go(40);
            Same(1, b.Told.Count, "but after a minute on battery");
            b.Go(300);
            Same(1, b.Told.Count, "and only once");
        }

        static void Test_the_tray_and_the_window_agree()
        {
            Bench b = new Bench();
            b.Go(90);
            Glance g = b.M.Latest;
            Is(g.OnBattery && g.Power == GpuPower.Asleep, "asleep on battery");
            b.Awake = true;
            b.Go(1);
            Same(GpuPower.Awake, b.M.Latest.Power, "awake");

            // 40 seconds at 9 W in whole seconds, then 10 at 29 W in quarters: the average goes by time, not by looks.
            b = new Bench();
            b.Go(40);
            b.Watts = 29; b.Step = 0.25;
            b.Go(40);
            Is(Math.Abs(b.M.Latest.HoursLeft - 45 / 13.0) < 0.1, "45 Wh at 13 W on average, got " + b.M.Latest.HoursLeft + " hours");
        }

        static void Test_charging_while_asleep_starts_a_new_run()
        {
            List<Minute> m = new List<Minute>();
            for (int i = 0; i < 60; i++) m.Add(MinuteAt(T0.AddMinutes(i), 40 - i / 6, 17));       // last night, down to 31%
            for (int i = 0; i < 30; i++) m.Add(MinuteAt(T0.AddHours(12).AddMinutes(i), 100 - i / 6, 8)); // charged with the lid shut
            View v = new View();
            Monitor.Summarise(v, m, null, double.NaN, T0.AddHours(12).AddMinutes(30));
            Same(T0.AddHours(12), v.SinceUnplugged.From, "since you unplugged");
            Is(Math.Abs(v.SinceUnplugged.AvgWatts - 8) < 0.01, "average, got " + v.SinceUnplugged.AvgWatts);
            Is(Math.Abs(v.Recent.AvgWatts - 8) < 0.01, "last quarter of an hour");
            m.RemoveRange(60, 30);
            for (int i = 0; i < 30; i++) m.Add(MinuteAt(T0.AddHours(12).AddMinutes(i), 29, 8)); // only slept
            v = new View();
            Monitor.Summarise(v, m, null, double.NaN, T0.AddHours(12).AddMinutes(30));
            Same(T0, v.SinceUnplugged.From, "sleeping doesn't start a new run");
        }

        static void Test_going_to_sleep_is_not_a_minute()
        {
            Bench b = new Bench();
            b.Go(121);                                  // two whole minutes, and the first look of a third
            b.Watts = 35; b.Awake = true; b.Go(2);      // getting ready to sleep, which wakes the GPU
            b.Awake = false;
            b.Now = b.Now.AddMinutes(10);
            b.Watts = 13; b.Go(70);
            List<string[]> rows = Csv.Read(Paths.History, 4);
            Same(4, rows.Count, "minutes logged");
            Same("9.0", rows[1][3], "an ordinary minute before");
            Same(Fmt.Stamp(T0.AddSeconds(120)), rows[2][0], "the one it fell asleep in");
            Same("", rows[2][3], "says nothing about watts");
            Same("1", rows[2][5], "but its wake still counts");
            Same("13.0", rows[3][3], "a real minute after waking");
        }

        static void Test_minutes_with_the_screen_off_are_not_in_the_breakdown()
        {
            Bench b = new Bench();
            b.M.OnLit(true);                            // Windows says so at the start
            Func<int> kept = delegate { return Csv.Read(Paths.Usage, 1000).Count; };
            int before = kept();
            b.Go(301);
            Same(before + 5, kept(), "five minutes with it on are kept");
            b.M.OnLit(false);                           // a second into the sixth
            b.Watts = 3; b.Go(300);
            Same(before + 5, kept(), "none with it off, nor the one it went off in");
            b.M.OnLit(true);
            b.Watts = 9; b.Go(300);
            Same(before + 9, kept(), "nor the one it came back in, but the ones after that are");
            foreach (string[] row in Csv.Read(Paths.Usage, 1000)) if (row[1] == "3.0") Is(false, "a minute with the screen off was kept");
            List<string[]> all = Csv.Read(Paths.History, 15);
            Same(15, all.Count, "every minute is still in the history");
            Same("3.0", all[8][3], "with what it drew");
        }

        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, IntPtr l);

        static void Test_hearing_about_the_screen()
        {
            List<bool> heard = new List<bool>();
            using (Ears e = new Ears(delegate { }, delegate { heard.Add(false); heard.Add(false); }, delegate { heard.Add(true); heard.Add(true); }))
            {
                e.Lit = delegate(bool on) { heard.Add(on); };
                DateTime end = DateTime.Now.AddSeconds(5);
                while (heard.Count == 0 && DateTime.Now < end) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(20); }
                Console.WriteLine("  this PC: Windows " + (heard.Count == 0 ? "didn't say whether the screen is on" : "says the screen is " + (heard[0] ? "on" : "off")));
                heard.Clear();
                IntPtr p = Marshal.AllocHGlobal(24);
                try
                {
                    Action<string, int> say = delegate(string setting, int value)
                    {
                        Marshal.Copy(new Guid(setting).ToByteArray(), 0, p, 16);
                        Marshal.WriteInt32(p, 16, 4);
                        Marshal.WriteInt32(p, 20, value);
                        SendMessage(e.Handle, 0x0218, new IntPtr(0x8013), p);
                    };
                    say("6fe69556-704a-47a0-8f24-c28d936fda47", 0);
                    say("6fe69556-704a-47a0-8f24-c28d936fda47", 2);
                    say("6fe69556-704a-47a0-8f24-c28d936fda47", 1);
                    say("5d3e9a59-e9d5-4b00-a6bd-ff34ff516548", 0);   // the power source, which isn't the screen
                }
                finally { Marshal.FreeHGlobal(p); }
                Same("False True True", string.Join(" ", heard.ConvertAll(delegate(bool x) { return x.ToString(); }).ToArray()), "off, dimmed, on, and nothing else");
            }
        }

        static void Test_old_sleep_spikes_are_left_out()
        {
            List<Minute> m = new List<Minute>();
            m.Add(MinuteAt(T0, 50, 7));
            m.Add(MinuteAt(T0.AddSeconds(74), 50, 35));             // a second before the news of the sleep
            m.Add(MinuteAt(T0.AddHours(3), 49, 44));                // up for a moment, to hibernate
            m.Add(MinuteAt(T0.AddHours(8).AddSeconds(-1), 48, 30)); // waking up is real
            m.Add(MinuteAt(T0.AddHours(8).AddMinutes(1), 48, 12));
            List<string[]> sleeps = new List<string[]>();
            sleeps.Add(new string[] { "rubbish" });
            sleeps.Add(new string[] { Fmt.Stamp(T0.AddSeconds(75)), Fmt.Stamp(T0.AddHours(8)), "479", "1", "50", "48", "1.0", "0.1" });
            Monitor.BlankAsleep(m, sleeps);
            Same("7,NaN,NaN,30,12", string.Join(",", m.ConvertAll<string>(delegate(Minute x) { return x.Watts.ToString(Fmt.Inv); }).ToArray()), "watts");
        }

        static Minute MinuteAt(DateTime t, int pct, double watts)
        {
            Minute m = new Minute();
            m.T = t; m.Battery = true; m.Pct = pct; m.Watts = watts;
            return m;
        }

        static void Test_sleep_news_is_heard_once()
        {
            int slept = 0, woke = 0;
            using (Ears e = new Ears(delegate { }, delegate { slept++; }, delegate { woke++; }))
            {
                e.OnPower(4); e.OnPower(4);
                e.OnPower(0x12); e.OnPower(0x12); e.OnPower(7);
                Same(1, slept, "going to sleep");
                Same(1, woke, "waking");
                e.OnPower(4); e.OnPower(0x12);
                Same(2, slept, "the second sleep");
                Same(2, woke, "the second wake");
            }
        }

        static void Test_shared_program_names()
        {
            Same("Update (Discord)", Names.WithFolder("Update", @"C:\Users\x\AppData\Local\Discord\Update.exe"), "folder added");
            Same("Update (slack)", Names.WithFolder("Update", @"C:\Users\x\AppData\Local\slack\app-4.1.2\Update.exe"), "version folder passed over");
            Same("Zoom", Names.WithFolder("Zoom", @"C:\Zoom\bin\Zoom.exe"), "a proper name is left alone");
            Same("Update", Names.WithFolder("Update", null), "path unknown");
        }

        static void Test_pages_scroll()
        {
            using (System.Windows.Forms.Form f = new System.Windows.Forms.Form())
            {
                f.ClientSize = new System.Drawing.Size(400, 300);
                f.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
                f.Location = new System.Drawing.Point(-6000, 0);
                f.ShowInTaskbar = false;
                Stack s = new Stack();
                s.AutoScroll = true;
                s.Dock = System.Windows.Forms.DockStyle.Fill;
                f.Controls.Add(s);
                for (int i = 0; i < 40; i++) s.Put(new TextBlock("Line " + i, Theme.Body, Theme.Text));
                f.Show();
                Is(s.VerticalScroll.Visible, "there's a scroll bar");
                Is(!s.HorizontalScroll.Visible, "and not a sideways one");
                s.AutoScrollPosition = new System.Drawing.Point(0, 10000);
                System.Windows.Forms.Control last = s.Controls[39];
                Is(last.Bottom <= s.ClientSize.Height && last.Top >= 0, "the last line can be reached, at " + last.Top + " of " + s.ClientSize.Height);
            }
        }

        static void Test_key_colours_apply_at_once()
        {
            Settings s = new Settings(Path.Combine(Paths.Data, "keys.ini"));
            s.Set("keys.all", "#00FF00");
            Same(1, s.KeyColours.Count, "seen straight away");
            s.Set("keys.all", "#FF0000");
            Same("#FF0000", s.KeyColours[0].Value, "and when changed");
            Is(!s.Reload(), "without looking like an edit by hand");
        }

        // ---------- reading Windows ----------
        static void Test_gpu_power_state()
        {
            Same(GpuPower.Awake, Gpu.ParsePower(new byte[] { 56, 0, 0, 0, 1, 0, 0, 0 }), "D0");
            Same(GpuPower.Asleep, Gpu.ParsePower(new byte[] { 56, 0, 0, 0, 4, 0, 0, 0 }), "D3");
            Same(GpuPower.Unknown, Gpu.ParsePower(new byte[] { 56, 0, 0, 0, 0, 0, 0, 0 }), "unspecified");
            Same(GpuPower.Unknown, Gpu.ParsePower(null), "no answer");
            Same(GpuPower.Unknown, Gpu.ParsePower(new byte[] { 1, 2 }), "short answer");
        }

        static void Test_who_is_using_the_gpu()
        {
            List<string> nvidia = new List<string>();
            nvidia.Add("luid_0x00000000_0x0000f933");
            long pid;
            Is(Gpu.ParseHolder("pid_1234_luid_0x00000000_0x0000F933_phys_0", nvidia, out pid) && pid == 1234, "NVIDIA");
            Is(!Gpu.ParseHolder("pid_1234_luid_0x00000000_0x0000E000_phys_0", nvidia, out pid), "built-in graphics");
            Is(!Gpu.ParseHolder("rubbish", nvidia, out pid), "rubbish");
        }

        static void Test_refresh_rate_choice()
        {
            List<int> r = new List<int>(new int[] { 48, 60, 120, 165 });
            Same(60, ScreenRate.Pick(r, 0, true), "battery");
            Same(165, ScreenRate.Pick(r, 0, false), "mains");
            Same(120, ScreenRate.Pick(r, 120, false), "chosen");
            Same(60, ScreenRate.Pick(r, 90, true), "chosen but not offered");
            Same(0, ScreenRate.Pick(new List<int>(), 60, true), "no rates");
        }

        static void Test_device_notices()
        {
            Guid audio = new Guid("e6327cad-dcec-4949-ae8a-991e976a79d2"), other = Guid.Empty;
            Same("dev:sound", Ears.Describe(audio, @"\\?\SWD#MMDEVAPI#x")[0], "sound");
            Same("dev:bluetooth", Ears.Describe(other, @"\\?\BTHENUM#x")[0], "Bluetooth");
            Same("dev:usb", Ears.Describe(other, @"\\?\USB#VID_1#x")[0], "USB");
            Same(null, Ears.Describe(audio, @"\\?\HDAUDIO#FUNC_01&VEN_10DE&DEV_1#x"), "NVIDIA's own sound");
            Same(null, Ears.Describe(other, @"\\?\HID#x"), "anything else");
        }

        // ---------- files ----------
        static void Test_csv()
        {
            string[] odd = new string[] { "a,b", "say \"hi\"", "=1+1", "-5", "", "two\nlines", "'quoted", "+x" };
            string[] back = Csv.Split(Csv.Join(odd));
            Same(odd.Length, back.Length, "fields");
            Same("a,b", back[0], "comma");
            Same("say \"hi\"", back[1], "quotes");
            Same("=1+1", back[2], "formula comes back as it was");
            Same("-5", back[3], "number");
            Same("two lines", back[5], "line break");
            Same("'quoted", back[6], "leading quote");
            Same("+x", back[7], "plus");
            Is(Csv.Join("=1+1").StartsWith("'"), "formula can't run in a spreadsheet");
            Is(!Csv.Join("-5").StartsWith("'"), "a number is left alone");
        }

        static void Test_settings_keep_your_notes()
        {
            string f = Path.Combine(Paths.Data, "t.ini");
            File.WriteAllText(f, "; my note\r\n[saver]\r\nenabled = 0   ; off for now\r\n\r\n[keys]\r\nW A S D = #00FF00\r\n= = #FF0000\r\n");
            Settings s = new Settings(f);
            Same(false, s.On("saver.enabled", true), "read");
            Same(2, s.KeyColours.Count, "key colours");
            Same("=", s.KeyColours[1].Key, "the = key");
            s.Set("saver.enabled", true);
            s.Set("saver.epp", 70);
            s.Set("notify.told", "app:zoom");
            string text = File.ReadAllText(f);
            Is(text.Contains("; my note"), "note kept");
            Is(text.Contains("enabled = 1   ; off for now"), "value changed, comment kept");
            Settings again = new Settings(f);
            Same(70, again.Number("saver.epp", 0, 0, 100), "added to its section");
            Same("app:zoom", again.Text("notify.told", ""), "new section");
            Same(100, again.Number("saver.epp", 0, 0, 100) + 30, "number");
            Same(50, again.Number("saver.epp", 0, 0, 50), "kept in range");
            Is(!File.Exists(f + ".new"), "no temporary file left");
            using (File.Open(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Same(false, again.Set("saver.epp", 10), "says so when it can't be saved");
            Same(70, new Settings(f).Number("saver.epp", 0, 0, 100), "and the file is still whole");
        }

        static void Test_the_change_journal()
        {
            Journal.Make("graphics", @"C:\Apps\x.exe", "=odd;", "power saving", "X told", delegate { });
            Journal.Make("task", @"\Zoom", "on", "off", "Task off", delegate { });
            Same(2, Journal.InPlace().Count, "two in place");
            Same("=odd;", Journal.InPlace()[0].Before, "old value exact");
            Is(Undo.Find("graphics", @"c:\apps\X.EXE") != null, "found whatever the case");
            Journal.Undone(Journal.InPlace()[0]);
            Same(1, Journal.InPlace().Count, "one undone");
            bool threw = false;
            try { Journal.Make("task", @"\Other", "on", "off", "Won't work", delegate { throw new UnauthorizedAccessException(); }); }
            catch (UnauthorizedAccessException) { threw = true; }
            Is(threw, "failure is passed on");
            Same(1, Journal.InPlace().Count, "a failed change isn't listed");
            bool ran = false;
            using (File.Open(Paths.Changes, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                try { Journal.Make("task", @"\Third", "on", "off", "Locked", delegate { ran = true; }); }
                catch (IOException) { }
            }
            Is(!ran, "nothing is changed if it can't be written down");
        }

        // ---------- fixes ----------
        static void Test_graphics_choice_keeps_other_options()
        {
            Same("GpuPreference=1;", GraphicsChoice.WithPowerSaving(null), "new");
            Same("SwapEffectUpgradeEnable=1;GpuPreference=1;", GraphicsChoice.WithPowerSaving("SwapEffectUpgradeEnable=1;GpuPreference=2;"), "replaced");
        }

        static void Test_startup_switch()
        {
            Is(Startup.IsOn(null), "no value means on");
            Is(Startup.IsOn(new byte[] { 2, 0, 0, 0 }), "2 is on");
            Is(!Startup.IsOn(new byte[] { 3, 0, 0, 0 }), "3 is off");
        }

        static void Test_the_scheduled_task()
        {
            XmlDocument x = new XmlDocument();
            x.LoadXml(Admin.TaskXml(@"C:\Program Files\R&D\GpuSnooze.exe").Replace(" encoding=\"UTF-16\"", ""));
            XmlNamespaceManager n = new XmlNamespaceManager(x.NameTable);
            n.AddNamespace("t", "http://schemas.microsoft.com/windows/2004/02/mit/task");
            Same("\"C:\\Program Files\\R&D\\GpuSnooze.exe\"", x.SelectSingleNode("//t:Command", n).InnerText, "quoted path");
            Same(null, x.SelectSingleNode("//t:Arguments", n), "no arguments");
            Same("S-1-5-18", x.SelectSingleNode("//t:UserId", n).InnerText, "runs as SYSTEM");
            XmlNodeList subs = x.SelectNodes("//t:Subscription", n);
            Same(3, subs.Count, "event triggers");
            foreach (XmlNode s in subs) new XmlDocument().LoadXml(s.InnerText);
        }

        static void Test_admin_jobs_refuse_without_admin()
        {
            if (Admin.IsAdmin()) return; // the build server runs as administrator
            Same(Admin.NotAdmin, Admin.Run("hdmi-battery"), "install");
            Same(Admin.NotAdmin, Admin.Run("hdmi-undo"), "undo");
            Same(Admin.NotAdmin, Admin.Run("format c:"), "anything else");
        }

        static void Test_the_report_leaves_you_out()
        {
            string t = Report.Clean("app at C:\\Users\\Sam Smith\\x.exe\nSam Smith's PC DESKTOP-1 sam smith\n", "Sam Smith", "DESKTOP-1");
            Is(t.IndexOf("Sam", StringComparison.OrdinalIgnoreCase) < 0, "user name gone: " + t);
            Is(!t.Contains("DESKTOP-1"), "computer name gone");
            Is(!t.Contains("Users"), "folders gone");
            string sid = Report.Clean("task ZoomUpdate-S-1-5-21-1111111111-222222222-3333333333-1001 ran\n", "Sam", "PC-1");
            Is(!sid.Contains("S-1-5") && !sid.Contains("1111111111"), "account id gone: " + sid);
            Same("ZoomUpdateTaskUser", TaskInfo.Tidy("ZoomUpdateTaskUser-S-1-5-21-1111111111-222222222-3333333333-1001"), "task name tidied");
            Same("Adobe Acrobat Update Task", TaskInfo.Tidy("Adobe Acrobat Update Task"), "ordinary task name untouched");
        }

        // ---------- registry ----------
        // While this is open, everything the app reads or writes under HKEY_CURRENT_USER goes to an empty key of the tests' own.
        class FakeRegistry : IDisposable
        {
            [DllImport("advapi32.dll")] static extern int RegOverridePredefKey(IntPtr key, IntPtr replacement);
            static readonly IntPtr CurrentUser = new IntPtr(unchecked((int)0x80000001));
            readonly string name = "Software\\GpuSnooze-tests-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            readonly RegistryKey key;

            public FakeRegistry()
            {
                key = Registry.CurrentUser.CreateSubKey(name);
                if (RegOverridePredefKey(CurrentUser, key.Handle.DangerousGetHandle()) != 0) throw new InvalidOperationException("Couldn't set the registry aside.");
            }

            public void Dispose()
            {
                RegOverridePredefKey(CurrentUser, IntPtr.Zero);
                key.Dispose();
                Registry.CurrentUser.DeleteSubKeyTree(name);
            }
        }

        static void Test_stopping_and_restoring_a_startup_program()
        {
            const string run = @"Software\Microsoft\Windows\CurrentVersion\Run", approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
            using (new FakeRegistry())
            {
                Same(0, Startup.List().Count, "starts empty, so the real registry isn't being used");
                byte[] old = new byte[] { 2, 0, 0, 0, 9, 8, 7, 0, 0, 0, 0, 0 };
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(run)) { k.SetValue("Steam", "steam.exe"); k.SetValue("Epic", "epic.exe"); }
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(approved)) k.SetValue("Epic", old, RegistryValueKind.Binary);
                foreach (StartupEntry e in Startup.List()) { Is(e.Enabled, e.Name + " on to begin with"); Startup.TurnOff(e); }
                foreach (StartupEntry e in Startup.List()) Is(!e.Enabled, e.Name + " off");
                Same(null, Undo.One(Undo.Find("startup", "Steam")), "undo Steam");
                Same(null, Undo.One(Undo.Find("startup", "Epic")), "undo Epic");
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(approved))
                {
                    Same(null, k.GetValue("Steam"), "Steam had no switch before, so it has none now");
                    Same(BitConverter.ToString(old), BitConverter.ToString((byte[])k.GetValue("Epic")), "Epic's is byte for byte the same");
                }
                Same(null, Undo.Find("startup", "Steam"), "nothing left to undo");
            }
        }

        static void Test_choosing_and_restoring_graphics()
        {
            const string prefs = @"Software\Microsoft\DirectX\UserGpuPreferences";
            using (new FakeRegistry())
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(prefs)) k.SetValue(@"C:\b.exe", "AutoHDREnable=1;GpuPreference=2;");
                GraphicsChoice.SetPowerSaving(@"C:\a.exe", "A");
                GraphicsChoice.SetPowerSaving(@"C:\b.exe", "B");
                Is(GraphicsChoice.IsPowerSaving(@"C:\a.exe") && GraphicsChoice.IsPowerSaving(@"C:\b.exe"), "both set");
                Same(null, Undo.One(Undo.Find("graphics", @"C:\a.exe")), "undo A");
                Same(null, Undo.One(Undo.Find("graphics", @"C:\b.exe")), "undo B");
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(prefs))
                {
                    Same(null, k.GetValue(@"C:\a.exe"), "A had none");
                    Same("AutoHDREnable=1;GpuPreference=2;", k.GetValue(@"C:\b.exe"), "B back as it was");
                }
            }
        }

        static void Test_undo_leaves_your_newer_choice_alone()
        {
            const string prefs = @"Software\Microsoft\DirectX\UserGpuPreferences", approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
            using (new FakeRegistry())
            {
                GraphicsChoice.SetPowerSaving(@"C:\c.exe", "C");
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(prefs)) k.SetValue(@"C:\c.exe", "GpuPreference=2;"); // later, in Windows' settings
                Same(null, Undo.One(Undo.Find("graphics", @"C:\c.exe")), "undo");
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(prefs)) Same("GpuPreference=2;", k.GetValue(@"C:\c.exe"), "graphics choice kept");
                Same(null, Undo.Find("graphics", @"C:\c.exe"), "and no longer listed");

                StartupEntry e = new StartupEntry();
                e.Name = "App";
                Startup.TurnOff(e);
                byte[] yours = new byte[] { 3, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1 };
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(approved)) k.SetValue("App", yours, RegistryValueKind.Binary);
                Same(null, Undo.One(Undo.Find("startup", "App")), "undo");
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(approved)) Same(BitConverter.ToString(yours), BitConverter.ToString((byte[])k.GetValue("App")), "startup choice kept");
            }
        }

        static void Test_undoing_a_task_that_has_since_been_deleted()
        {
            foreach (string path in new string[] { @"\GpuSnooze test, no such task", @"\No such folder\No such task" })
            {
                bool threw = false;
                try { Tasks.SetEnabled(path, true); } catch (IOException) { threw = true; }
                Is(threw, "Windows says it isn't there");
                Journal.Make("task", path, "on", "off", "Gone", delegate { });
                Same(null, Undo.One(Undo.Find("task", path)), "undo isn't blocked by it");
                Same(null, Undo.Find("task", path), "no longer listed");
            }
        }

        static void Test_the_screen_rate_to_go_back_to()
        {
            string f = Path.Combine(Paths.Data, "rate.ini");
            Settings s = new Settings(f);
            int screen = 165;
            Func<int, bool> set = delegate(int hz) { screen = hz; return true; }, refuse = delegate { return false; };
            Same(null, ScreenRate.Choose(s, true, screen, set), "on");
            screen = 60; // on battery now
            Same(null, ScreenRate.Choose(s, true, screen, set), "pressed again");
            Same(165, s.Number("refresh.was", 0, 0, 1000), "still remembers the first rate");
            Is(ScreenRate.Choose(s, false, screen, refuse) != null, "says so if the screen refuses");
            Same(null, ScreenRate.Choose(s, true, screen, set), "on again after that");
            Same(null, ScreenRate.Choose(s, false, screen, set), "off");
            Same(165, screen, "back where it began");
            Same(false, s.On("refresh.enabled", true), "switched off");
        }

        static void Test_the_hdmi_record()
        {
            const string a = @"HDAUDIO\FUNC_01&VEN_10DE&DEV_009C\1", b = @"HDAUDIO\FUNC_01&VEN_10EC&DEV_0256\2";
            HdmiState s = HdmiState.Parse(new string[] { "mode=always", "helper=7", "off=" + a, "off=" + a.ToLowerInvariant(), "off=" + b, "off=" + a + "\" /x", "rubbish" });
            Same("always", s.Mode, "mode");
            Same("7", s.Helper, "helper version");
            Same(1, s.Off.Count, "only NVIDIA's device, once; never the laptop's own sound or anything with a quote in it");
            Same(string.Join("|", s.Lines()), string.Join("|", HdmiState.Parse(s.Lines()).Lines()), "same after saving");
            Same("battery", HdmiState.Parse(new string[] { "mode=other" }).Mode, "unknown mode");
            Is(Hdmi.IsMissing(@"HDAUDIO\FUNC_01&VEN_10DE&DEV_FFFF\nothing"), "a device that isn't there");
        }

        // The two halves of an NVIDIA card, as Windows handled them on the test laptop.
        class FakeCard
        {
            public bool Battery = true, Gpu, Part = true, SleepsWhenOn = true;
            public int Seconds, PlugInAt = -1, GpuSleepsAt = -1;
            public readonly List<string> Did = new List<string>();

            public bool Run()
            {
                return Hdmi.Settle(delegate { return Battery; }, delegate { return Gpu; }, delegate { return Part; },
                    delegate(bool on) { Did.Add(on ? "on" : "off"); if (on) from = Seconds; return true; },
                    delegate(int ms)
                    {
                        Seconds += ms / 1000;
                        if (Seconds == PlugInAt) Battery = false;
                        if (Seconds == GpuSleepsAt) Gpu = false;
                        if (from >= 0 && SleepsWhenOn && Seconds >= from + 9) Part = false;
                    }, delegate { });
            }

            int from = -1;
        }

        static void Test_starting_up_on_battery_lets_the_card_sleep()
        {
            FakeCard c = new FakeCard();
            Is(c.Run() && !c.Part, "the card can switch off");
            Same("on,off", string.Join(",", c.Did.ToArray()), "on and off again, once");
            Is(c.Seconds < 40, "well inside the two minutes the task is allowed: " + c.Seconds);

            c = new FakeCard(); c.Part = false;
            Is(c.Run() && c.Did.Count == 0 && c.Seconds == 0, "nothing to do when it's asleep already");

            c = new FakeCard(); c.Gpu = true; c.GpuSleepsAt = 12;
            Is(c.Run() && c.Did.Count == 2, "waits for the GPU to finish first");
            Is(c.Seconds >= 20, "and gives the other half a fair chance");

            c = new FakeCard(); c.Gpu = true;
            Is(!c.Run() && c.Did.Count == 0, "left alone while the GPU is in use");

            c = new FakeCard(); c.PlugInAt = 3;
            Is(c.Run() && c.Did.Count == 0, "plugged in meanwhile: nothing to do");
            c = new FakeCard(); c.PlugInAt = 11;
            Is(c.Run(), "plugged in half way");
            Same("on", string.Join(",", c.Did.ToArray()), "the sound is left on, as it should be on mains");

            c = new FakeCard(); c.SleepsWhenOn = false;
            Is(!c.Run(), "says so if that didn't help");
            Same("on,off", string.Join(",", c.Did.ToArray()), "and doesn't go round again");
            Is(c.Seconds < 100, "nor take too long: " + c.Seconds);
        }

        static void Test_the_whole_card_is_watched()
        {
            Is(NvidiaCard.IsNvidia(@"PCI\VEN_10DE&DEV_228B&SUBSYS_20141A58") && NvidiaCard.IsNvidia(@"pci\ven_10de&dev_249d") && !NvidiaCard.IsNvidia(@"PCI\VEN_1022&DEV_15E3") && !NvidiaCard.IsNvidia(@"HDAUDIO\FUNC_01&VEN_10DE"), "parts of an NVIDIA card");
            Is(NvidiaCard.IsOn(new byte[] { 56, 0, 0, 0, 1, 0, 0, 0 }) && !NvidiaCard.IsOn(new byte[] { 56, 0, 0, 0, 4, 0, 0, 0 }) && !NvidiaCard.IsOn((byte[])null), "on or asleep");

            Bench b = new Bench();
            b.Go(20);
            b.Part = true;
            b.Go(20);
            Is(!b.M.Latest.CardHeld, "not for a moment after a wake");
            b.Go(20);
            Is(b.M.Latest.CardHeld && b.M.Look().CardHeld, "after half a minute it shows");
            Same(0, b.Told.Count, "but the helper gets its chance first");
            b.Part = null;                          // it's only looked at every ten seconds
            b.Go(130);
            Same(1, b.Told.Count, "then it says so");
            Is(b.Told.Count > 0 && b.Told[0].Contains("plug in for 15 seconds"), "with what to do about it");
            b.Go(300);
            Same(1, b.Told.Count, "once");
            b.Part = false;
            b.Go(1);
            Is(!b.M.Latest.CardHeld, "cleared");
            b.Part = true; b.Battery = false;
            b.Go(300);
            Is(!b.M.Latest.CardHeld && b.Told.Count == 1, "it doesn't matter when plugged in");
            b.Battery = true; b.Awake = true;
            b.Go(50);
            Is(!b.M.Latest.CardHeld, "nor while the GPU itself is awake");
        }

        static void Test_the_helper_inside()
        {
            byte[] h = Admin.HelperBytes();
            Is(h.Length > 4000 && h[0] == 'M' && h[1] == 'Z', "it's a program");
            Is(System.Text.Encoding.UTF8.GetString(h).Contains("BladeBattery helper"), "the right one");
        }

        static void Test_when_admin_rights_are_refused()
        {
            string dir = Path.Combine(Paths.Data, "app"), exe = Path.Combine(dir, "GpuSnooze.exe");
            Directory.CreateDirectory(dir);
            File.WriteAllText(exe, "");
            Is(Admin.WhyNot(@"C:\Downloads\GpuSnooze.exe", exe) != null, "not from the downloads folder");
            Same(null, Admin.WhyNot(exe.ToUpperInvariant(), exe), "from where it's installed");
            File.WriteAllText(exe + ".config", "");
            Is(Admin.WhyNot(exe, exe) != null, "not with a file planted beside it");
        }

        static void Test_the_way_back_from_the_saver()
        {
            Guid g = Guid.NewGuid();
            Same(g, Saver.InNote(Saver.Note(g)), "kept in the plan's note");
            Same(Guid.Empty, Saver.InNote("someone else's plan {not a guid}"), "nonsense");
            Same(Guid.Empty, Saver.InNote(null), "none");
            Dictionary<Guid, long> w = new Dictionary<Guid, long>();
            w[PowerPlan.SleepAfter] = 900;
            Is(Saver.IsSavers(w, PowerPlan.SleepAfter, true, 900), "the saver's own value isn't copied to your plan");
            Is(!Saver.IsSavers(w, PowerPlan.SleepAfter, true, 1800), "one you changed is");
            Is(!Saver.IsSavers(w, PowerPlan.SleepAfter, false, 900), "and anything for when it's plugged in");
            Is(Saver.IsSavers(w, PowerPlan.Brightness, true, 55), "but not brightness on battery");
            Is(Saver.IsSavers(w, PowerPlan.Brightness, false, 40), "nor plugged in, where Windows may have copied the dimmed value");
        }

        // Stands in for Windows, which keeps the brightness as it is on plugging in or out by copying it across.
        class FakeScreen
        {
            public long Mains = 70, Battery = 70;
            public int Puts;
            public string Copies = "at once"; // or "late", or "never"
            bool onBattery, copyDue;
            double up = 100;
            public Dimmer D;

            public Dimmer New(Settings s) { D = new Dimmer(s, delegate(bool b) { return b ? Battery : Mains; }, Put); return D; }
            bool Put(bool b, int v, string why) { Puts++; if (b) Battery = v; else Mains = v; return true; }
            public long Shown { get { return onBattery ? Battery : Mains; } }
            public void ByHand(int v) { Mains = Battery = v; }
            void Copy() { if (copyDue && Copies != "never") { if (onBattery) Battery = Mains; else Mains = Battery; } copyDue = false; }

            public void Power(bool battery, int want) { Power(battery, want, 5); }
            public void Power(bool battery, int want, int looks)
            {
                onBattery = battery;
                copyDue = true;
                if (Copies == "at once") Copy();
                D.Apply(battery, want);
                Looks(looks);
            }

            public void Looks(int n) { for (int i = 0; i < n; i++) { D.Check(up); up += 2; Copy(); } }
        }

        static Settings NewSettings()
        {
            Directory.CreateDirectory(Paths.Data);
            return new Settings(Path.Combine(Paths.Data, "dim-" + Guid.NewGuid().ToString("N") + ".ini"));
        }

        static void Test_the_saver_dims_and_brings_your_brightness_back()
        {
            foreach (string copies in new string[] { "at once", "late", "never" })
            {
                string when = " (Windows copies " + copies + ")";
                Settings s = NewSettings();
                FakeScreen f = new FakeScreen();
                f.Copies = copies;
                Is(!f.New(s).Known, "nothing known at first" + when);
                f.D.Begin();
                f.Power(false, 40);
                Same(70L, f.Shown, "turned on while plugged in, nothing changes" + when);
                Same(0, f.Puts, "or is written" + when);
                for (int i = 0; i < 3; i++)
                {
                    f.Power(true, 40);
                    Same(40L, f.Shown, "dims when unplugged" + when);
                    Same(70, f.D.Usual, "remembers yours" + when);
                    f.Power(false, 40);
                    Same(70L, f.Shown, "yours comes back when plugged in" + when);
                }
                f.ByHand(85);
                f.Looks(5);
                f.Power(true, 40);
                Same(40L, f.Shown, "turned up while plugged in, still dims" + when);
                f.Power(false, 40);
                Same(85L, f.Shown, "and the new one comes back" + when);
                f.Power(true, 40);
                f.ByHand(60);
                f.D.Apply(true, 40); // woken from sleep, or another setting changed
                f.Looks(5);
                Same(60L, f.Shown, "changed by hand on battery, it's left alone" + when);
                f.Power(false, 40);
                Same(85L, f.Shown, "until you plug in" + when);
                f.Power(true, 40);
                Same(40L, f.Shown, "and the next time you unplug it dims again" + when);
                f.Power(false, 40, 1);
                f.Power(true, 40, 1);
                f.Power(false, 40);
                Same(85L, f.Shown, "in, out and in again within seconds" + when);
                f.Power(true, 40);
                Same(85, f.D.Usual, "for your own plan when the saver is turned off" + when);
                f.D.End();
                Same(0, s.Number("saver.screen_was", -1, -1, 100), "nothing left behind" + when);
            }
        }

        static void Test_when_the_saver_leaves_the_screen_alone()
        {
            FakeScreen f = new FakeScreen();
            f.New(NewSettings()).Begin();
            f.ByHand(30);
            f.Power(true, 40);
            Same(30L, f.Shown, "never brighter than you had it");
            f.Power(false, 40);
            Same(30L, f.Shown, "nor when plugged in");
            Same(0, f.Puts, "nothing written");
            f.ByHand(70);
            f.Power(true, 0);
            Same(70L, f.Shown, "0 leaves it alone");
            f.D.Apply(true, 50);
            Same(50L, f.Shown, "setting changed on battery");
            f.D.Apply(true, 35);
            Same(35L, f.Shown, "and again");
            f.D.Apply(true, 60);
            Same(60L, f.Shown, "and back up");
            f.D.Apply(true, 0);
            Same(70L, f.Shown, "and to 0, which undims it");
            f.D.Apply(false, 40);
            f.Looks(5);
            f.Power(true, 40, 1);
            f.ByHand(50);
            f.Looks(1);
            f.ByHand(70);
            f.Looks(5);
            Same(70L, f.Shown, "turned up by hand straight after unplugging");
            f = new FakeScreen();
            f.New(NewSettings()).Begin();
            f.Mains = f.Battery = -1;
            f.Power(false, 40);
            int puts = f.Puts;
            f.Power(true, 40);
            Same(puts, f.Puts, "no brightness setting on this PC");
        }

        static void Test_the_screen_after_a_restart()
        {
            Settings s = NewSettings();
            FakeScreen f = new FakeScreen();
            f.New(s).Begin();
            f.Power(true, 40);
            f.ByHand(55);
            f.New(new Settings(s.FilePath)); // GpuSnooze restarted
            f.D.Apply(true, 40);
            f.Looks(5);
            Same(55L, f.Shown, "still on battery: left alone");
            f.New(new Settings(s.FilePath));
            f.Power(false, 40);
            Same(70L, f.Shown, "plugged in: yours comes back");

            // 0.9.0 dimmed the screen without noting what it was.
            s = NewSettings();
            f = new FakeScreen();
            f.ByHand(40);
            f.New(s).Adopt(40, 70);
            f.Power(false, 40);
            Same(70L, f.Shown, "from 0.9.0, plugged in and stuck at 40%: your plan's 70% comes back");
            s = NewSettings();
            f = new FakeScreen();
            f.ByHand(40);
            f.New(s).Adopt(40, 70);
            f.Power(true, 40);
            Same(40L, f.Shown, "from 0.9.0, on battery: still dimmed");
            f.Power(false, 40);
            Same(70L, f.Shown, "and yours comes back on plugging in");
            s = NewSettings();
            f = new FakeScreen();
            f.ByHand(90);
            f.New(s).Adopt(40, 70);
            f.Power(false, 40);
            Same(90L, f.Shown, "from 0.9.0, but you'd changed it: left alone");
            f.D.Adopt(90, 100);
            Same(90, f.D.Usual, "only ever done once");
            s = NewSettings();
            f = new FakeScreen();
            f.ByHand(55);
            f.New(s).Adopt(40, 70);
            f.Power(false, 40);
            Same(55L, f.Shown, "or changed it to something lower than your plan's");
        }

        static void Test_the_screen_is_not_dimmed_if_yours_cannot_be_saved()
        {
            Settings s = NewSettings();
            FakeScreen f = new FakeScreen();
            f.New(s).Begin();
            using (File.Open(s.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) f.Power(true, 40);
            Same(70L, f.Shown, "left as it was");
        }

        // Real power plans, but never the one in use.
        static void PowerPlans()
        {
            Guid a = Guid.NewGuid(), b = Guid.NewGuid(), active = PowerPlan.Active();
            try
            {
                Same(0u, PowerPlan.Duplicate(active, a), "copy");
                Same(0u, PowerPlan.Duplicate(active, b), "second copy");
                PowerPlan.Rename(a, "GpuSnooze test");
                Same("GpuSnooze test", PowerPlan.Name(a), "name");
                PowerPlan.Describe(a, Saver.Note(b));
                Same(b, Saver.InNote(PowerPlan.Description(a)), "note");
                Is(PowerPlan.Settings(a).Count > 20, "settings listed: " + PowerPlan.Settings(a).Count);
                Same(0, PowerPlan.CarryOver(a, b, delegate { return false; }), "copies are the same");
                PowerPlan.WriteBattery(a, PowerPlan.SubSleep, PowerPlan.SleepAfter, 1234);
                PowerPlan.WriteBattery(a, PowerPlan.SubVideo, PowerPlan.ScreenOff, 567);
                Same(1, PowerPlan.CarryOver(a, b, delegate(Guid s, bool battery, long v) { return s == PowerPlan.ScreenOff; }), "one carried over, one skipped");
                Same(1234L, PowerPlan.Read(b, PowerPlan.SubSleep, PowerPlan.SleepAfter, true), "the right one");
                Is(PowerPlan.Read(b, PowerPlan.SubVideo, PowerPlan.ScreenOff, true) != 567, "and not the other");
                if (PowerPlan.Read(b, PowerPlan.SubVideo, PowerPlan.Brightness, false) >= 0)
                {
                    PowerPlan.Write(b, PowerPlan.SubVideo, PowerPlan.Brightness, false, 70);
                    PowerPlan.Write(b, PowerPlan.SubVideo, PowerPlan.Brightness, true, 70);
                    Is(!Saver.SetScreen(b, 70), "brightness already right");
                    Is(!Saver.SetScreen(b, -1), "brightness unknown");
                    Is(Saver.SetScreen(b, 85), "brightness changed");
                    Same(85L, PowerPlan.Read(b, PowerPlan.SubVideo, PowerPlan.Brightness, false), "plugged in");
                    Same(85L, PowerPlan.Read(b, PowerPlan.SubVideo, PowerPlan.Brightness, true), "and on battery, since they were the same");
                    PowerPlan.Write(b, PowerPlan.SubVideo, PowerPlan.Brightness, true, 25);
                    Saver.SetScreen(b, 60);
                    Same(25L, PowerPlan.Read(b, PowerPlan.SubVideo, PowerPlan.Brightness, true), "but not if they were different");
                }
                else Console.WriteLine("  (no brightness setting on this PC, so that part was skipped)");
                Same(active, PowerPlan.Active(), "your plan wasn't touched");
            }
            finally { PowerPlan.Delete(a); PowerPlan.Delete(b); }
            Same(null, PowerPlan.Name(a), "deleted");
            Same(null, PowerPlan.Name(b), "deleted");
        }

        static void Test_starting_with_windows()
        {
            using (new FakeRegistry())
            {
                Is(!Startup.SelfOn(@"C:\x\GpuSnooze.exe"), "off");
                Startup.SetSelf(@"C:\x\GpuSnooze.exe", true);
                Is(Startup.SelfOn(@"C:\x\GpuSnooze.exe"), "on");
                Same("\"C:\\x\\GpuSnooze.exe\" --tray", Startup.List()[0].Command, "starts quietly");
                Startup.SetSelf(@"C:\x\GpuSnooze.exe", false);
                Same(0, Startup.List().Count, "gone");
            }
        }

        // ---------- keyboard ----------
        static void Test_key_colours()
        {
            List<KeyValuePair<string, string>> k = new List<KeyValuePair<string, string>>();
            k.Add(new KeyValuePair<string, string>("all", "#010203"));
            k.Add(new KeyValuePair<string, string>("W a", "#00FF00"));
            k.Add(new KeyValuePair<string, string>("nosuchkey", "#FF0000"));
            k.Add(new KeyValuePair<string, string>("s", "green"));
            byte[,,] f = KeyLights.BuildFrame(k);
            int[] w = RazerKeyboard.KeyCells["w"][0], a = RazerKeyboard.KeyCells["a"][0], s = RazerKeyboard.KeyCells["s"][0];
            Same((byte)255, f[w[0], w[1], 1], "W green");
            Same((byte)255, f[a[0], a[1], 1], "A green");
            Same((byte)2, f[s[0], s[1], 1], "S keeps the colour for all, since 'green' isn't one");
            byte r, g, b;
            Is(!KeyLights.ParseColour("#12345", out r, out g, out b), "five digits");
            Is(!KeyLights.ParseColour("#-12345", out r, out g, out b), "minus sign");
        }

        // ---------- summaries ----------
        static void Test_battery_summary()
        {
            DateTime now = new DateTime(2026, 1, 6, 12, 0, 0);
            List<Minute> ms = new List<Minute>();
            for (int i = 0; i < 180; i++)
            {
                Minute m = new Minute();
                m.T = now.AddMinutes(i - 180);
                m.Battery = i >= 60;
                m.Watts = i >= 60 ? 10 : double.NaN;
                m.Wakes = i % 30 == 0 ? 1 : 0;
                m.AwakeSeconds = m.Wakes * 4;
                ms.Add(m);
            }
            View v = new View();
            v.FullWh = 60;
            v.OnBattery = true;
            v.RemainWh = 30;
            Monitor.Summarise(v, ms, null, double.NaN, now);
            Same(7200.0, v.SinceUnplugged.Seconds, "time since unplugged");
            Same(now.AddHours(-2), v.SinceUnplugged.From, "unplugged at");
            Same(4, v.SinceUnplugged.Wakes, "wakes since");
            Same(10.0, v.SinceUnplugged.AvgWatts, "average");
            Same(6.0, v.HoursFromFull(v.SinceUnplugged.AvgWatts), "from full");
            Same(3.0, v.HoursLeft, "left");
            Same(2.0, v.Today.WakesPerHour, "wakes an hour");
            Same(1, v.Days.Count, "days");
        }

        static void Test_wording()
        {
            Same("45 s", Fmt.Dur(45), "seconds");
            Same("1 min", Fmt.Dur(59.6), "rounds up");
            Same("2 h 05 min", Fmt.Dur(7500), "hours");
            Same("1 wake", Fmt.Count(1, "wake", "wakes"), "one");
        }
    }
}
