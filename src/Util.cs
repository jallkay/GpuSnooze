// Shared pieces: where files live, the text log, CSV files, the settings file, and number formatting.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace GpuSnooze
{
    static class About
    {
        public const string Name = "BladeBattery"; // what people see
        public const string Id = "GpuSnooze";      // its first name: still the name of its folders, registry entries and scheduled task
        public const string Version = "0.16.1";
        // Filled in when the project has a public home. The app never opens it by itself.
        public const string Home = "";
    }

    static class Paths
    {
        static string data;

        public static string Data
        {
            get { return data; }
            set { data = value; Directory.CreateDirectory(value); }
        }

        public static string DefaultData
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), About.Id); }
        }

        public static string Settings { get { return Path.Combine(data, "settings.ini"); } }
        public static string Log { get { return Path.Combine(data, "gpusnooze.log"); } }
        public static string Wakes { get { return Path.Combine(data, "wakes.csv"); } }
        public static string Signals { get { return Path.Combine(data, "signals.csv"); } }
        public static string History { get { return Path.Combine(data, "history.csv"); } }
        public static string Sleeps { get { return Path.Combine(data, "sleeps.csv"); } }
        public static string Health { get { return Path.Combine(data, "battery-health.csv"); } }
        public static string Changes { get { return Path.Combine(data, "changes.csv"); } }
        public static string Apps { get { return Path.Combine(data, "apps.csv"); } }
        public static string Usage { get { return Path.Combine(data, "usage.csv"); } }
    }

    // gpusnooze.log: plain text, one line per event, kept under about 200 KB. Safe to call from any thread.
    static class Log
    {
        static readonly object gate = new object();
        static readonly StringBuilder buffer = new StringBuilder();

        public static void Write(string message)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Fmt.Inv) + "  " + message + "\r\n";
            lock (gate) if (buffer.Length < 1 << 20) buffer.Append(line);
        }

        public static void Flush()
        {
            if (Paths.Data == null) return;
            lock (gate)
            {
                if (buffer.Length == 0) return;
                try
                {
                    FileInfo fi = new FileInfo(Paths.Log);
                    if (fi.Exists && fi.Length > 200 * 1024)
                    {
                        string[] lines = File.ReadAllLines(Paths.Log);
                        int keep = Math.Min(lines.Length, 1000);
                        string[] tail = new string[keep];
                        Array.Copy(lines, lines.Length - keep, tail, 0, keep);
                        File.WriteAllLines(Paths.Log, tail);
                    }
                    File.AppendAllText(Paths.Log, buffer.ToString());
                    buffer.Length = 0;
                }
                catch (IOException) { }                  // open in another program: try again at the next flush
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    static class Files
    {
        // The new text is written beside the old file and then takes its place, so a power cut leaves one or the other, never half.
        public static void Replace(string path, IEnumerable<string> lines)
        {
            string temp = path + ".new";
            using (FileStream fs = new FileStream(temp, FileMode.Create, FileAccess.Write))
            using (StreamWriter w = new StreamWriter(fs))
            {
                foreach (string l in lines) w.WriteLine(l);
                w.Flush();
                fs.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temp, path, null, true);
            else File.Move(temp, path);
        }
    }

    static class Csv
    {
        // Fields of one line. Quoted fields may contain commas; a doubled quote is a quote.
        public static string[] Split(string line)
        {
            List<string> fields = new List<string>();
            StringBuilder cur = new StringBuilder();
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"')
                {
                    if (quoted && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; }
                    else quoted = !quoted;
                }
                else if (c == ',' && !quoted) { fields.Add(Unguard(cur.ToString())); cur.Length = 0; }
                else cur.Append(c);
            }
            fields.Add(Unguard(cur.ToString()));
            return fields.ToArray();
        }

        public static string Join(params string[] fields)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < fields.Length; i++)
            {
                string f = (fields[i] ?? "").Replace('\r', ' ').Replace('\n', ' ');
                // a leading = + - @ would run as a formula if the file is opened in a spreadsheet
                if (f.Length > 1 && "=+-@".IndexOf(f[0]) >= 0 && !IsNumber(f)) f = "'" + f;
                if (i > 0) sb.Append(',');
                if (f.IndexOfAny(new char[] { ',', '"' }) >= 0) sb.Append('"').Append(f.Replace("\"", "\"\"")).Append('"');
                else sb.Append(f);
            }
            return sb.ToString();
        }

        // Takes off the ' that Join puts in front of anything a spreadsheet would run.
        static string Unguard(string f) { return f.Length > 2 && f[0] == '\'' && "=+-@".IndexOf(f[1]) >= 0 ? f.Substring(1) : f; }

        static bool IsNumber(string s)
        {
            double unused;
            return double.TryParse(s, NumberStyles.Float, Fmt.Inv, out unused);
        }

        static readonly object gate = new object();
        static readonly Dictionary<string, StringBuilder> waiting = new Dictionary<string, StringBuilder>();

        // Adds a line. If the file is open elsewhere (say in Excel) the line waits and goes out with the next one.
        public static void Append(string path, string header, string line)
        {
            lock (gate)
            {
                StringBuilder pending;
                if (!waiting.TryGetValue(path, out pending)) { pending = new StringBuilder(); waiting[path] = pending; }
                pending.Append(line).Append("\r\n");
                try
                {
                    bool fresh = !File.Exists(path);
                    if (!fresh && new FileInfo(path).Length > 5 * 1024 * 1024)
                    {
                        string old = Path.Combine(Path.GetDirectoryName(path), Path.GetFileNameWithoutExtension(path) + ".old.csv");
                        File.Delete(old);
                        File.Move(path, old);
                        fresh = true;
                    }
                    File.AppendAllText(path, (fresh ? header + "\r\n" : "") + pending);
                    pending.Length = 0;
                }
                catch (Exception)
                {
                    if (pending.Length > 256 * 1024) pending.Length = 0; // give up rather than grow without limit
                }
            }
        }

        // The last 'max' data rows, oldest first; an unreadable or missing file gives none.
        public static List<string[]> Read(string path, int max)
        {
            List<string[]> rows = new List<string[]>();
            try
            {
                if (!File.Exists(path)) return rows;
                string[] lines;
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (StreamReader r = new StreamReader(fs)) lines = r.ReadToEnd().Split(new string[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = Math.Max(1, lines.Length - max); i < lines.Length; i++) rows.Add(Split(lines[i]));
            }
            catch (Exception ex) { Log.Write("Couldn't read " + Path.GetFileName(path) + ": " + ex.Message); }
            return rows;
        }
    }

    // Changes one "key = value" line in the settings file, keeping every other line (and the notes) as they are.
    static class Ini
    {
        public static void SetValue(string file, string section, string key, string value)
        {
            List<string> lines = File.Exists(file) ? new List<string>(File.ReadAllLines(file)) : new List<string>();
            string current = "";
            int header = -1, lastInSection = -1;
            for (int i = 0; i < lines.Count; i++)
            {
                string raw = lines[i];
                int semi = raw.IndexOf(';');
                string body = (semi >= 0 ? raw.Substring(0, semi) : raw).Trim();
                if (body.StartsWith("[") && body.EndsWith("]"))
                {
                    if (current == section) break;
                    current = body.Substring(1, body.Length - 2).Trim().ToLowerInvariant();
                    if (current == section) { header = i; lastInSection = i; }
                    continue;
                }
                if (current != section || body.Length == 0) continue;
                lastInSection = i;
                int eq = body.IndexOf('=');
                if (eq > 0 && body.Substring(0, eq).Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    int rawEq = raw.IndexOf('=');
                    string note = semi > rawEq ? "   " + raw.Substring(semi) : "";
                    lines[i] = raw.Substring(0, rawEq + 1) + " " + value + note;
                    Files.Replace(file, lines);
                    return;
                }
            }
            if (header < 0)
            {
                lines.Add("");
                lines.Add("[" + section + "]");
                lines.Add(key + " = " + value);
            }
            else
            {
                lines.Insert(lastInSection + 1, key + " = " + value);
            }
            Files.Replace(file, lines);
        }
    }

    // settings.ini. Values are read as "section.name". Safe to call from any thread.
    class Settings
    {
        readonly string file;
        readonly object gate = new object();
        Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        List<KeyValuePair<string, string>> keys = new List<KeyValuePair<string, string>>();
        DateTime stamp = DateTime.MinValue;

        public Settings(string path)
        {
            file = path;
            Reload();
        }

        public string FilePath { get { return file; } }

        // Reads the file again if it has changed. True if it had.
        public bool Reload()
        {
            lock (gate)
            {
                DateTime now = File.Exists(file) ? File.GetLastWriteTimeUtc(file) : DateTime.MinValue;
                if (now == stamp) return false;
                Dictionary<string, string> v = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                List<KeyValuePair<string, string>> k = new List<KeyValuePair<string, string>>();
                try
                {
                    if (File.Exists(file)) Parse(File.ReadAllLines(file), v, k);
                }
                catch (IOException) { return false; } // half-written or locked: next time
                values = v;
                keys = k;
                stamp = now;
                return true;
            }
        }

        public static void Parse(string[] lines, Dictionary<string, string> values, List<KeyValuePair<string, string>> keyColours)
        {
            string section = "";
            foreach (string raw in lines)
            {
                int semi = raw.IndexOf(';');
                string line = (semi >= 0 ? raw.Substring(0, semi) : raw).Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("[") && line.EndsWith("]")) { section = line.Substring(1, line.Length - 2).Trim().ToLowerInvariant(); continue; }
                int eq = line.LastIndexOf('=');
                if (eq <= 0) continue;
                string left = line.Substring(0, eq).Trim(), right = line.Substring(eq + 1).Trim();
                if (section == "keys") keyColours.Add(new KeyValuePair<string, string>(left, right));
                else values[section + "." + left] = right;
            }
        }

        // Key colours, in file order (later ones win).
        public List<KeyValuePair<string, string>> KeyColours { get { lock (gate) return new List<KeyValuePair<string, string>>(keys); } }

        public string Text(string name, string fallback)
        {
            string v;
            lock (gate) return values.TryGetValue(name, out v) && v.Length > 0 ? v : fallback;
        }

        public int Number(string name, int fallback, int low, int high)
        {
            int v;
            if (!int.TryParse(Text(name, ""), NumberStyles.Integer, Fmt.Inv, out v)) v = fallback;
            return v < low ? low : v > high ? high : v;
        }

        public bool On(string name, bool fallback) { return Number(name, fallback ? 1 : 0, 0, 1) == 1; }

        // False if it couldn't be saved. The new value still applies until GpuSnooze closes.
        public bool Set(string name, string value)
        {
            int dot = name.IndexOf('.');
            bool saved = true;
            lock (gate)
            {
                try
                {
                    Ini.SetValue(file, name.Substring(0, dot), name.Substring(dot + 1), value);
                }
                catch (Exception ex) { saved = false; Log.Write("Couldn't save " + name + " in settings.ini: " + ex.Message); }
                values[name] = value;
                if (saved && name.StartsWith("keys.", StringComparison.OrdinalIgnoreCase)) { stamp = DateTime.MinValue; Reload(); }
                try { stamp = File.GetLastWriteTimeUtc(file); } catch (IOException) { }
            }
            return saved;
        }

        public bool Set(string name, bool on) { return Set(name, on ? "1" : "0"); }
        public bool Set(string name, int value) { return Set(name, value.ToString(Fmt.Inv)); }
    }

    static class Fmt
    {
        public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string Dur(double seconds)
        {
            if (seconds < 59.5) return Math.Round(seconds).ToString("0", Inv) + " s";
            long m = (long)Math.Round(seconds / 60);
            if (m < 60) return m + " min";
            return (m / 60) + " h " + (m % 60).ToString("00", Inv) + " min";
        }

        public static string Watts(double w) { return double.IsNaN(w) ? "?" : w.ToString("0.0", Inv) + " W"; }
        public static string N(double v, string format) { return double.IsNaN(v) ? "" : v.ToString(format, Inv); }
        public static string Count(int n, string one, string many) { return n + " " + (n == 1 ? one : many); }
        public static string Stamp(DateTime t) { return t.ToString("s", Inv); }

        public static bool Time(string text, out DateTime t)
        {
            return DateTime.TryParse(text, Inv, DateTimeStyles.None, out t);
        }

        public static double Dbl(string text)
        {
            double v;
            return double.TryParse(text, NumberStyles.Float, Inv, out v) ? v : double.NaN;
        }

        public static int Int(string text, int fallback)
        {
            int v;
            return int.TryParse(text, NumberStyles.Integer, Inv, out v) ? v : fallback;
        }
    }
}
