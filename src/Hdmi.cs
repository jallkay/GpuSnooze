// Switching NVIDIA's HDMI sound device. Shared by the app and by the small helper that the scheduled task runs, so it
// uses nothing else from the app except Native.cs.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

namespace GpuSnooze
{
    // What the fix has done, kept next to the helper where only administrators can change it.
    class HdmiState
    {
        public string Mode = "battery";          // battery: off on battery only. always: off all the time.
        public string Helper = "";               // the helper's version
        public readonly List<string> Off = new List<string>(); // devices this fix turned off; only these are ever turned back on

        public static HdmiState Parse(IEnumerable<string> lines)
        {
            HdmiState s = new HdmiState();
            foreach (string line in lines)
            {
                if (line == "mode=always") s.Mode = "always";
                else if (line.StartsWith("helper=", StringComparison.Ordinal)) s.Helper = line.Substring(7);
                else if (line.StartsWith("off=", StringComparison.Ordinal) && Hdmi.IsNvidiaSound(line.Substring(4)) && !s.HasOff(line.Substring(4))) s.Off.Add(line.Substring(4));
            }
            return s;
        }

        public bool HasOff(string id) { return Off.Exists(delegate(string o) { return string.Equals(o, id, StringComparison.OrdinalIgnoreCase); }); }

        public string[] Lines()
        {
            List<string> l = new List<string>();
            l.Add("mode=" + Mode);
            l.Add("helper=" + Helper);
            foreach (string id in Off) l.Add("off=" + id);
            return l.ToArray();
        }
    }

    static class Hdmi
    {
        static readonly Guid MediaClass = new Guid("4d36e96c-e325-11ce-bfc1-08002be10318");

        public static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GpuSnooze"); } }
        public static string StateFile { get { return Path.Combine(Dir, "hdmi-sound.ini"); } }
        static string LogFile { get { return Path.Combine(Dir, "hdmi-sound.log"); } }

        public static bool IsNvidiaSound(string id) { return id.StartsWith("HDAUDIO\\FUNC_01&VEN_10DE", StringComparison.OrdinalIgnoreCase) && id.IndexOf('"') < 0; }

        // NVIDIA's sound-over-HDMI devices that are here now.
        public static List<string> Devices()
        {
            List<string> ids = new List<string>();
            foreach (string id in Native.DeviceIds(MediaClass)) if (IsNvidiaSound(id)) ids.Add(id);
            return ids;
        }

        public static bool IsDisabled(string id) { return Native.DeviceProblem(id) == 22; }
        // Not here at the moment: for example, the laptop maker's "eco" mode has switched the whole GPU off.
        public static bool IsMissing(string id) { return Native.DeviceProblem(id) < 0; }

        public static HdmiState Load() { return HdmiState.Parse(File.Exists(StateFile) ? File.ReadAllLines(StateFile) : new string[0]); }
        public static void Save(HdmiState s) { File.WriteAllLines(StateFile, s.Lines()); }

        // Off or on, to suit the power source. Whatever is about to be turned off is written down first.
        public static bool Switch(int settleMs)
        {
            Thread.Sleep(settleMs); // let the power source settle after plugging in or out
            HdmiState state = Load();
            bool battery = Native.OnBattery(), ok = true;
            foreach (string id in Devices())
            {
                bool isOff = IsDisabled(id);
                if (state.Mode == "always" || battery)
                {
                    if (isOff) continue;
                    if (!state.HasOff(id)) { state.Off.Add(id); Save(state); }
                    ok &= Set(id, false, battery);
                }
                else if (isOff && state.HasOff(id)) ok &= Set(id, true, battery);
            }
            return ok;
        }

        public static bool Set(string id, bool on, bool battery)
        {
            if (!IsNvidiaSound(id)) return false;
            int code = Tool("pnputil.exe", (on ? "/enable-device \"" : "/disable-device \"") + id + "\"");
            bool ok = code == 0 || code == 3010; // 3010: done, a restart is advised
            Note((battery ? "On battery" : "Plugged in") + ": NVIDIA HDMI sound " + (on ? "on" : "off") + (ok ? "." : " FAILED (pnputil code " + code + ")."));
            return ok;
        }

        // Windows' own tools, by full path so nothing else can stand in for them.
        public static int Tool(string exe, string arguments)
        {
            ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe), arguments);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WorkingDirectory = Environment.SystemDirectory;
            using (Process p = Process.Start(psi))
            {
                if (!p.WaitForExit(60000)) { try { p.Kill(); } catch (InvalidOperationException) { } return -1; }
                return p.ExitCode;
            }
        }

        public static void Note(string text)
        {
            try
            {
                FileInfo f = new FileInfo(LogFile);
                if (f.Exists && f.Length > 100 * 1024) f.Delete();
                File.AppendAllText(LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + text + "\r\n");
            }
            catch (Exception) { } // a log that can't be written mustn't stop the job
        }
    }
}
