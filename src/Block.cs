// Keeping apps from opening the NVIDIA GPU, while it stays switched on and able to sleep.
//
// Why not switch it off: on the test laptop a disabled GPU used 24 W more than a sleeping one, because its driver is what
// lets the power be cut. And Windows' own "power saving" choice only changes which GPU an app prefers.
//
// How: an app has to load NVIDIA's driver files before it can open the GPU. While a small helper has those files open for
// itself alone, Windows tells the app the GPU isn't supported, and the GPU never wakes. Tested with DirectX 11 and 12,
// Vulkan and CUDA. OpenCL, and asking Windows for a list of video cards, still wake it. Nothing on disk is changed.
//
// Only SYSTEM's hold on those files counts, so the helper runs as a scheduled task. It's as simple as it can be:
//   - it holds only while this app is running and asking for it, on battery. If the app closes or crashes, it lets go
//   - it takes one yes-or-no from the app, and nothing else. All another program could do is turn the block on or off
//   - it waits for the GPU to be asleep first, so nothing already using it, such as a screen, is disturbed
//
// Shared by the app and the helper, so it uses nothing else from the app except Native.cs.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace GpuSnooze
{
    // When to hold. Kept apart from everything that touches Windows, so it can be tested.
    class BlockRules
    {
        public const double Asleep = 5;   // seconds the GPU must have been asleep before starting
        public const double Awake = 20;   // seconds awake, while held, that mean something needs it: a screen, most likely
        double since = double.NaN;
        bool awake, holding;

        public bool Hold(double now, bool wanted, bool onBattery, bool gpuAwake)
        {
            if (double.IsNaN(since) || gpuAwake != awake) { awake = gpuAwake; since = now; }
            if (!wanted || !onBattery) holding = false;
            else if (holding) holding = !(awake && now - since >= Awake);
            else holding = !awake && now - since >= Asleep;
            return holding;
        }
    }

    static class Block
    {
        public const string HelperVersion = "1"; // goes up when this file or helper/Helper.cs changes in a way that matters
        internal static string WantName = @"Global\BladeBatteryBlockGpu", NudgeName = @"Global\BladeBatteryBlockGpuNudge";
        static readonly Guid DisplayClass = new Guid("4d36e968-e325-11ce-bfc1-08002be10318"), PowerDataKey = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0");

        public static string Dir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "BladeBattery GPU block"); } }
        public static string StateFile { get { return Path.Combine(Dir, "block.ini"); } }
        static string LogFile { get { return Path.Combine(Dir, "block.log"); } }

        // ---------- the files ----------
        // The parts of NVIDIA's driver that apps load, as the driver's own registry entry lists them.
        public static List<string> Files()
        {
            List<string> files = new List<string>();
            using (RegistryKey all = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
            {
                if (all == null) return files;
                foreach (string name in all.GetSubKeyNames())
                {
                    int number;
                    if (!int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out number)) continue; // the others aren't devices
                    try
                    {
                        using (RegistryKey d = all.OpenSubKey(name))
                        {
                            if (d == null || Convert.ToString(d.GetValue("DriverDesc"), CultureInfo.InvariantCulture).IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) < 0) continue;
                            foreach (string v in new string[] { "UserModeDriverName", "OpenGLDriverName", "OpenCLDriverName", "VulkanDriverName" })
                                foreach (string kind in new string[] { v, v + "Wow" })
                                {
                                    object o = d.GetValue(kind);
                                    foreach (string f in o as string[] ?? (o is string ? new string[] { (string)o } : new string[0])) Add(files, f);
                                }
                        }
                    }
                    catch (SecurityException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            if (files.Count > 0)
            {
                Add(files, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvcuda.dll"));
                Add(files, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86), "nvcuda.dll"));
            }
            return files;
        }

        static void Add(List<string> files, string f)
        {
            if (string.IsNullOrEmpty(f) || !Path.IsPathRooted(f) || !File.Exists(f)) return;
            if (!files.Exists(delegate(string x) { return x.Equals(f, StringComparison.OrdinalIgnoreCase); })) files.Add(f);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint how, uint flags, IntPtr template);

        static SafeFileHandle Open(string file, uint share) { return CreateFile(file, 0x80000000, share, IntPtr.Zero, 3, 0x80, IntPtr.Zero); } // to read, if it exists

        // Is something holding the driver now? What an app would find.
        public static bool IsHeld(List<string> files)
        {
            if (files.Count == 0) return false;
            using (SafeFileHandle h = Open(files[0], 7)) return h.IsInvalid && Marshal.GetLastWin32Error() == 32; // in use by another program
        }

        // ---------- the app's side ----------
        static List<string> known;

        public static bool Installed { get { return File.Exists(StateFile); } }

        public static bool Holding
        {
            get
            {
                if (known == null) known = Files();
                return IsHeld(known);
            }
        }

        // The app's request. It exists only as long as the app does, so it can't be left on by accident.
        public class Request : IDisposable
        {
            readonly EventWaitHandle want = new EventWaitHandle(false, EventResetMode.ManualReset, WantName), nudge = new EventWaitHandle(false, EventResetMode.AutoReset, NudgeName);
            bool on;

            public bool On
            {
                get { return on; }
                set
                {
                    if (on == value) return;
                    on = value;
                    if (value) want.Set(); else want.Reset();
                    nudge.Set(); // so the helper acts at once
                }
            }

            public void Dispose() { On = false; want.Dispose(); nudge.Dispose(); }
        }

        // ---------- the helper's side ----------
        static bool Wanted()
        {
            try { using (EventWaitHandle w = EventWaitHandle.OpenExisting(WantName, System.Security.AccessControl.EventWaitHandleRights.Synchronize)) return w.WaitOne(0); }
            catch (WaitHandleCannotBeOpenedException) { return false; } // the app isn't running
            catch (UnauthorizedAccessException) { return false; }
        }

        static void Pause(int ms)
        {
            try { using (EventWaitHandle n = EventWaitHandle.OpenExisting(NudgeName, System.Security.AccessControl.EventWaitHandleRights.Synchronize)) { n.WaitOne(ms); return; } }
            catch (WaitHandleCannotBeOpenedException) { }
            catch (UnauthorizedAccessException) { }
            Thread.Sleep(ms);
        }

        // Asking Plug and Play doesn't wake it. True also when it can't tell, which means no block.
        static bool GpuAwake()
        {
            foreach (string id in Native.DeviceIds(DisplayClass))
            {
                if (!id.StartsWith("PCI\\VEN_10DE", StringComparison.OrdinalIgnoreCase)) continue;
                byte[] raw = Native.DeviceProperty(id, PowerDataKey, 32, 64);
                if (raw == null || raw.Length < 8 || BitConverter.ToInt32(raw, 4) != 4) return true; // 4: off
                return false;
            }
            return true;
        }

        public static void Run() { Loop(Native.OnBattery, GpuAwake, Files, delegate { return false; }, 1000, 2000); }

        internal static void Loop(Func<bool> onBattery, Func<bool> gpuAwake, Func<List<string>> files, Func<bool> stop, int quick, int slow)
        {
            BlockRules rules = new BlockRules();
            List<SafeFileHandle> held = new List<SafeFileHandle>();
            List<string> waiting = null; // files still to be held; null while not blocking
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                while (!stop())
                {
                    bool battery = onBattery(), wanted = Wanted(), hold = false;
                    // On mains, or with nobody asking, there's no need to look at the GPU at all.
                    if (battery && wanted) hold = rules.Hold(clock.Elapsed.TotalSeconds, true, true, gpuAwake());
                    else rules.Hold(clock.Elapsed.TotalSeconds, false, battery, true);
                    if (hold)
                    {
                        bool begin = waiting == null;
                        if (begin) waiting = new List<string>(files()); // looked up afresh each time: a driver update moves them
                        for (int i = waiting.Count - 1; i >= 0; i--)
                        {
                            SafeFileHandle h = Open(waiting[i], 0); // for this program alone
                            if (h.IsInvalid) continue;              // being read by something at this moment: try again next time round
                            held.Add(h);
                            waiting.RemoveAt(i);
                        }
                        if (begin) Note("Blocking apps from the NVIDIA GPU (" + held.Count + " files held" + (waiting.Count > 0 ? ", " + waiting.Count + " still to come" : "") + ").");
                    }
                    else if (waiting != null)
                    {
                        LetGo(held);
                        waiting = null;
                        Note("Let go: " + (!battery ? "plugged in." : !wanted ? "allowed, or BladeBattery closed." : "the GPU is staying awake, so something needs it."));
                    }
                    Pause(battery && wanted && (waiting == null || waiting.Count > 0) ? quick : slow);
                }
            }
            finally { LetGo(held); }
        }

        static void LetGo(List<SafeFileHandle> held)
        {
            foreach (SafeFileHandle h in held) h.Dispose();
            held.Clear();
        }

        public static void Note(string text)
        {
            try
            {
                if (!Directory.Exists(Dir)) return;
                FileInfo f = new FileInfo(LogFile);
                if (f.Exists && f.Length > 100 * 1024) f.Delete();
                File.AppendAllText(LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + text + "\r\n");
            }
            catch (IOException) { } // a log that can't be written mustn't stop the job
            catch (UnauthorizedAccessException) { }
        }
    }
}
