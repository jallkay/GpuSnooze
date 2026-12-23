// Changes GpuSnooze can make for you, each written down first so it can be put back.
// All of these are per-user settings that need no admin rights. The one that does is in Admin.cs.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace GpuSnooze
{
    class Change
    {
        public string Id, Kind, Target, Before, After, Label;
        public DateTime T;
    }

    // changes.csv: one row per change, plus a row marking it undone. Nothing is ever rewritten.
    static class Journal
    {
        const string Header = "time,id,kind,target,before,after,label";

        // Writes the change down, then makes it. If it can't be written down it isn't made; if it can't be made it's crossed out.
        public static void Make(string kind, string target, string before, string after, string label, Action change)
        {
            Change c = new Change();
            c.Id = Guid.NewGuid().ToString("N").Substring(0, 12);
            c.Target = target;
            c.Label = label;
            Write(Csv.Join(Fmt.Stamp(DateTime.Now), c.Id, kind, target, before, after, label));
            try { change(); }
            catch (Exception) { Write(Csv.Join(Fmt.Stamp(DateTime.Now), c.Id, "undone", target, "", "", label)); throw; }
            Log.Write("Changed: " + label + ".");
        }

        public static void Undone(Change c)
        {
            Write(Csv.Join(Fmt.Stamp(DateTime.Now), c.Id, "undone", c.Target, "", "", c.Label));
            Log.Write("Undone: " + c.Label + ".");
        }

        // Unlike the other files this one must be written now or not at all.
        static void Write(string line)
        {
            try { File.AppendAllText(Paths.Changes, (File.Exists(Paths.Changes) ? "" : Header + "\r\n") + line + "\r\n"); }
            catch (IOException ex) { throw new IOException("the list of changes (changes.csv) can't be written to. Is it open in another program? " + ex.Message, ex); }
        }

        // Changes still in place, oldest first. mustRead: fail rather than say "none" if the list can't be read.
        public static List<Change> InPlace(bool mustRead = false)
        {
            if (mustRead && File.Exists(Paths.Changes)) using (new FileStream(Paths.Changes, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) { }
            List<Change> list = new List<Change>();
            foreach (string[] f in Csv.Read(Paths.Changes, 100000))
            {
                if (f.Length < 7) continue;
                if (f[2] == "undone") { list.RemoveAll(delegate(Change c) { return c.Id == f[1]; }); continue; }
                Change n = new Change();
                Fmt.Time(f[0], out n.T);
                n.Id = f[1]; n.Kind = f[2]; n.Target = f[3]; n.Before = f[4]; n.After = f[5]; n.Label = f[6];
                list.Add(n);
            }
            return list;
        }
    }

    class StartupEntry
    {
        public string Name, Command;
        public bool Enabled;
    }

    // Programs that start when you sign in (the ones under your own account), and the on/off switch Task Manager uses.
    static class Startup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

        public static List<StartupEntry> List()
        {
            List<StartupEntry> list = new List<StartupEntry>();
            using (RegistryKey run = Registry.CurrentUser.OpenSubKey(RunKey))
            using (RegistryKey ok = Registry.CurrentUser.OpenSubKey(ApprovedKey))
            {
                if (run == null) return list;
                foreach (string name in run.GetValueNames())
                {
                    StartupEntry e = new StartupEntry();
                    e.Name = name;
                    e.Command = Convert.ToString(run.GetValue(name), CultureInfo.InvariantCulture);
                    byte[] flag = ok == null ? null : ok.GetValue(name) as byte[];
                    e.Enabled = IsOn(flag);
                    list.Add(e);
                }
            }
            return list;
        }

        // Task Manager writes an even first byte for on and an odd one for off. No value means on.
        public static bool IsOn(byte[] flag) { return flag == null || flag.Length == 0 || (flag[0] & 1) == 0; }

        public static void TurnOff(StartupEntry e)
        {
            using (RegistryKey ok = Registry.CurrentUser.CreateSubKey(ApprovedKey))
            {
                byte[] was = ok.GetValue(e.Name) as byte[];
                byte[] off = new byte[12];
                off[0] = 3;
                Array.Copy(BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()), 0, off, 4, 8);
                Journal.Make("startup", e.Name, was == null ? "" : Convert.ToBase64String(was), Convert.ToBase64String(off), e.Name + " no longer starts with Windows",
                    delegate { ok.SetValue(e.Name, off, RegistryValueKind.Binary); });
            }
        }

        public static void Restore(Change c)
        {
            using (RegistryKey ok = Registry.CurrentUser.CreateSubKey(ApprovedKey))
            {
                byte[] now = ok.GetValue(c.Target) as byte[];
                if (now == null || Convert.ToBase64String(now) != c.After) return; // you've changed it since: your choice stands
                if (c.Before.Length == 0) ok.DeleteValue(c.Target, false);
                else ok.SetValue(c.Target, Convert.FromBase64String(c.Before), RegistryValueKind.Binary);
            }
        }

        // GpuSnooze's own entry.
        public static bool SelfOn(string exe)
        {
            foreach (StartupEntry e in List()) if (e.Name == About.Id) return e.Enabled && e.Command.IndexOf(exe, StringComparison.OrdinalIgnoreCase) >= 0;
            return false;
        }

        public static void SetSelf(string exe, bool on)
        {
            using (RegistryKey run = Registry.CurrentUser.CreateSubKey(RunKey))
            using (RegistryKey ok = Registry.CurrentUser.CreateSubKey(ApprovedKey))
            {
                if (on) run.SetValue(About.Id, "\"" + exe + "\" --tray");
                else run.DeleteValue(About.Id, false);
                ok.DeleteValue(About.Id, false);
            }
        }
    }

    // Windows' own per-app graphics choice (Settings > System > Display > Graphics).
    static class GraphicsChoice
    {
        const string Key = @"Software\Microsoft\DirectX\UserGpuPreferences";

        public static bool IsPowerSaving(string exe)
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Key))
                return k != null && Convert.ToString(k.GetValue(exe), CultureInfo.InvariantCulture).IndexOf("GpuPreference=1;", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // Keeps any other options Windows has stored for the app.
        public static string WithPowerSaving(string old)
        {
            List<string> parts = new List<string>();
            foreach (string p in (old ?? "").Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                if (!p.Trim().StartsWith("GpuPreference=", StringComparison.OrdinalIgnoreCase)) parts.Add(p.Trim());
            parts.Add("GpuPreference=1");
            return string.Join(";", parts.ToArray()) + ";";
        }

        public static void SetPowerSaving(string exe, string label)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Key))
            {
                string old = k.GetValue(exe) as string;
                string now = WithPowerSaving(old);
                Journal.Make("graphics", exe, old ?? "", now, label + " told to use the built-in graphics", delegate { k.SetValue(exe, now, RegistryValueKind.String); });
            }
        }

        public static void Restore(Change c)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Key))
            {
                if (k.GetValue(c.Target) as string != c.After) return; // you've changed it since: your choice stands
                if (c.Before.Length == 0) k.DeleteValue(c.Target, false);
                else k.SetValue(c.Target, c.Before, RegistryValueKind.String);
            }
        }
    }

    class TaskInfo
    {
        public string Path, Name, Every;
        public bool Enabled, OnlyMains, WhenMissed;

        // Some updaters put your Windows account's id in the task's name. Nobody needs to see that.
        public static string Tidy(string name) { return System.Text.RegularExpressions.Regex.Replace(name, @"[-_ .{]*S-1-\d+(-\d+)+}?", ""); }
    }

    // Scheduled tasks that start a given program. This is how updaters keep coming back.
    static class Tasks
    {
        static object Invoke(object o, string name, BindingFlags how, object[] args)
        {
            try { return o.GetType().InvokeMember(name, how, null, o, args, CultureInfo.InvariantCulture); }
            catch (TargetInvocationException ex) { throw ex.InnerException ?? ex; } // the real reason, such as "no such task"
        }

        static object Call(object o, string name, params object[] args) { return Invoke(o, name, BindingFlags.InvokeMethod, args); }
        static object Get(object o, string name, params object[] args) { return Invoke(o, name, BindingFlags.GetProperty, args); }

        static object Connect()
        {
            object service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
            Call(service, "Connect", Type.Missing, Type.Missing, Type.Missing, Type.Missing);
            return service;
        }

        // exePath narrows it down for names like Update.exe; null if it isn't known.
        public static List<TaskInfo> Starting(string exeName, string exePath)
        {
            List<TaskInfo> found = new List<TaskInfo>();
            try { Walk(Call(Connect(), "GetFolder", "\\"), exeName, exePath, found, 0); }
            catch (Exception ex) { Log.Write("Couldn't read the scheduled tasks: " + ex.Message); }
            return found;
        }

        static void Walk(object folder, string exeName, string exePath, List<TaskInfo> found, int depth)
        {
            object tasks = Call(folder, "GetTasks", 1);
            int n = (int)Get(tasks, "Count");
            for (int i = 1; i <= n; i++)
            {
                try
                {
                    object task = Get(tasks, "Item", i), definition = Get(task, "Definition"), actions = Get(definition, "Actions");
                    int a = (int)Get(actions, "Count");
                    for (int j = 1; j <= a; j++)
                    {
                        object action = Get(actions, "Item", j);
                        if ((int)Get(action, "Type") != 0) continue; // only "start a program"
                        string path = ((string)Get(action, "Path") ?? "").Trim().Trim('"');
                        string file;
                        try { file = System.IO.Path.GetFileNameWithoutExtension(path); } catch (ArgumentException) { continue; }
                        if (!string.Equals(file, exeName, StringComparison.OrdinalIgnoreCase)) continue;
                        if (Names.IsCommon(exeName) && !string.Equals(Environment.ExpandEnvironmentVariables(path), exePath, StringComparison.OrdinalIgnoreCase)) continue;
                        TaskInfo t = new TaskInfo();
                        t.Path = (string)Get(task, "Path");
                        t.Name = TaskInfo.Tidy((string)Get(task, "Name"));
                        t.Enabled = (bool)Get(task, "Enabled");
                        t.Every = Repeats(definition);
                        found.Add(t);
                        break;
                    }
                }
                catch (COMException) { }                 // one unreadable task
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
            if (depth > 6) return;
            object folders = Call(folder, "GetFolders", 0);
            int f = (int)Get(folders, "Count");
            for (int i = 1; i <= f; i++) Walk(Get(folders, "Item", i), exeName, exePath, found, depth + 1);
        }

        // App updaters running under your own account that are switched on. Windows' own tasks are left out, as are any that
        // run as administrator or as Windows, which can't be changed from here.
        public static List<TaskInfo> Updaters(string root)
        {
            List<TaskInfo> found = new List<TaskInfo>();
            try { WalkUpdaters(Call(Connect(), "GetFolder", root), found, 0); }
            catch (Exception ex) { Log.Write("Couldn't read the scheduled tasks: " + ex.Message); }
            return found;
        }

        static void WalkUpdaters(object folder, List<TaskInfo> found, int depth)
        {
            object tasks = Call(folder, "GetTasks", 1);
            int n = (int)Get(tasks, "Count");
            for (int i = 1; i <= n; i++)
            {
                try
                {
                    object task = Get(tasks, "Item", i);
                    if (!(bool)Get(task, "Enabled")) continue;
                    object definition = Get(task, "Definition"), who = Get(definition, "Principal"), actions = Get(definition, "Actions"), settings = Get(definition, "Settings");
                    if ((int)Get(who, "RunLevel") != 0 || (int)Get(who, "LogonType") != 3 || (int)Get(actions, "Count") == 0) continue; // 3: as you, while you're signed in
                    object action = Get(actions, "Item", 1);
                    if ((int)Get(action, "Type") != 0) continue;
                    string name = (string)Get(task, "Name");
                    if (!GpuSnooze.Updates.IsUpdater(name, (string)Get(action, "Path") ?? "", (string)Get(action, "Arguments") ?? "", (string)Get(Get(definition, "RegistrationInfo"), "Author") ?? "")) continue;
                    TaskInfo t = new TaskInfo();
                    t.Path = (string)Get(task, "Path");
                    t.Name = TaskInfo.Tidy(name);
                    t.Enabled = true;
                    t.OnlyMains = (bool)Get(settings, "DisallowStartIfOnBatteries");
                    t.WhenMissed = (bool)Get(settings, "StartWhenAvailable");
                    found.Add(t);
                }
                catch (COMException) { }                 // one unreadable task
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
            if (depth > 6) return;
            object folders = Call(folder, "GetFolders", 0);
            int f = (int)Get(folders, "Count");
            for (int i = 1; i <= f; i++)
            {
                object sub = Get(folders, "Item", i);
                if (!((string)Get(sub, "Path")).Equals("\\Microsoft", StringComparison.OrdinalIgnoreCase)) WalkUpdaters(sub, found, depth + 1);
            }
        }

        // Only when plugged in or not, and whether to catch up on a start that was missed. Everything else stays as it was.
        public static void SetPower(string path, bool onlyMains, bool whenMissed)
        {
            int cut = path.LastIndexOf('\\');
            object folder = Call(Connect(), "GetFolder", cut <= 0 ? "\\" : path.Substring(0, cut)), task = Call(folder, "GetTask", path.Substring(cut + 1));
            object definition = Get(task, "Definition"), settings = Get(definition, "Settings");
            Invoke(settings, "DisallowStartIfOnBatteries", BindingFlags.SetProperty, new object[] { onlyMains });
            Invoke(settings, "StartWhenAvailable", BindingFlags.SetProperty, new object[] { whenMissed });
            Call(folder, "RegisterTaskDefinition", path.Substring(cut + 1), definition, 4, Type.Missing, Type.Missing, (int)Get(Get(definition, "Principal"), "LogonType"), Type.Missing); // 4: change it, don't create it
        }

        static string Repeats(object definition)
        {
            object triggers = Get(definition, "Triggers");
            int n = (int)Get(triggers, "Count");
            for (int i = 1; i <= n; i++)
            {
                string interval = Get(Get(Get(triggers, "Item", i), "Repetition"), "Interval") as string;
                if (string.IsNullOrEmpty(interval)) continue;
                try
                {
                    double s = System.Xml.XmlConvert.ToTimeSpan(interval).TotalSeconds;
                    return s == 3600 ? "every hour" : s % 3600 == 0 ? "every " + s / 3600 + " hours" : "every " + Fmt.Dur(s);
                }
                catch (FormatException) { }
            }
            return null;
        }

        public static void SetEnabled(string path, bool on)
        {
            Invoke(Call(Call(Connect(), "GetFolder", "\\"), "GetTask", path), "Enabled", BindingFlags.SetProperty, new object[] { on });
        }

        public static void TurnOff(TaskInfo t)
        {
            Journal.Make("task", t.Path, "on", "off", "Scheduled task '" + t.Name + "' turned off", delegate { SetEnabled(t.Path, false); });
        }
    }

    static class Undo
    {
        // Puts one change back. Returns null, or what went wrong.
        public static string One(Change c)
        {
            try
            {
                if (c.Kind == "startup") Startup.Restore(c);
                else if (c.Kind == "graphics") GraphicsChoice.Restore(c);
                else if (c.Kind == "task")
                {
                    try { Tasks.SetEnabled(c.Target, true); }
                    catch (FileNotFoundException) { } // the task has since been removed: nothing to put back
                    catch (DirectoryNotFoundException) { }
                }
                else if (c.Kind == "chrome") return UndoChrome(c);
                else return "This version doesn't know how to undo '" + c.Kind + "'.";
                Journal.Undone(c);
                return null;
            }
            catch (Exception ex) { Log.Write("Couldn't undo '" + c.Label + "': " + ex.Message); return ex.Message; }
        }

        // Set by the running program, which can wait for Chrome to close. The uninstaller can't.
        public static ChromeSaver Chrome;

        static string UndoChrome(Change c)
        {
            int was;
            ChromeSaver s = Chrome ?? new ChromeSaver(new Settings(Paths.Settings));
            if (Chrome == null && s.Running()) return "Close Chrome first, or change it yourself in Chrome's settings, under Performance.";
            string message = s.State() != ChromeSaver.Unplugged && !s.Waiting ? null : s.Want(int.TryParse(c.Before, out was) && was >= 0 ? was : 1); // 1 is what Chrome does if you've never chosen; // you've changed it since: your choice stands
            Journal.Undone(c);
            return message;
        }

        public static Change Find(string kind, string target)
        {
            foreach (Change c in Journal.InPlace()) if (c.Kind == kind && string.Equals(c.Target, target, StringComparison.OrdinalIgnoreCase)) return c;
            return null;
        }
    }
}
