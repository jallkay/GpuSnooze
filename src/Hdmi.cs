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

    // An NVIDIA card is more than its GPU: there's a sound controller, and sometimes a USB one. Windows gives each its own
    // power state, and the card only switches off when all of them are asleep. Reading these doesn't wake anything.
    static class NvidiaCard
    {
        static readonly Guid DisplayClass = new Guid("4d36e968-e325-11ce-bfc1-08002be10318"), SystemClass = new Guid("4d36e97d-e325-11ce-bfc1-08002be10318"), UsbClass = new Guid("36fc9e60-c465-11cf-8056-444553540000");

        public static bool IsNvidia(string id) { return id.StartsWith("PCI\\VEN_10DE", StringComparison.OrdinalIgnoreCase); }

        public static string Gpu() { return Native.DeviceIds(DisplayClass).Find(IsNvidia); }

        // Everything on the card apart from the GPU.
        public static List<string> OtherParts()
        {
            List<string> l = Native.DeviceIds(SystemClass).FindAll(IsNvidia);
            l.AddRange(Native.DeviceIds(UsbClass).FindAll(IsNvidia));
            return l;
        }

        public static bool IsOn(string id) { return IsOn(Native.DeviceProperty(id, new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 32, 64)); } // DEVPKEY_Device_PowerData

        internal static bool IsOn(byte[] power) { return power != null && power.Length >= 8 && BitConverter.ToInt32(power, 4) == 1; }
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
            if (battery)
                foreach (string id in Devices())
                    if (state.HasOff(id) && IsDisabled(id)) Settle(id);
            return ok;
        }

        // The sound device hangs off a sound controller, which is the other half of the NVIDIA card. If the device was
        // already off when the laptop started, nothing ever tells the controller it can sleep. While it's on, the whole card
        // has power, even with the GPU asleep: 35 W instead of 9 W on the test laptop. Turning the device on and off again
        // lets the controller go to sleep.
        static void Settle(string id)
        {
            string controller = Controller(id);
            string gpu = NvidiaCard.Gpu();
            if (controller == null || gpu == null) return;
            Settle(Native.OnBattery, delegate { return NvidiaCard.IsOn(gpu); }, delegate { return NvidiaCard.IsOn(controller); }, delegate(bool on) { return Set(id, on, true); }, Thread.Sleep, Note);
        }

        internal const int Sure = 8, Patience = 45, SleepsWithin = 20; // seconds

        internal static bool Settle(Func<bool> battery, Func<bool> gpuOn, Func<bool> partOn, Func<bool, bool> set, Action<int> wait, Action<string> note)
        {
            // Both halves may rightly be awake for a while after starting up, so it only counts with the GPU asleep.
            int alone = 0;
            for (int t = 0; alone < Sure; t++)
            {
                if (!battery() || !partOn()) return true; // plugged in: that has a run of its own coming
                if (t >= Patience) return false;          // the GPU is in use
                alone = gpuOn() ? 0 : alone + 1;
                wait(1000);
            }
            note("The NVIDIA card's sound part was still on with the GPU asleep, keeping the card powered. Turning it on and off again.");
            if (!set(true)) return false;
            for (int t = 0; t < SleepsWithin && partOn(); t++) wait(1000);
            if (!battery()) return true;
            if (!set(false)) return false;
            wait(3000);
            bool ok = !partOn();
            note(ok ? "The card can switch off now." : "It's still on.");
            return ok;
        }

        // The PCI device a sound device belongs to, if that's part of an NVIDIA card.
        static string Controller(string soundId)
        {
            string p = Native.DeviceText(soundId, new Guid("4340a6c5-93fa-4706-972c-7b648008a5a7"), 8); // DEVPKEY_Device_Parent
            return p != null && NvidiaCard.IsNvidia(p) ? p : null;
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
