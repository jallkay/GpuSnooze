// Tests for the pop-ups about apps: what's worth asking about, when, and closing politely.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Microsoft.Win32;

namespace GpuSnooze
{
    static partial class Tests
    {
        // ---------- naming ----------
        static AppInfo Named(string process, string path, string product, string company) { return AppInfo.From(process, path, product, product, company); }

        static void Test_what_counts_as_an_app()
        {
            string pf = @"C:\Program Files\";
            Same("Zoom", Named("Zoom", pf + @"Zoom\bin\Zoom.exe", "Zoom", "Zoom Communications, Inc.").Label, "plain");
            Same("Logi Options+", Named("logioptionsplus_agent", pf + @"LogiOptionsPlus\a.exe", "Logi Options+ Agent", "Logitech, Inc.").Label, "'Agent' dropped");
            Same("WhatsApp", Named("WhatsApp.Root", pf + @"WindowsApps\x\WhatsApp.Root.exe", "WhatsApp.Root", "WhatsApp.Root").Label, "'.Root' dropped");
            Same("Google Chrome", Named("chrome", pf + @"Google\chrome.exe", "Google Chrome", "Google LLC").Label, "known name");
            Same("PodPC", Named("PodPC", pf + @"PodPC\PodPC.exe", null, null).Label, "no details in the exe");
            Same("Thing", Named("Thing", pf + @"T\Thing.exe", "Microsoft\\Something", "Microsoft").Label, "odd product name");
            Same("Foo", Named("foo", pf + @"F\foo.exe", "Foo®™", "Foo").Label, "trade marks dropped");
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            Same(null, Named("notepad", win + @"\System32\notepad.exe", "Notepad", "Microsoft"), "in the Windows folder");
            Same(null, Named("WidgetBoard", pf + @"WindowsApps\w\WidgetBoard.exe", "Microsoft® Windows® Operating System", "Microsoft Corporation"), "part of Windows kept elsewhere");
            Same(null, Named("XboxService", pf + @"G\XboxService.exe", "Microsoft® Windows® GameInput", "Windows (R) Win 7 DDK provider"), "a Windows component");
            Same(null, Named("secret", null, null, null), "path can't be read");
            foreach (string p in new string[] { "bash", "python", "cmd", "conhost", "updater", "node" }) Same(null, Named(p, pf + @"X\" + p + ".exe", "X", "X"), p);
        }

        static void Test_apps_it_never_offers_to_close()
        {
            string p = @"C:\Program Files\X\x.exe";
            foreach (string s in new string[] { "Tailscale", "Surfshark", "Citrix Workspace", "iCloud for Windows", "Google Drive", "Microsoft OneDrive", "1Password", "Bitdefender Agent", "NordVPN VPN", "Remote Desktop", "AnyDesk", "NVDA" })
                Is(Named("x", p, s, "").Protected, s);
            Is(Named("x", p, "Audio Console", "Realtek Semiconductor").Protected, "by who made it");
            Is(Named("x", p, "Armoury Crate", "ASUSTeK").Protected, "laptop maker's own");
            foreach (string s in new string[] { "Zoom", "IntelliJ IDEA", "Spotify", "Microsoft Edge", "Logi Options+", "Dropzone", "Boxcryptor Notes", "Slack", "Steam", "ChatGPT Classic" })
                Is(!Named("x", p, s, s).Protected, s + " can be offered");
        }

        // ---------- what's worth asking about ----------
        // Made-up programs, seen every ten seconds as the engine does.
        class AppBench
        {
            public readonly Settings S = NewSettings();
            public AppWatch W;
            public DateTime Now = T0;
            public bool Battery = true;
            public long FrontPid = 1000;
            public double Draw = 8.8, Remain = 41.5;
            public int Asked;
            readonly Dictionary<long, string[]> apps = new Dictionary<long, string[]>(); // process, app, protected
            readonly Dictionary<long, long> cpu = new Dictionary<long, long>(), parents = new Dictionary<long, long>();
            public readonly Dictionary<long, double> Cores = new Dictionary<long, double>();
            public double Up;

            public AppBench() { New(); Put(1000, "Word", "Word", 0.02); }

            public void New()
            {
                W = new AppWatch(S);
                W.Identify = delegate(string process, long pid)
                {
                    string[] a;
                    if (!apps.TryGetValue(pid, out a) || a[1] == null) return null;
                    AppInfo i = new AppInfo();
                    i.Label = a[1]; i.Protected = a[2] != null;
                    return i;
                };
            }

            public void Put(long pid, string process, string app, double cores) { Put(pid, process, app, cores, 4, false); }

            public void Put(long pid, string process, string app, double cores, long parent, bool keep)
            {
                apps[pid] = new string[] { process, app, keep ? "keep" : null };
                cpu[pid] = 0; parents[pid] = parent; Cores[pid] = cores;
            }

            public void Gone(long pid) { apps.Remove(pid); }

            public Dictionary<long, ProcInfo> Snap()
            {
                Dictionary<long, ProcInfo> d = new Dictionary<long, ProcInfo>();
                foreach (KeyValuePair<long, string[]> kv in apps)
                {
                    ProcInfo p = new ProcInfo();
                    p.Name = kv.Value[0]; p.Cpu = cpu[kv.Key]; p.Created = kv.Key; p.Parent = parents[kv.Key];
                    d[kv.Key] = p;
                }
                return d;
            }

            // The first pop-up in this time, or null. It's then taken as shown.
            public Offer Minutes(double minutes)
            {
                Offer first = null;
                for (int i = 0; i < minutes * 6; i++)
                {
                    Up += 10; Now = Now.AddSeconds(10);
                    foreach (long pid in new List<long>(apps.Keys)) cpu[pid] += (long)(Cores[pid] * 10 * 1e7);
                    Dictionary<long, ProcInfo> s = Snap();
                    W.Front(FrontPid, s);
                    W.Add(Up, s, Battery);
                    Offer o = W.Decide(Now, Draw, Remain);
                    if (o == null) continue;
                    Asked++;
                    W.Asked();
                    if (first == null) first = o;
                }
                return first;
            }
        }

        static void Test_an_app_working_hard_in_the_background()
        {
            AppBench b = new AppBench();
            b.Put(2000, "msedge", "Microsoft Edge", 0.15);
            b.Put(2001, "msedge", "Microsoft Edge", 0.11, 2000, false);
            Same(null, b.Minutes(9.5), "not before ten minutes");
            Offer o = b.Minutes(3);
            Is(o != null && o.Busy, "then it asks");
            Same(1, o.Apps.Count, "about one app");
            Same("microsoft edge", o.Apps[0].Key, "the right one, both its processes together");
            Is(Math.Abs(o.Apps[0].Cores - 0.26) < 0.02, "using " + o.Apps[0].Cores);
            Is(!o.MoreThanUsual, "nothing known about what's usual yet");
            Is(double.IsNaN(o.Apps[0].Watts), "no watts until they've been measured here");
            Same(null, b.Minutes(55), "once an hour at most");
            Is(b.Minutes(10) != null, "and again after that");

            b = new AppBench();
            b.Put(2000, "msedge", "Microsoft Edge", 0.26);
            b.FrontPid = 2000;
            Same(null, b.Minutes(120), "never about the app you're using");
            b.FrontPid = 1000;
            Same(null, b.Minutes(9), "or were using a few minutes ago");
            Is(b.Minutes(3) != null, "only once you've left it");

            b = new AppBench();
            b.Battery = false;
            b.Put(2000, "msedge", "Microsoft Edge", 0.9);
            Same(null, b.Minutes(120), "never when plugged in");
            b.Battery = true;
            Same(null, b.Minutes(9), "nor straight after unplugging");
            Is(b.Minutes(3) != null, "ten minutes after");

            b = new AppBench();
            b.Put(2000, "msedge", "Microsoft Edge", 0.15);
            Same(null, b.Minutes(40), "15% of a core isn't a lot");
            b.S.Set("apps.busy_percent", 10);
            Is(b.Minutes(3) != null, "unless you've asked for that");

            b = new AppBench();
            b.Put(2000, "msedge", "Microsoft Edge", 0.9);
            b.Minutes(8);
            b.Cores[2000] = 0;
            Same(null, b.Minutes(20), "it stopped by itself");

            b = new AppBench();
            b.S.Set("notify.busy", false);
            b.S.Set("notify.unused", false);
            b.Put(2000, "msedge", "Microsoft Edge", 0.9);
            Same(null, b.Minutes(120), "switched off");
        }

        static void Test_more_than_usual()
        {
            AppBench b = new AppBench();
            b.S.Set("notify.unused", false);
            b.Put(2000, "Sync", "Sync", 0.08);
            Same(null, b.Minutes(100), "an ordinary hour and a half");
            b.Cores[2000] = 0.5;
            Offer o = b.Minutes(12);
            Is(o != null && o.MoreThanUsual, "six times its usual");
            Same("Sync is using more power than usual", o.Title, "title");
            b = new AppBench();
            b.S.Set("notify.unused", false);
            b.S.Set("apps.never", "sync");
            b.Put(2000, "Sync", "Sync", 0.3);
            Same(null, b.Minutes(100), "never ask");
            b.S.Set("apps.never", "");
            o = b.Minutes(1);
            Is(o != null && !o.MoreThanUsual, "always this busy, so a lot but not more than usual");
            b.W.Quieten(new string[] { "sync" }, b.Now.AddHours(4));
            Same(null, b.Minutes(235), "not now: left for four hours");
            Is(b.Minutes(10) != null, "then asked again");
        }

        static void Test_apps_that_have_gone_unused()
        {
            AppBench b = new AppBench();
            b.Put(2000, "Zoom", "Zoom", 0.05);
            b.Put(3000, "Logi", "Logi Options+", 0.08);
            b.Put(4000, "Tail", "Tailscale", 0.09, 4, true);
            b.Put(5000, "Idle", "Idle thing", 0.002);
            Same(null, b.Minutes(59), "not within the hour");
            Offer o = b.Minutes(3);
            Is(o != null && !o.Busy, "then it asks");
            Same("logi options+,zoom", string.Join(",", o.Apps.ConvertAll(delegate(OfferedApp a) { return a.Key; }).ToArray()), "the ones that cost something, biggest first, and never the VPN");
            Same("You haven't used these 2 apps for a while", o.Title, "title");

            b = new AppBench();
            b.Put(2000, "Zoom", "Zoom", 0.05);
            Same(null, b.Minutes(300), "too little to interrupt you for");
            b = new AppBench();
            b.Put(2000, "Zoom", "Zoom", 0.12);
            for (int i = 0; i < 6; i++) { b.FrontPid = 2000; Same(null, b.Minutes(1), "used now and then"); b.FrontPid = 1000; Same(null, b.Minutes(50), "so left alone"); }
            b.Gone(2000);
            Same(null, b.Minutes(100), "closed already");

            b = new AppBench();
            for (int i = 0; i < 9; i++) b.Put(2000 + i, "A" + i, "App " + i, 0.05);
            Same(6, b.Minutes(70).Apps.Count, "no more than six in one go");
        }

        static void Test_whose_process_it_is()
        {
            AppBench b = new AppBench();
            b.Put(2000, "bash", null, 0);
            b.Put(2001, "ffmpeg", "ffmpeg", 0.9, 2000, false);
            Same(null, b.Minutes(100), "a job run from a command line is left alone");
            b = new AppBench();
            b.Put(2000, "olk", "Outlook", 0.01);
            b.Put(2001, "msedgewebview2", "wrong", 0.2, 2000, false);
            b.Put(2002, "msedgewebview2", "wrong", 0.2, 2001, false);
            Offer o = b.Minutes(12);
            Same("outlook", o == null ? null : o.Apps[0].Key, "a web view counts towards the app that opened it");
            Is(o != null && Math.Abs(o.Apps[0].Cores - 0.41) < 0.03, "all of it");
            b = new AppBench();
            b.Put(2000, "a", "Loop", 0.3, 2001, false);
            b.Put(2001, "b", "Loop", 0.3, 2000, false);
            Is(b.Minutes(12) != null, "parents in a loop don't hang it");
        }

        static void Test_sleep_starts_the_ten_minutes_again()
        {
            AppBench b = new AppBench();
            b.Put(2000, "msedge", "Microsoft Edge", 0.4);
            b.Minutes(8);
            b.Up += 7200; b.Now = b.Now.AddHours(2);
            Same(null, b.Minutes(9), "asleep doesn't count");
            Is(b.Minutes(3) != null, "ten minutes awake does");
        }

        static void Test_what_is_kept_between_runs()
        {
            AppBench b = new AppBench();
            b.S.Set("notify.unused", false);
            b.Put(2000, "Sync", "Sync, \"the\" app", 0.08);
            b.Minutes(100);
            for (int i = 0; i < 60; i++) b.W.Model.Add(0.5 + i % 10 * 0.2, 5.2 + 2.2 * (0.5 + i % 10 * 0.2));
            b.W.Quieten(new string[] { "word" }, DateTime.Now.AddHours(4));
            List<string> saved = b.W.Save();
            List<string[]> rows = saved.GetRange(1, saved.Count - 1).ConvertAll(delegate(string l) { return Csv.Split(l); });
            b.New();
            b.W.Load(rows);
            Is(Math.Abs(b.W.Model.PerCore - 2.2) < 0.01, "watts for a busy core: " + b.W.Model.PerCore);
            b.Cores[2000] = 0.5;
            Offer o = b.Minutes(12);
            Is(o != null && o.MoreThanUsual, "what's usual");
            Is(!double.IsNaN(o.Apps[0].Watts), "so it can say how many watts");
            b.W.Load(new List<string[]> { new string[0], new string[] { "x" }, new string[] { "x", "y", "z", "" }, new string[] { "(power model)", "a", "b", "c", "d", "e" }, new string[] { "z", "-5", "1", "" } });
            Is(b.W.Model.PerCore > 2, "damaged lines are passed over");
        }

        static void Test_the_cost_of_a_busy_core()
        {
            PowerModel m = new PowerModel();
            Random r = new Random(4);
            for (int i = 0; i < 44; i++) m.Add(1 + r.NextDouble(), 7);
            Is(double.IsNaN(m.PerCore), "not enough to go on");
            m = new PowerModel();
            for (int i = 0; i < 500; i++) m.Add(1.2, 7 + r.NextDouble());
            Is(double.IsNaN(m.PerCore), "always equally busy, so there's nothing to learn from");
            m = new PowerModel();
            for (int i = 0; i < 9000; i++) { double c = 0.4 + 2 * r.NextDouble(); m.Add(c, 5.2 + 2.2 * c + (r.NextDouble() - 0.5) * 3); }
            Is(Math.Abs(m.PerCore - 2.2) < 0.15, "found among the noise: " + m.PerCore);
            m = new PowerModel();
            for (int i = 0; i < 100; i++) m.Add(i % 10 * 0.2, 9 - i % 10 * 0.2);
            Is(double.IsNaN(m.PerCore), "less power when busier can't be right");
            m.Add(double.NaN, 5); m.Add(1, double.NaN); m.Add(1, 500);
            Same("100", m.Save().Split(',')[0], "bad readings are left out");
        }

        // ---------- wording ----------
        static void Test_what_the_pop_up_says()
        {
            Offer o = new Offer();
            o.Busy = true; o.DrawNow = 8.8; o.RemainWh = 41.5;
            o.Apps.Add(Pictures.App("Edge", 0.26, 0.5, 2, false));
            Same("Edge is using a lot of power", o.Title, "title");
            Same("It's been working in the background for 10 minutes, using 26% of a processor core, or about 0.5 W.", o.Text, "text");
            Same("Closing it should save about 0.5 W, or roughly 15 more minutes on this charge.", o.Gain(new string[] { "edge" }), "gain");
            o.Apps[0].Watts = double.NaN;
            Same("Closing it would free up 26% of a processor core.", o.Gain(new string[] { "edge" }), "watts not known");
            o.Apps[0].Watts = 0.03;
            Same("Closing it should save about 0.1 W.", o.Gain(new string[] { "edge" }), "too few minutes to mention");
            Same("Nothing is ticked.", o.Gain(new string[0]), "nothing ticked");
            Same("not used for over an hour", Offer.Unused(3700), "hour");
            Same("not used for about 3 hours", Offer.Unused(3 * 3600), "hours");
            Same("not used for 20 min", Offer.Unused(1200), "minutes");
            o = new Offer();
            o.Apps.Add(Pictures.App("A", 0.1, 0.2, 2, false)); o.Apps.Add(Pictures.App("B", 0.1, 0.2, 2, false)); o.Apps.Add(Pictures.App("C", 0.1, 0.2, 2, false));
            Dictionary<string, Outcome> r = new Dictionary<string, Outcome>();
            r["a"] = r["b"] = r["c"] = Outcome.Closed;
            Same("Closed A, B and C.", Popup.Summary(o, r), "all closed");
            r["b"] = Outcome.Asking; r["c"] = Outcome.StillRunning;
            Same("Closed A. B still has a window open. It may be asking you about saving. C is still running. If you want it closed, right-click its icon by the clock.", Popup.Summary(o, r), "one of each");
        }

        // ---------- in use? ----------
        static void Test_apps_making_sound_or_recording_are_in_use()
        {
            Is(Monitor.SameProgram(@"C:\Users\x\AppData\Roaming\Zoom\bin\Zoom.exe", @"c:\users\X\AppData\Roaming\Zoom\bin\zoom.exe"), "desktop program");
            Is(!Monitor.SameProgram(@"C:\a\Zoom.exe", @"C:\b\Zoom.exe"), "another copy");
            Is(Monitor.SameProgram(@"C:\Program Files\WindowsApps\MSTeams_24.1_x64__8wekyb3d8bbwe\ms-teams.exe", "MSTeams_8wekyb3d8bbwe"), "store app");
            Is(!Monitor.SameProgram(@"C:\Program Files\WindowsApps\MSTeamsOther_24.1_x64__8wekyb3d8bbwe\x.exe", "MSTeams_8wekyb3d8bbwe"), "another store app");
            using (new FakeRegistry())
            {
                const string at = @"Consent\";
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(at + @"microphone\NonPackaged\C:#Apps#Zoom.exe")) { k.SetValue("LastUsedTimeStart", 5L, RegistryValueKind.QWord); k.SetValue("LastUsedTimeStop", 0L, RegistryValueKind.QWord); }
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(at + @"webcam\Camera_8we")) { k.SetValue("LastUsedTimeStart", 5L, RegistryValueKind.QWord); k.SetValue("LastUsedTimeStop", 9L, RegistryValueKind.QWord); }
                Same(@"C:\Apps\Zoom.exe", string.Join("|", InUse.Recording(Registry.CurrentUser, at).ToArray()), "using the microphone now; the camera app has finished");
            }

            Bench b = new Bench();
            b.Start(900000, "Zoom", 1, T0.AddHours(-1));
            b.Go(2);
            b.M.Apps.Identify = delegate(string process, long pid) { AppInfo a = new AppInfo(); a.Label = process; return a; };
            int asked = 0, tooSoon = 0;
            b.M.Ask = delegate { asked++; };
            b.M.Recording = delegate { return new List<string>(); };
            b.M.CanInterrupt = delegate { return false; };
            b.M.Sounding = delegate { tooSoon++; return new List<long>(); };
            Func<Offer> zoom = delegate { Offer o = new Offer(); o.Busy = true; o.Apps.Add(Pictures.App("Zoom", 0.3, 0.6, 2, false)); return o; };
            b.M.Consider(zoom());
            Same(0, asked, "someone's watching a film, or isn't there");
            Same(0, tooSoon, "so nothing else is looked at");
            b.M.CanInterrupt = delegate { return true; };
            b.M.Sounding = delegate { return null; };
            b.M.Consider(zoom());
            Same(0, asked, "can't tell what's playing, so it doesn't ask");
            b.M.Sounding = delegate { return new List<long> { 900000 }; };
            b.M.Consider(zoom());
            Same(0, asked, "playing sound");
            b.M.Sounding = delegate { return new List<long> { 5 }; };
            b.M.Consider(zoom());
            Same(1, asked, "quiet, so it asks");
        }

        static void Test_never_ask_adds_up()
        {
            Bench b = new Bench();
            b.M.NeverAsk(new List<string> { "zoom" });
            b.M.NeverAsk(new List<string> { "zoom", "logi options+" });
            Same("zoom|logi options+", b.S.Text("apps.never", ""), "each once");
        }

        // ---------- closing, on real windows of its own ----------
        // bin\tests.exe --closing   (about 20 seconds; three small windows appear in the corner of the screen)
        // The apps it closes are its own: see tests\standin. Nothing else is touched.
        static void ClosingForReal()
        {
            test = "closing";
            string exe = Path.Combine(Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName), "standin.exe");
            string[] kinds = { "plain", "saving", "tray", "hidden", "family", "stubborn" };
            Outcome[] want = { Outcome.Closed, Outcome.Asking, Outcome.Closed, Outcome.Closed, Outcome.Closed, Outcome.StillRunning };
            Outcome[] got = new Outcome[kinds.Length];
            bool[] gone = new bool[kinds.Length];
            List<Thread> threads = new List<Thread>();
            for (int i = 0; i < kinds.Length; i++) // all at once, to save time
            {
                int n = i;
                Thread t = new Thread(delegate()
                {
                    using (Process p = Process.Start(new ProcessStartInfo(exe, kinds[n]) { UseShellExecute = false }))
                    {
                        p.WaitForInputIdle(10000);
                        for (int k = 0; k < 40 && n < 3; k++) { p.Refresh(); if (p.MainWindowHandle != IntPtr.Zero) break; Thread.Sleep(250); }
                        Thread.Sleep(500);
                        ProcSnapshot s = new ProcSnapshot();
                        got[n] = Closer.Close(delegate
                        {
                            Dictionary<long, ProcInfo> mine = new Dictionary<long, ProcInfo>(), all = s.Take();
                            foreach (KeyValuePair<long, ProcInfo> kv in all) if (kv.Key == p.Id || (kv.Value.Parent == p.Id && kv.Value.Name == "standin")) mine[kv.Key] = kv.Value;
                            return mine;
                        }, 3000);
                        gone[n] = p.HasExited;
                        if (!p.HasExited) p.Kill(); // started here
                    }
                });
                t.Start();
                threads.Add(t);
            }
            foreach (Thread t in threads) t.Join();
            for (int i = 0; i < kinds.Length; i++)
            {
                Same(want[i], got[i], kinds[i]);
                Same(want[i] == Outcome.Closed, gone[i], kinds[i] + (want[i] == Outcome.Closed ? " really has gone" : " is never forced"));
            }
            List<long> sounding = InUse.Sounding();
            Console.WriteLine("  playing sound now: " + (sounding == null ? "can't tell" : Fmt.Count(sounding.Count, "program", "programs")) + "; recording: " + InUse.Recording().Count);
        }
    }
}
