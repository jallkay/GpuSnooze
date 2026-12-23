// Two ways to leave work for when the laptop is plugged in.
//
// App updaters: Windows can mark a scheduled task "only when plugged in". That's put on the updaters apps install for
// themselves. It works whether or not this program is running, and nothing is ever switched off, so apps still get their
// updates. Some apps put their task back as it was each time they close, so it's checked again now and then.
//
// Chrome: its own Energy Saver normally waits until 20%. This sets it to come on whenever the laptop is unplugged.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace GpuSnooze
{
    // An updater's settings, as they were.
    class HeldTask
    {
        public string Path;
        public bool OnlyMains, WhenMissed;

        public override string ToString() { return Path + ":" + (OnlyMains ? "1" : "0") + (WhenMissed ? "1" : "0"); }

        public static List<HeldTask> Read(string text)
        {
            List<HeldTask> l = new List<HeldTask>();
            foreach (string s in text.Split('|'))
            {
                int c = s.LastIndexOf(':');
                if (c < 2 || s.Length != c + 3) continue;
                HeldTask t = new HeldTask();
                t.Path = s.Substring(0, c); t.OnlyMains = s[c + 1] == '1'; t.WhenMissed = s[c + 2] == '1';
                l.Add(t);
            }
            return l;
        }

        public static string Write(List<HeldTask> l) { return string.Join("|", l.ConvertAll(delegate(HeldTask t) { return t.ToString(); }).ToArray()); }
    }

    class Updates
    {
        readonly Settings settings;
        double due;
        bool wasBattery;
        public volatile string Holding = ""; // for the window: the apps whose updates are held
        internal string Folder = "\\";       // tests keep to one of their own

        public Updates(Settings settings) { this.settings = settings; }

        // Someone's updater, going by the names of the task and what it runs. Never security software's: those matter more
        // than the battery. Windows' own tasks aren't looked at.
        internal static bool IsUpdater(string name, string exe, string arguments, string author)
        {
            string all = name + " " + exe + " " + author;
            if (Regex.IsMatch(all, @"antivirus|anti-virus|security|defender|malware|norton|mcafee|kaspersky|bitdefender|\beset\b|sophos|crowdstrike|sentinel|avast|\bavg\b|\bvpn\b|firewall|BladeBattery|GpuSnooze", RegexOptions.IgnoreCase)) return false;
            return Regex.IsMatch(name + " " + exe + " " + arguments, @"updat|upgrade", RegexOptions.IgnoreCase);
        }

        public void Now() { due = 0; }

        // On the engine's thread, not under its lock: the task service can take a moment.
        public void Tick(double up, bool onBattery)
        {
            bool changed = onBattery != wasBattery;
            wasBattery = onBattery;
            if (up < due && !changed) return;
            due = up + 600;
            Sync();
        }

        public void Sync()
        {
            if (!settings.On("updates.hold", false)) { if (settings.Text("updates.held", "").Length > 0) Release(); Holding = ""; return; }
            List<HeldTask> held = HeldTask.Read(settings.Text("updates.held", ""));
            List<string> names = new List<string>();
            foreach (TaskInfo t in Tasks.Updaters(Folder))
            {
                HeldTask h = held.Find(delegate(HeldTask x) { return x.Path.Equals(t.Path, StringComparison.OrdinalIgnoreCase); });
                if (!t.OnlyMains)
                {
                    bool again = h != null;
                    if (h == null)
                    {
                        if (t.Path.IndexOfAny(new char[] { '|', ';', '=', ':' }) >= 0) continue; // couldn't be written down safely
                        h = new HeldTask();
                        h.Path = t.Path; h.OnlyMains = t.OnlyMains; h.WhenMissed = t.WhenMissed;
                        held.Add(h);
                        if (!settings.Set("updates.held", HeldTask.Write(held))) return; // never change what couldn't be put back
                    }
                    try { Tasks.SetPower(t.Path, true, true); }
                    catch (Exception ex)
                    {
                        if (!again) { held.Remove(h); settings.Set("updates.held", HeldTask.Write(held)); }
                        if (refused.Add(t.Path)) Log.Write("Updates: '" + t.Name + "' can't be held (" + ex.Message.Trim() + ").");
                        continue;
                    }
                    Log.Write("Updates: '" + t.Name + "' " + (again ? "had been put back by its app, so it's held again" : "now waits until you plug in") + ".");
                }
                if (h != null && !names.Contains(t.Name)) names.Add(t.Name);
            }
            Holding = string.Join(", ", names.ToArray());
        }

        readonly HashSet<string> refused = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Puts every task back as it was. Returns what couldn't be, or null.
        public string Release()
        {
            List<HeldTask> held = HeldTask.Read(settings.Text("updates.held", "")), left = new List<HeldTask>();
            string problem = null;
            foreach (HeldTask h in held)
            {
                try { Tasks.SetPower(h.Path, h.OnlyMains, h.WhenMissed); }
                catch (FileNotFoundException) { }      // gone since: nothing to put back
                catch (DirectoryNotFoundException) { }
                catch (Exception ex) { left.Add(h); problem = ex.Message.Trim(); }
            }
            settings.Set("updates.held", HeldTask.Write(left));
            if (held.Count > 0) Log.Write("Updates: " + (problem == null ? "app updaters can run on battery again." : "some updaters couldn't be put back: " + problem));
            Holding = "";
            return problem;
        }
    }

    // Chrome keeps this in "Local State", one line of JSON, and writes the whole file again when it closes. So it can only
    // be changed while Chrome is closed: either the next time it is, or by restarting it if you say so. The same file holds the key to saved passwords, so only the one value is touched,
    // and the result is checked against the original before it's written.
    class ChromeSaver
    {
        public const int Unplugged = 2;
        readonly Settings settings;
        double due;
        int closed, tries;
        internal string File_ = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\User Data\Local State");
        internal Func<bool> Running = delegate { Process[] p = Process.GetProcessesByName("chrome"); foreach (Process x in p) x.Dispose(); return p.Length > 0; };

        // Raised when Chrome would have to be restarted and it's a fair moment to ask. Can come from any thread.
        public Action AskRestart;
        // tests put their own here
        internal Func<bool> Fair = FairMoment;
        internal Func<Dictionary<long, ProcInfo>> Processes = All;
        internal Func<long, string> PathOf = Native.ProcessPath;
        internal Action<Dictionary<long, ProcInfo>> Close = Closer.Ask;
        internal Action<string, string> Open = delegate(string exe, string arguments) { using (Process.Start(new ProcessStartInfo(exe, arguments) { WorkingDirectory = Path.GetDirectoryName(exe) })) { } };
        internal int Patience = 15000;
        readonly object gate = new object();
        double askDue;

        public ChromeSaver(Settings settings) { this.settings = settings; }

        public bool Installed { get { return File.Exists(File_); } }
        public bool Waiting { get { return settings.Text("chrome.saver", "").Length > 0; } }

        // 0 off, 1 at 20%, 2 when unplugged, 3 always, -1 never chosen, which Chrome takes as 1. Null if it can't be read.
        public int? State()
        {
            try { return Get(File.ReadAllText(File_, new UTF8Encoding(false, true))); }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }   // not UTF-8
            catch (FormatException) { return null; }
        }

        // Ask for a value. It's done at once if Chrome is closed, otherwise the next time it is.
        public string Want(int state)
        {
            settings.Set("chrome.saver", state.ToString(Fmt.Inv));
            tries = 0;
            if (Running())
            {
                if (AskRestart == null || WhyNotRestart() != null) return "Chrome is open, so this will be done the next time you close it.";
                Asked();
                AskRestart();
                return null;
            }
            return Apply() ? null : "Chrome's settings couldn't be changed. It will be tried again.";
        }

        public void Tick(double up, bool onBattery)
        {
            if (up < due) return;
            due = up + 5;
            if (!Waiting) return;
            closed = Running() ? 0 : closed + 1;
            if (closed == 2 && tries++ < 5) Apply(); // closed for at least five seconds, so it has finished writing
            // On battery is when it matters, and once a day is enough.
            if (closed > 0 || !onBattery || up < askDue || AskRestart == null || settings.Text("chrome.asked", "") == Today) return;
            askDue = up + 60;
            if (WhyNotRestart() != null || !Fair()) return;
            Asked();
            AskRestart();
        }

        static string Today { get { return DateTime.Now.ToString("yyyy-MM-dd", Fmt.Inv); } }
        void Asked() { settings.Set("chrome.asked", Today); }

        // Turning it on, or putting it back?
        public bool TurningOn { get { return settings.Text("chrome.saver", "") == Unplugged.ToString(Fmt.Inv); } }

        // ---------- restarting Chrome ----------
        static Dictionary<long, ProcInfo> All()
        {
            Dictionary<long, ProcInfo> all = new ProcSnapshot().Take(), mine = new Dictionary<long, ProcInfo>();
            if (all != null) foreach (KeyValuePair<long, ProcInfo> kv in all) if (kv.Value.Name.Equals("chrome", StringComparison.OrdinalIgnoreCase)) mine[kv.Key] = kv.Value;
            return mine;
        }

        // Someone's there, and Chrome isn't playing, on a call or downloading.
        static bool FairMoment()
        {
            if (!InUse.CanInterrupt()) return false;
            List<long> sounding = InUse.Sounding();
            if (sounding == null) return false;
            Dictionary<long, ProcInfo> chrome = All();
            foreach (long pid in sounding) if (chrome.ContainsKey(pid)) return false;
            foreach (string r in InUse.Recording()) if (r.EndsWith("\\chrome.exe", StringComparison.OrdinalIgnoreCase)) return false;
            string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            try { if (Directory.Exists(downloads)) foreach (string f in Directory.GetFiles(downloads, "*.crdownload")) if ((DateTime.UtcNow - File.GetLastWriteTimeUtc(f)).TotalMinutes < 2) return false; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return true;
        }

        // Null if Chrome can be closed and opened again with everything back in place.
        public string WhyNotRestart()
        {
            string exe, profile;
            return Ready(Processes(), out exe, out profile);
        }

        string Ready(Dictionary<long, ProcInfo> procs, out string exe, out string profile)
        {
            const string later = " Close Chrome yourself when it suits you, and it will be done then.";
            exe = profile = null;
            int mains = 0;
            foreach (KeyValuePair<long, ProcInfo> kv in procs) if (!procs.ContainsKey(kv.Value.Parent)) { mains++; exe = PathOf(kv.Key); }
            if (mains != 1) return "More than one copy of Chrome is open." + later;
            if (exe == null || !exe.EndsWith("\\Google\\Chrome\\Application\\chrome.exe", StringComparison.OrdinalIgnoreCase)) return "This isn't the usual Chrome." + later;
            List<string> open = null;
            try { open = OpenProfiles(File.ReadAllText(File_, new UTF8Encoding(false, true))); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (FormatException) { }
            // Chrome only brings back the tabs of the first profile it opens (tested), so with two open one would lose out.
            if (open == null || open.Count != 1) return "You have more than one Chrome profile open, and only one would get its tabs back." + later;
            profile = open[0];
            return null;
        }

        // Closes Chrome as Windows does when you sign out, so that it remembers everything; makes the change; opens it again.
        // Asking each window to close instead would leave it remembering only the last one. Takes a few seconds, so not on the
        // window's thread. Null, or what to tell the user.
        public string Restart()
        {
            string exe, profile;
            Dictionary<long, ProcInfo> procs = Processes();
            if (procs.Count == 0) return !Waiting || Apply() ? null : "Chrome's settings couldn't be changed. It will be tried again.";
            string why = Ready(procs, out exe, out profile);
            if (why != null) return why;
            Close(procs);
            for (int waited = 0; Running(); waited += 100)
            {
                if (waited >= Patience) { Log.Write("Chrome was asked to close, and didn't."); return "Chrome didn't close, so nothing has changed. It will be done the next time you close it."; }
                System.Threading.Thread.Sleep(100);
            }
            System.Threading.Thread.Sleep(Math.Min(500, Patience)); // its last writes
            bool ok = !Waiting || Apply();
            try { Open(exe, "--profile-directory=\"" + profile + "\" --restore-last-session"); }
            catch (Exception ex) { Log.Write("Couldn't open Chrome again: " + ex.Message); return "Chrome couldn't be opened again. Open it yourself, then press Ctrl+Shift+T to bring your tabs back."; }
            Log.Write("Restarted Chrome, as you chose.");
            return ok ? null : "Chrome is back, but its setting couldn't be changed. It will be tried the next time you close it.";
        }

        // The folders of the profiles with a window open. Null if there's one whose name can't be passed on safely.
        internal static List<string> OpenProfiles(string s)
        {
            int a, b;
            List<string> l = new List<string>();
            if (!Member(s, Whole(s), "profile", out a, out b) || s[a] != '{' || !Member(s, a, "last_active_profiles", out a, out b) || s[a] != '[') return l;
            foreach (string p in s.Substring(a + 1, b - a - 2).Split(','))
            {
                string n = p.Trim();
                if (n.Length == 0) continue;
                if (!Regex.IsMatch(n, "^\"[A-Za-z0-9][A-Za-z0-9 ._-]*\"$")) return null;
                l.Add(n.Trim('"'));
            }
            return l;
        }

        bool Apply() { lock (gate) return !Waiting || ApplyNow(); } // the engine and the pop-up could both try

        bool ApplyNow()
        {
            int want;
            if (!int.TryParse(settings.Text("chrome.saver", ""), out want)) { settings.Set("chrome.saver", ""); return false; }
            try
            {
                UTF8Encoding utf8 = new UTF8Encoding(false, true);
                byte[] before = File.ReadAllBytes(File_);
                string text = utf8.GetString(before), now = With(text, want);
                if (now != text)
                {
                    if (Get(now) != want || !OnlyAdds(text, now)) throw new FormatException("the change didn't check out");
                    string temp = File_ + ".bladebattery";
                    File.WriteAllBytes(temp, utf8.GetBytes(now));
                    byte[] still = File.ReadAllBytes(File_);
                    if (Running() || Convert.ToBase64String(still) != Convert.ToBase64String(before)) { File.Delete(temp); return false; } // Chrome has just been opened
                    File.Replace(temp, File_, null);
                }
                settings.Set("chrome.saver", "");
                Log.Write("Chrome's Energy Saver: " + (want == Unplugged ? "on whenever the laptop is unplugged." : "put back as it was."));
                return true;
            }
            catch (Exception ex) { Log.Write("Chrome's Energy Saver couldn't be set: " + ex.Message); return false; }
        }

        // ---------- just enough JSON ----------
        // Finds a member of the object starting at 'open'. Gives where its value starts and ends, or false.
        static bool Member(string s, int open, string name, out int start, out int end)
        {
            start = end = -1;
            int i = open + 1;
            if (Skip(s, ref i) == '}') return false;
            while (true)
            {
                int key = i;
                Value(s, ref i);
                if (s[key] != '"') throw new FormatException("not JSON");
                string found = s.Substring(key + 1, i - key - 2);
                if (Skip(s, ref i) != ':') throw new FormatException("not JSON");
                i++;
                Skip(s, ref i);
                int from = i;
                Value(s, ref i);
                if (found == name) { start = from; end = i; return true; }
                char c = Skip(s, ref i);
                if (c == '}') return false;
                if (c != ',') throw new FormatException("not JSON");
                i++;
                Skip(s, ref i);
            }
        }

        static char Skip(string s, ref int i)
        {
            while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n')) i++;
            if (i >= s.Length) throw new FormatException("ends too soon");
            return s[i];
        }

        // Moves past one value of any kind.
        static void Value(string s, ref int i)
        {
            char c = Skip(s, ref i);
            if (c == '"')
            {
                for (i++; ; i++)
                {
                    if (i >= s.Length) throw new FormatException("ends too soon");
                    if (s[i] == '\\') i++;
                    else if (s[i] == '"') { i++; return; }
                }
            }
            if (c == '{' || c == '[')
            {
                char last = c == '{' ? '}' : ']';
                i++;
                if (Skip(s, ref i) == last) { i++; return; }
                while (true)
                {
                    Value(s, ref i);
                    char d = Skip(s, ref i);
                    if (d == last) { i++; return; }
                    if (d != ',' && !(c == '{' && d == ':')) throw new FormatException("not JSON");
                    i++;
                }
            }
            int from = i;
            while (i < s.Length && ",]} \t\r\n:".IndexOf(s[i]) < 0) i++;
            if (i == from) throw new FormatException("not JSON");
        }

        const string Outer = "performance_tuning", Inner = "battery_saver_mode";

        static int Whole(string s)
        {
            int i = 0, open;
            if (Skip(s, ref i) != '{') throw new FormatException("not JSON");
            open = i;
            Value(s, ref i);
            while (i < s.Length) if (!char.IsWhiteSpace(s[i++])) throw new FormatException("something after the end");
            return open;
        }

        internal static int Get(string s)
        {
            int a, b, v;
            int open = Whole(s);
            if (!Member(s, open, Outer, out a, out b) || s[a] != '{' || !Member(s, a, Inner, out a, out b) || s[a] != '{' || !Member(s, a, "state", out a, out b)) return -1;
            return int.TryParse(s.Substring(a, b - a), out v) ? v : -1;
        }

        // The same text with this value.
        internal static string With(string s, int state)
        {
            int a, b, c, d, e, f;
            int open = Whole(s);
            string inner = "\"" + Inner + "\":{\"state\":" + state.ToString(Fmt.Inv) + "}", outer = "\"" + Outer + "\":{" + inner + "}";
            if (!Member(s, open, Outer, out a, out b)) return s.Insert(s.LastIndexOf('}'), (Empty(s, open) ? "" : ",") + outer);
            if (s[a] != '{') throw new FormatException("not as expected");
            if (!Member(s, a, Inner, out c, out d)) return s.Insert(a + 1, inner + (Empty(s, a) ? "" : ","));
            if (s[c] != '{' || !Member(s, c, "state", out e, out f)) throw new FormatException("not as expected");
            return s.Substring(0, e) + state.ToString(Fmt.Inv) + s.Substring(f);
        }

        // Everything in 'before' is still there in 'now', in one piece either side of the change, bar a digit that's replaced.
        internal static bool OnlyAdds(string before, string now)
        {
            int front = 0, back = 0, room = Math.Min(before.Length, now.Length);
            while (front < room && before[front] == now[front]) front++;
            while (back < room - front && before[before.Length - 1 - back] == now[now.Length - 1 - back]) back++;
            int gone = before.Length - front - back, added = now.Length - front - back;
            return gone <= 1 && added <= 70 && (gone == 0 || char.IsDigit(before[front]));
        }

        static bool Empty(string s, int open) { int i = open + 1; return Skip(s, ref i) == '}'; }
    }
}
