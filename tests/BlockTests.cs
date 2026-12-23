// Tests for keeping apps off the NVIDIA GPU. The helper's loop is run for real, on files and signals of the tests' own.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace GpuSnooze
{
    static partial class Tests
    {
        static void Test_when_the_block_is_held()
        {
            BlockRules r = new BlockRules();
            Is(!r.Hold(0, true, true, false), "not until it's been asleep a while");
            Is(!r.Hold(4, true, true, false), "still not");
            Is(r.Hold(5.1, true, true, false), "asleep for five seconds");
            Is(r.Hold(6, true, true, true), "a wake that gets through doesn't end it");
            Is(r.Hold(10, true, true, false), "nor when it sleeps again");
            Is(r.Hold(20, true, true, true) && r.Hold(39, true, true, true), "awake again, for 19 seconds");
            Is(!r.Hold(40.5, true, true, true), "awake for 20: something needs it, so it lets go");
            Is(!r.Hold(300, true, true, true), "for as long as that lasts");
            Is(!r.Hold(301, true, true, false) && r.Hold(306.5, true, true, false), "then starts again");
            Is(!r.Hold(307, true, false, false), "plugged in: at once");
            r = new BlockRules();
            r.Hold(0, true, true, false); Is(r.Hold(6, true, true, false), "held");
            Is(!r.Hold(6.1, false, true, false), "allowed: at once");
            r = new BlockRules();
            for (int i = 0; i < 1000; i++) if (r.Hold(i, true, true, true)) Is(false, "never while the GPU is in use, or can't be read");
        }

        // The helper itself, with a made-up driver file.
        static void Test_the_helper_holds_and_lets_go()
        {
            Directory.CreateDirectory(Paths.Data);
            string file = Path.Combine(Paths.Data, "driver-" + Guid.NewGuid().ToString("N") + ".dll"), id = Guid.NewGuid().ToString("N");
            File.WriteAllText(file, "x");
            List<string> files = new List<string> { file };
            string want = Block.WantName, nudge = Block.NudgeName;
            Block.WantName = "Local\\BladeBattery-test-" + id; Block.NudgeName = Block.WantName + "-n";
            bool battery = true, awake = false, stop = false;
            Exception crash = null;
            Thread t = new Thread(delegate() { try { Block.Loop(delegate { return battery; }, delegate { return awake; }, delegate { return files; }, delegate { return stop; }, 50, 100); } catch (Exception ex) { crash = ex; } });
            Func<bool, int, bool> becomes = delegate(bool held, int ms) { Stopwatch w = Stopwatch.StartNew(); while (w.ElapsedMilliseconds < ms) { if (Block.IsHeld(files) == held) return true; Thread.Sleep(20); } return false; };
            Func<bool> opens = delegate { try { using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) return true; } catch (IOException) { return false; } };
            try
            {
                t.Start();
                Thread.Sleep(5600);
                Is(opens(), "nobody has asked, so nothing is held");
                Block.Request app = new Block.Request();
                app.On = true;
                Is(becomes(true, 7000), "asked: held");
                Is(!opens(), "so another program can't load it");
                Stopwatch w = Stopwatch.StartNew();
                app.On = false;
                Is(becomes(false, 2000), "allowed: let go");
                Is(w.ElapsedMilliseconds < 400, "quickly, before a game has chosen its graphics: " + w.ElapsedMilliseconds + " ms");
                app.On = true;
                Is(becomes(true, 7000), "held again");
                battery = false;
                Is(becomes(false, 2000), "plugged in: let go");
                battery = true;
                Is(becomes(true, 7000), "unplugged: held");
                app.Dispose();
                Is(becomes(false, 2000), "the app has closed or crashed: let go");
                Is(opens(), "and the file can be used again");
                app = new Block.Request();
                app.On = true;
                Is(becomes(true, 7000), "the app is back: held");
                app.On = false;
                Is(becomes(false, 2000), "let go");
                using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    app.On = true;
                    Thread.Sleep(5600); // the moment it would be held, another program is reading it
                }
                Is(becomes(true, 1000), "tried again, and held as soon as it's free");
                stop = true;
                Is(becomes(false, 2000), "the helper is stopped: let go");
                app.Dispose();
            }
            finally { stop = true; t.Join(3000); Block.WantName = want; Block.NudgeName = nudge; }
            Same(null, crash, "no errors");
        }

        class GuardBench
        {
            public readonly Settings S = NewSettings();
            public readonly GpuGuard G;
            public readonly Dictionary<long, ProcInfo> Procs = new Dictionary<long, ProcInfo>();
            public readonly Dictionary<long, string> Where = new Dictionary<long, string>();
            public readonly List<string> Asked = new List<string>();
            public bool Battery = true, Installed = true, Nvidia, Other, Sent;
            public long Front;
            public double Up = 1000;

            public GuardBench()
            {
                G = new GpuGuard(S);
                G.Installed = delegate { return Installed; };
                G.Send = delegate(bool on) { Sent = on; };
                G.PathOf = delegate(long pid) { string p; return Where.TryGetValue(pid, out p) ? p : null; };
                G.Prefers = delegate(string p) { return p.Contains("Editor"); };
                G.Ask = delegate(GpuUser u) { Asked.Add(u.Label); };
                Start(1, @"C:\Program Files\Word\word.exe");
                Front = 1;
            }

            public void Start(long pid, string path) { ProcInfo p = new ProcInfo(); p.Name = Path.GetFileNameWithoutExtension(path); p.Created = pid; Procs[pid] = p; Where[pid] = path; }
            public bool Look(double seconds) { Up += seconds; G.Tick(Up, Battery, Procs, Front, Nvidia, Other); return Sent; }
        }

        static void Test_asking_for_the_block()
        {
            GuardBench b = new GuardBench();
            Is(b.Look(1), "on battery");
            b.Battery = false;
            Is(!b.Look(1), "plugged in");
            b.Battery = true; b.Installed = false;
            Is(!b.Look(1), "no helper");
            b.Installed = true; b.S.Set("gpu.block", false);
            Is(!b.Look(1), "switched off");
            b.S.Set("gpu.block", true);
            b.Nvidia = b.Other = true;
            Is(!b.Look(1), "a screen runs on the NVIDIA GPU");
            b.Nvidia = false;
            Is(b.Look(1), "a screen on the built-in graphics is no reason to stop");
            b.Other = false;
            b.G.AllowAll(60);
            Is(!b.Look(1) && !b.Look(3500), "allowed for an hour");
            Is(b.Look(200), "and then not");
            b.G.AllowAll(0);
            Is(!b.Look(90000), "until it's plugged in");
            b.Battery = false; b.Look(1); b.Battery = true;
            Is(b.Look(1), "which ends it");
            b.G.AllowAll(0); b.Look(1); b.G.BlockAgain();
            Is(b.Look(1), "changed your mind");
        }

        static void Test_a_screen_being_plugged_in()
        {
            GuardBench b = new GuardBench();
            b.Look(1);
            b.G.ScreenArrived();
            Is(!b.Look(1), "lets go straight away, in case the screen needs the GPU");
            Is(b.G.RedoScreens, "and has Windows look again");
            b.Other = b.Nvidia = true;
            Is(!b.Look(120), "it does need it");
            b.Other = b.Nvidia = false;
            Is(b.Look(1), "unplugged again");
            b.G.ScreenArrived();
            Is(!b.Look(5), "the laptop's own screen waking up looks the same");
            Is(b.Look(6), "but only for ten seconds");
        }

        static void Test_approved_apps()
        {
            GuardBench b = new GuardBench();
            const string game = @"D:\Steam\steamapps\common\Age of Empires\AoE.exe";
            Same(null, b.G.Allow(game), "allow it");
            Same(null, b.G.Allow(game.ToUpperInvariant()), "twice is the same as once");
            Same(1, b.G.Allowed.Count, "one app");
            Is(b.Look(1), "not open: still blocking");
            Is(b.G.Watching, "and looking out for it");
            b.Start(20, game);
            Is(!b.Look(0.25), "let through as soon as it starts");
            Is(b.G.Status.StartsWith("AoE", StringComparison.Ordinal), "and says why: " + b.G.Status);
            b.Procs.Remove(20);
            Is(b.Look(1), "closed: blocking again");
            b.Start(21, @"C:\Temp\AoE.exe");
            Is(b.Look(1), "another program with the same name isn't let through");
            b.G.Forget(game);
            b.Start(20, game);
            Is(b.Look(1), "no longer allowed");
            Is(b.G.Allow(@"C:\a;b\x.exe") != null, "a name that can't be saved is refused, not mangled");
        }

        static void Test_asking_about_games()
        {
            foreach (string s in new string[] { @"C:\Program Files (x86)\Steam\steamapps\common\Portal 2\portal2.exe", @"D:\Epic Games\Fortnite\FortniteGame\Binaries\Win64\Fortnite.exe", @"C:\XboxGames\Forza\Content\forza.exe" }) Is(GpuGuard.IsGame(s), s);
            foreach (string s in new string[] { @"C:\Program Files (x86)\Steam\steam.exe", @"C:\Program Files (x86)\Epic Games\Launcher\Portal\EpicGamesLauncher.exe", @"D:\Steam\steamapps\common\Game\UnityCrashHandler64.exe", @"D:\Steam\steamapps\common\Game\_CommonRedist\vcredist.exe", @"C:\Program Files\Google\Chrome\chrome.exe" }) Is(!GpuGuard.IsGame(s), "not " + s);
            GuardBench b = new GuardBench();
            b.Look(1);
            Same(0, b.Asked.Count, "Word");
            b.Start(30, @"D:\Steam\steamapps\common\Portal 2\portal2.exe");
            b.Look(1);
            Same(0, b.Asked.Count, "not while it's in the background");
            b.Front = 30; b.Look(1); b.Front = 1; b.Look(1); b.Front = 30; b.Look(1);
            Same("portal2", string.Join(",", b.Asked.ToArray()), "once, when you switch to it");
            b.Start(31, @"C:\Video\Editor.exe"); b.Front = 31; b.Look(1);
            Same(2, b.Asked.Count, "an app you've set to high performance in Windows");
            b.G.NeverAsk(@"C:\Video2\Editor.exe");
            b.Start(32, @"C:\Video2\Editor.exe"); b.Front = 32; b.Look(1);
            Same(2, b.Asked.Count, "never ask");
            b = new GuardBench(); b.Battery = false; b.Start(30, @"D:\Steam\steamapps\common\P\p.exe"); b.Front = 30; b.Look(1);
            Same(0, b.Asked.Count, "never when plugged in");
        }

        static void Test_the_block_helpers_task()
        {
            string xml = Admin.BlockTaskXml(@"C:\Program Files\A & B\h.exe");
            new System.Xml.XmlDocument().LoadXml(xml.Substring(xml.IndexOf("<Task", StringComparison.Ordinal)));
            Is(xml.Contains("A &amp; B") && xml.Contains("<Arguments>--block</Arguments>") && xml.Contains("S-1-5-18") && xml.Contains("PT0S"), "runs the helper, for as long as it's needed");
            Is(!Block.Dir.Equals(Hdmi.Dir, StringComparison.OrdinalIgnoreCase) && !Block.Dir.StartsWith(Hdmi.Dir + "\\", StringComparison.OrdinalIgnoreCase), "in a folder of its own, so neither fix can disturb the other");
            foreach (string f in Block.Files()) Is(Path.IsPathRooted(f) && File.Exists(f) && Path.GetFileName(f).StartsWith("nv", StringComparison.OrdinalIgnoreCase), "an NVIDIA file: " + f);
        }
    }
}
