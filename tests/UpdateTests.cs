// Tests for holding app updates, and for Chrome's Energy Saver.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;

namespace GpuSnooze
{
    static partial class Tests
    {
        static void Test_which_tasks_are_updaters()
        {
            Is(Updates.IsUpdater("ZoomUpdateTaskUser-S-1-5-21-1", @"C:\x\Zoom.exe", "--action=UpdateSchedule", ""), "Zoom");
            Is(Updates.IsUpdater("OneDrive Reporting Task", @"C:\x\OneDriveStandaloneUpdater.exe", "/reporting", "Microsoft Corporation"), "by what it runs");
            Is(Updates.IsUpdater("Software upgrade", "x.exe", "", ""), "upgrade");
            Is(!Updates.IsUpdater("Backup every night", @"C:\x\backup.exe", "", ""), "not an updater");
            Is(!Updates.IsUpdater("HandsFree On", "powershell.exe", "", ""), "your own task");
            foreach (string s in new string[] { "Avast Update", "Bitdefender updater", "Windows Defender Update", "ESET Update", "NordVPN VPN updater", "McAfee Upgrade" }) Is(!Updates.IsUpdater(s, "x.exe", "", ""), s + " is never held");
            Is(!Updates.IsUpdater("Update", @"C:\Program Files\Malwarebytes\u.exe", "", ""), "security software by its folder");
            Is(Updates.IsUpdater("Reset printer update", "x.exe", "", ""), "'reset' isn't ESET");
        }

        static void Test_remembering_how_tasks_were()
        {
            List<HeldTask> l = HeldTask.Read(@"\ZoomUpdate:01|\Folder\One Drive {x}:10");
            Same(2, l.Count, "two");
            Is(!l[0].OnlyMains && l[0].WhenMissed && l[1].OnlyMains && !l[1].WhenMissed, "each with its own settings");
            Same(@"\ZoomUpdate:01|\Folder\One Drive {x}:10", HeldTask.Write(l), "and back again");
            Same(0, HeldTask.Read("").Count, "none");
            Same(0, HeldTask.Read("rubbish|:|x:1|").Count, "damaged");
        }

        static void Test_changing_one_value_in_Chromes_settings()
        {
            string[] files = {
                "{\"os_crypt\":{\"key\":\"abc==\"},\"performance_tuning\":{\"high_efficiency_mode\":{\"state\":2}},\"z\":[1,{\"a\":null}]}",
                "{\"os_crypt\":{\"key\":\"abc==\"}}", "{\"performance_tuning\":{}}", "{}",
                "{\"performance_tuning\":{\"battery_saver_mode\":{\"state\":1},\"x\":true}}",
                "{\"a\":{\"performance_tuning\":{\"battery_saver_mode\":{\"state\":7}}},\"b\":\"\\\"performance_tuning\\\":{ }} \\\\\"}",
                "{ \"performance_tuning\" : { \"battery_saver_mode\" : { \"other\" : 1.5e3 , \"state\" : 0 } } }" };
            int[] was = { -1, -1, -1, -1, 1, -1, 0 };
            for (int i = 0; i < files.Length; i++)
            {
                Same(was[i], ChromeSaver.Get(files[i]), "reads " + files[i]);
                string now = ChromeSaver.With(files[i], 2);
                Same(2, ChromeSaver.Get(now), "sets " + now);
                Is(ChromeSaver.OnlyAdds(files[i], now), "and everything else is untouched");
            }
            Same("{\"os_crypt\":{\"key\":\"abc==\"},\"performance_tuning\":{\"battery_saver_mode\":{\"state\":2},\"high_efficiency_mode\":{\"state\":2}},\"z\":[1,{\"a\":null}]}", ChromeSaver.With(files[0], 2), "put in the right place");
            Is(!ChromeSaver.OnlyAdds(files[0], files[0].Replace("abc==", "abd==")), "would notice a changed key");
            Is(!ChromeSaver.OnlyAdds(files[0], ChromeSaver.With(files[0], 2).Replace("abc==", "abc=")), "or a missing letter");
            Is(!ChromeSaver.OnlyAdds(files[0], "{}"), "or an emptied file");
            foreach (string bad in new string[] { "", "[]", "{", "{\"a\":1", "{\"a\" 1}", "{\"a\":1}x", "{\"a\":\"\\\"}", "{\"a\":{\"b\":1]}", "null" })
            {
                bool threw = false;
                try { ChromeSaver.With(bad, 2); } catch (FormatException) { threw = true; }
                Is(threw, "refuses " + bad);
            }
        }

        static void Test_waiting_for_Chrome_to_close()
        {
            Directory.CreateDirectory(Paths.Data);
            Settings s = NewSettings();
            ChromeSaver c = new ChromeSaver(s);
            string file = Path.Combine(Paths.Data, "Local State");
            string before = "{\"name\":\"Zoë\",\"performance_tuning\":{\"high_efficiency_mode\":{\"state\":2}}}";
            File.WriteAllText(file, before, new UTF8Encoding(false));
            c.File_ = file;
            bool open = true;
            c.Running = delegate { return open; };
            Is(c.Want(2) != null && c.Waiting, "Chrome is open: says it will wait");
            for (double t = 0; t < 60; t += 1) c.Tick(t, false);
            Same(before, File.ReadAllText(file), "and doesn't touch the file");
            open = false;
            c.Tick(60, false);
            Same(before, File.ReadAllText(file), "nor the moment it closes, as it may still be writing");
            c.Tick(66, false);
            Same(2, c.State().Value, "a few seconds later it's done");
            Is(!c.Waiting, "and there's nothing left to do");
            Is(File.ReadAllText(file).Contains("Zoë"), "other text is intact");
            Is(File.ReadAllBytes(file)[0] == (byte)'{', "no marker added at the start");
            Same(1, Directory.GetFiles(Paths.Data, "Local State*").Length, "no copies left behind");
            Same(null, c.Want(1), "closed already: done at once");
            Same(1, c.State().Value, "put back");
            File.WriteAllText(file, "{\"half\":");
            Is(c.Want(2) != null, "a damaged file");
            Same("{\"half\":", File.ReadAllText(file), "is left alone");
            Same(null, c.State(), "and isn't guessed at");
        }

        class FakeChrome
        {
            public readonly Settings S = NewSettings();
            public readonly ChromeSaver C;
            public readonly List<string> Did = new List<string>();
            public bool Open = true, Closes = true, Fair = true;
            public int Asked;
            public readonly Dictionary<long, ProcInfo> Procs = new Dictionary<long, ProcInfo>();

            public FakeChrome(string profiles)
            {
                C = new ChromeSaver(S);
                C.File_ = Path.Combine(Paths.Data, "Local State " + Guid.NewGuid().ToString("N"));
                File.WriteAllText(C.File_, "{\"os_crypt\":{\"k\":\"abc==\"},\"profile\":{\"last_active_profiles\":[" + profiles + "]}}", new UTF8Encoding(false));
                C.Running = delegate { return Open; };
                C.Processes = delegate { return Open ? Procs : new Dictionary<long, ProcInfo>(); };
                C.PathOf = delegate { return @"C:\Program Files\Google\Chrome\Application\chrome.exe"; };
                C.Close = delegate { Did.Add("close, setting " + C.State()); if (Closes) Open = false; };
                C.Open = delegate(string exe, string a) { Did.Add("open " + a + ", setting " + C.State()); Open = true; };
                C.Fair = delegate { return Fair; };
                C.AskRestart = delegate { Asked++; };
                C.Patience = 200;
                Add(10, 1); Add(11, 10); Add(12, 10);
            }

            public void Add(long pid, long parent) { ProcInfo p = new ProcInfo(); p.Name = "chrome"; p.Parent = parent; Procs[pid] = p; }
        }

        static void Test_restarting_Chrome()
        {
            Directory.CreateDirectory(Paths.Data);
            FakeChrome f = new FakeChrome("\"Profile 1\"");
            Same(null, f.C.Want(2), "asked for");
            Same(1, f.Asked, "so the question comes up at once");
            Same(-1, f.C.State().Value, "and nothing changes until it's answered");
            Same(null, f.C.Restart(), "yes");
            Same("close, setting -1|open --profile-directory=\"Profile 1\" --restore-last-session, setting 2", string.Join("|", f.Did.ToArray()), "closed, changed, then opened again in the same profile");
            Is(!f.C.Waiting, "nothing left to do");

            f = new FakeChrome("\"Default\"");
            f.C.Want(2); f.Closes = false;
            Is(f.C.Restart() != null && f.Did.Count == 1 && f.C.State() == -1 && f.C.Waiting, "it won't close: nothing changed, not opened twice, and it still waits");

            f = new FakeChrome("\"Default\",\"Profile 1\"");
            Is(f.C.Want(2) != null && f.Asked == 0, "two profiles open: one would lose its tabs, so it isn't offered");
            Is(f.C.Restart() != null && f.Did.Count == 0, "nor done");
            f = new FakeChrome("\"Default\"");
            f.Add(20, 1);
            Is(f.C.WhyNotRestart() != null, "two copies of Chrome");
            f = new FakeChrome("\"a\\\" --x=\\\"b\"");
            Is(f.C.WhyNotRestart() != null, "a profile name that could be mistaken for something else");
            f = new FakeChrome("\"Default\"");
            f.C.PathOf = delegate { return @"C:\Chromium\chrome.exe"; };
            Is(f.C.WhyNotRestart() != null, "another browser called chrome");
        }

        static void Test_when_to_ask_about_Chrome()
        {
            Directory.CreateDirectory(Paths.Data);
            FakeChrome f = new FakeChrome("\"Default\"");
            f.S.Set("chrome.saver", "2");
            for (double t = 0; t < 600; t += 5) f.C.Tick(t, false);
            Same(0, f.Asked, "not when plugged in");
            f.Fair = false;
            for (double t = 600; t < 1200; t += 5) f.C.Tick(t, true);
            Same(0, f.Asked, "nor while it's playing, or nobody's there");
            f.Fair = true;
            for (double t = 1200; t < 9000; t += 5) f.C.Tick(t, true);
            Same(1, f.Asked, "on battery, once a day");
            f.S.Set("chrome.asked", "2020-01-01");
            f.C.Tick(9100, true);
            Same(2, f.Asked, "and again another day");
            f = new FakeChrome("\"Default\"");
            for (double t = 0; t < 600; t += 5) f.C.Tick(t, true);
            Same(0, f.Asked, "nothing to do, so it never asks");
        }

        static WifiDriver Card(string id, string provider, int year, int month)
        {
            WifiDriver w = new WifiDriver();
            w.Id = id; w.Provider = provider; w.Name = "Card"; w.Version = "22.80.1.1"; w.Date = new DateTime(year, month, 12);
            return w;
        }

        static void Test_old_wifi_drivers()
        {
            DateTime now = new DateTime(2026, 12, 23);
            Is(Card(@"PCI\VEN_8086&DEV_2725", "Intel", 2021, 9).IsOld(now), "five years old");
            Is(!Card(@"PCI\VEN_8086&DEV_2725", "Intel", 2025, 6).IsOld(now), "last year's is fine");
            Is(!Card(@"PCI\VEN_8086&DEV_2725", "Microsoft", 2016, 6).IsOld(now), "Windows' own drivers have made-up dates");
            Is(!Card(@"PCI\VEN_8086&DEV_2725", "Intel", 1601, 1).IsOld(now), "no date known");
            List<Finding> l = new List<Finding>();
            Checkup.Wifi(l, new List<WifiDriver> { Card(@"PCI\VEN_8086&DEV_2725", "Intel", 2021, 9), Card(@"PCI\VEN_14C3&DEV_7961", "MediaTek, Inc.", 2022, 3), Card(@"PCI\VEN_10EC&DEV_8852", "Realtek", 2026, 3) }, now);
            Same(2, l.Count, "only the old ones");
            Same("Your Wi-Fi driver is from September 2021", l[0].Title, "says how old");
            Is(l[0].Detail.Contains("Intel's own page") && l[0].ActionText.Contains("Intel"), "Intel's: from Intel");
            Is(l[0].Detail.Contains("restart the laptop"), "says a restart may be needed");
            Is(l[1].Detail.Contains("laptop maker") && !l[1].ActionText.Contains("Intel"), "anyone else's: from the laptop's maker");
            Is(WifiDriver.IntelPage.StartsWith("https://www.intel.com/", StringComparison.Ordinal), "the real site");
            foreach (WifiDriver w in WifiDriver.Read()) Console.WriteLine("  this PC: " + w.Name + ", " + w.Provider + " " + w.Version + ", " + w.Date.ToString("yyyy-MM-dd") + (w.IsOld(DateTime.Now) ? " (old)" : ""));
        }

        // bin\tests.exe --tasks   makes a folder of made-up scheduled tasks, holds them, puts them back and deletes them.
        // They're set for the year 2090, so none of them ever runs.
        static void HoldingForReal()
        {
            test = "holding";
            Paths.Data = Path.Combine(Path.GetTempPath(), "BladeBattery-tasks-test");
            const string at = "\\BladeBattery test";
            object service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
            Func<object, string, object[], object> call = delegate(object o, string name, object[] a) { return o.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, a); };
            object no = Type.Missing;
            call(service, "Connect", new object[] { no, no, no, no });
            object root = call(service, "GetFolder", new object[] { "\\" }), folder = null;
            Action<string, bool> put = delegate(string name, bool onlyMains)
            {
                string xml = "<?xml version=\"1.0\" encoding=\"UTF-16\"?><Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"><Triggers><TimeTrigger><Repetition><Interval>PT1H</Interval></Repetition><StartBoundary>2090-01-01T00:00:00</StartBoundary></TimeTrigger></Triggers>" +
                    "<Principals><Principal id=\"a\"><LogonType>InteractiveToken</LogonType></Principal></Principals><Settings><DisallowStartIfOnBatteries>" + (onlyMains ? "true" : "false") + "</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT7M</ExecutionTimeLimit></Settings><Actions Context=\"a\"><Exec><Command>C:\\none\\none.exe</Command></Exec></Actions></Task>";
                call(folder, "RegisterTask", new object[] { name, xml, 6, no, no, 3, no });
            };
            Func<string, TaskInfo> look = delegate(string name) { return Tasks.Updaters(at).Find(delegate(TaskInfo t) { return t.Path == at + "\\" + name; }); };
            try
            {
                folder = call(root, "CreateFolder", new object[] { at, no });
                put("Thing Updater", false); put("Other update", true); put("Avast Update", false); put("Nightly backup", false);
                Settings s = NewSettings();
                Updates u = new Updates(s);
                u.Folder = at;
                u.Sync();
                Is(!look("Thing Updater").OnlyMains, "off to begin with");
                s.Set("updates.hold", true);
                u.Sync();
                Is(look("Thing Updater").OnlyMains && look("Thing Updater").WhenMissed, "held, and catches up later");
                Same(null, look("Avast Update"), "security software isn't looked at");
                Same("Thing Updater", u.Holding, "says which: not the one that already waited");
                string xmlNow = (string)call(folder, "GetTask", new object[] { "Thing Updater" }).GetType().InvokeMember("Xml", BindingFlags.GetProperty, null, call(folder, "GetTask", new object[] { "Thing Updater" }), null);
                Is(xmlNow.Contains("PT7M") && xmlNow.Contains("2090-01-01") && xmlNow.Contains("none.exe") && xmlNow.Contains("PT1H"), "the rest of the task is as it was");
                put("Thing Updater", false); // as Zoom does when it closes
                u.Sync();
                Is(look("Thing Updater").OnlyMains, "put back by its app, then held again");
                Same(at + "\\Thing Updater:00", s.Text("updates.held", ""), "how it was is still known");
                s.Set("updates.hold", false);
                u.Sync();
                Is(!look("Thing Updater").OnlyMains && !look("Thing Updater").WhenMissed, "put back");
                Is(look("Other update").OnlyMains, "the other one untouched");
                Same("", s.Text("updates.held", ""), "nothing left to undo");
                s.Set("updates.hold", true);
                u.Sync();
                call(folder, "DeleteTask", new object[] { "Thing Updater", 0 });
                Same(null, u.Release(), "a task that has gone is no trouble");
            }
            finally
            {
                if (folder != null)
                {
                    foreach (string t in new string[] { "Thing Updater", "Other update", "Avast Update", "Nightly backup" }) try { call(folder, "DeleteTask", new object[] { t, 0 }); } catch (TargetInvocationException) { }
                    call(root, "DeleteFolder", new object[] { at.Substring(1), 0 });
                }
                Directory.Delete(Paths.Data, true);
            }
        }
    }
}
