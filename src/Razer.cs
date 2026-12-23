// Razer Blade keyboard lighting, for people who'd rather not run Synapse.
//
// Protocol: Razer's 90-byte HID feature reports, as documented by the OpenRazer and OpenRGB projects and checked on a
// Razer Blade 14 (2021). The only commands sent are: read and set brightness, send colours, show them (without storing
// them in the keyboard), read and set normal mode, read firmware version. Nothing is written to flash memory.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

namespace GpuSnooze
{
    class RazerKeyboard : IDisposable
    {
        public const int Rows = 6;
        public const int Cols = 16;
        public const ushort RazerVid = 0x1532;
        const int ReportLength = 91; // report id 0 + 90-byte Razer report

        public static readonly Dictionary<string, List<int[]>> KeyCells = BuildKeyMap();

        SafeFileHandle handle;
        byte transactionId;
        public string DevicePath;
        public string LastError = "";

        // When GpuSnooze last talked to the keyboard. The keyboard counts this as activity (its lights stay on
        // while it is being read), so on battery GpuSnooze keeps quiet while you're away.
        public static int LastTrafficTick = Environment.TickCount;

        // Key positions on the keyboard's own 6 x 16 grid, as used by the Razer Blade 14 (2021), UK layout.
        // Names are not case sensitive; several names can point at one key.
        static Dictionary<string, List<int[]>> BuildKeyMap()
        {
            Dictionary<string, List<int[]>> m = new Dictionary<string, List<int[]>>();
            Add(m, "Esc|Escape", 0, 1);
            for (int i = 1; i <= 12; i++) Add(m, "F" + i, 0, i + 1);
            Add(m, "Delete|Del", 0, 14);
            Add(m, "Power", 0, 15);

            Add(m, "Backtick|Tilde|Grave", 1, 1);
            for (int i = 1; i <= 9; i++) Add(m, i.ToString(CultureInfo.InvariantCulture), 1, i + 1);
            Add(m, "0", 1, 11);
            Add(m, "Minus|Dash", 1, 12);
            Add(m, "Equals|Equal|Plus", 1, 13);
            Add(m, "Backspace", 1, 15);

            Add(m, "Tab", 2, 1);
            string top = "QWERTYUIOP";
            for (int i = 0; i < top.Length; i++) Add(m, top[i].ToString(), 2, i + 2);
            Add(m, "LeftBracket|StartSquareBracket", 2, 12);
            Add(m, "RightBracket|EndSquareBracket", 2, 13);
            Add(m, "Enter|Return", 2, 14);

            Add(m, "Caps|CapsLock", 3, 1);
            string home = "ASDFGHJKL";
            for (int i = 0; i < home.Length; i++) Add(m, home[i].ToString(), 3, i + 2);
            Add(m, "Semicolon", 3, 11);
            Add(m, "Quote|Apostrophe", 3, 12);
            Add(m, "Hash|Extra1", 3, 13);

            Add(m, "LeftShift|LShift", 4, 1);
            Add(m, "Backslash", 4, 2);
            string bottom = "ZXCVBNM";
            for (int i = 0; i < bottom.Length; i++) Add(m, bottom[i].ToString(), 4, i + 3);
            Add(m, "Comma", 4, 10);
            Add(m, "Period|Dot", 4, 11);
            Add(m, "Slash|ForwardSlash", 4, 12);
            Add(m, "RightShift|RShift", 4, 15);

            Add(m, "LeftCtrl|LCtrl", 5, 1);
            Add(m, "Fn|LeftFunction", 5, 2);
            Add(m, "Win|Windows|Window", 5, 3);
            Add(m, "LeftAlt|LAlt", 5, 5);
            Add(m, "RightAlt|RAlt|AltGr", 5, 9);
            Add(m, "RightCtrl|RCtrl", 5, 11);
            Add(m, "Left|LeftArrow", 5, 12);
            Add(m, "Up|UpArrow", 5, 13);
            Add(m, "Right|RightArrow", 5, 14);
            Add(m, "Down|DownArrow", 5, 15);
            // The space bar has no documented position; these are the unused cells in the bottom row.
            Add(m, "Space|Spacebar", 5, 4);
            Add(m, "Space|Spacebar", 5, 6);
            Add(m, "Space|Spacebar", 5, 7);
            Add(m, "Space|Spacebar", 5, 8);
            Add(m, "Space|Spacebar", 5, 10);
            return m;
        }

        static void Add(Dictionary<string, List<int[]>> m, string names, int row, int col)
        {
            foreach (string n in names.Split('|'))
            {
                string k = n.ToLowerInvariant();
                List<int[]> list;
                if (!m.TryGetValue(k, out list)) { list = new List<int[]>(); m[k] = list; }
                list.Add(new int[] { row, col });
            }
        }

        public static RazerKeyboard Open(ushort productId, bool verbose)
        {
            Guid hidGuid;
            Native.HidD_GetHidGuid(out hidGuid);
            string want = "vid_" + RazerVid.ToString("x4") + "&pid_" + productId.ToString("x4");
            List<string> paths = new List<string>();
            foreach (string p in Native.DevicePaths(hidGuid))
                if (p.ToLowerInvariant().Contains(want)) paths.Add(p);

            if (paths.Count == 0)
            {
                Log.Write("No Razer keyboard with product id 0x" + productId.ToString("X4") + " found.");
                return null;
            }

            // The control interface is USB interface 2 (mi_02) on the tested laptop; try that first.
            paths.Sort(delegate(string a, string b)
            {
                int pa = a.ToLowerInvariant().Contains("mi_02") ? 0 : 1;
                int pb = b.ToLowerInvariant().Contains("mi_02") ? 0 : 1;
                return pa != pb ? pa.CompareTo(pb) : string.CompareOrdinal(a, b);
            });

            foreach (string p in paths)
            {
                // Windows keeps keyboards and mice for itself, but feature reports still work on a handle opened with no access rights.
                SafeFileHandle h = Native.CreateFile(p, 0, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING, 0, IntPtr.Zero);
                if (h.IsInvalid)
                {
                    if (verbose) Log.Write("  can't open " + p + " (error " + Marshal.GetLastWin32Error() + ")");
                    continue;
                }

                HIDP_CAPS caps = new HIDP_CAPS();
                IntPtr pre;
                bool capsOk = false;
                if (Native.HidD_GetPreparsedData(h, out pre))
                {
                    capsOk = Native.HidP_GetCaps(pre, out caps) == Native.HIDP_STATUS_SUCCESS;
                    Native.HidD_FreePreparsedData(pre);
                }
                if (verbose)
                {
                    Log.Write("  " + p);
                    Log.Write("    usage page 0x" + caps.UsagePage.ToString("X4") + ", usage 0x" + caps.Usage.ToString("X4") + ", feature report " + caps.FeatureReportByteLength + " bytes");
                }
                if (!capsOk || caps.FeatureReportByteLength != ReportLength) { h.Dispose(); continue; }

                RazerKeyboard kb = new RazerKeyboard();
                kb.handle = h;
                kb.DevicePath = p;
                foreach (byte tid in new byte[] { 0x3F, 0xFF, 0x1F })
                {
                    kb.transactionId = tid;
                    int level = kb.GetBrightness();
                    if (level >= 0)
                    {
                        if (verbose) Log.Write("    answers with transaction id 0x" + tid.ToString("X2") + "; keyboard brightness is " + level + "/255");
                        return kb;
                    }
                    if (verbose) Log.Write("    no answer with transaction id 0x" + tid.ToString("X2") + ": " + kb.LastError);
                }
                kb.Dispose();
            }
            Log.Write("Found the Razer keyboard but none of its " + paths.Count + " HID interfaces answered.");
            return null;
        }

        byte[] Transact(byte commandClass, byte commandId, byte dataSize, byte[] args)
        {
            byte[] request = new byte[ReportLength];
            // request[0] is the HID report id (0). The Razer report starts at request[1].
            request[2] = transactionId;
            request[6] = dataSize;
            request[7] = commandClass;
            request[8] = commandId;
            if (args != null) Array.Copy(args, 0, request, 9, Math.Min(args.Length, 80));
            byte crc = 0;
            for (int i = 3; i <= 88; i++) crc ^= request[i]; // XOR of report bytes 2..87
            request[89] = crc;
            LastTrafficTick = Environment.TickCount;

            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (!Native.HidD_SetFeature(handle, request, request.Length))
                {
                    LastError = "sending failed (error " + Marshal.GetLastWin32Error() + ")";
                    Thread.Sleep(20);
                    continue;
                }
                for (int poll = 0; poll < 8; poll++)
                {
                    Thread.Sleep(poll == 0 ? 1 : 10);
                    byte[] reply = new byte[ReportLength];
                    if (!Native.HidD_GetFeature(handle, reply, reply.Length))
                    {
                        LastError = "reading the reply failed (error " + Marshal.GetLastWin32Error() + ")";
                        break;
                    }
                    byte status = reply[1];
                    if (status == 0x00 || status == 0x01) { LastError = "keyboard busy"; continue; }
                    if (reply[7] != commandClass || reply[8] != commandId) { LastError = "reply was for a different command"; continue; }
                    if (status == 0x02) return reply;
                    if (status == 0x03) LastError = "keyboard reported a failure";
                    else if (status == 0x04) LastError = "keyboard timed out";
                    else if (status == 0x05) LastError = "command not supported";
                    else LastError = "unexpected status 0x" + status.ToString("X2");
                    return null;
                }
            }
            return null;
        }

        public int GetBrightness()
        {
            byte[] reply = Transact(0x0E, 0x84, 0x02, new byte[] { 0x01 });
            return reply == null ? -1 : reply[10];
        }

        public bool SetBrightness(int level)
        {
            return Transact(0x0E, 0x04, 0x02, new byte[] { 0x01, (byte)level }) != null;
        }

        // 0 = normal mode (the keyboard runs on its own), 3 = driver mode (software such as Synapse in charge); -1 = unknown
        public int GetDeviceMode()
        {
            byte[] reply = Transact(0x00, 0x84, 0x02, null);
            return reply == null ? -1 : reply[9];
        }

        public bool SetNormalMode()
        {
            return Transact(0x00, 0x04, 0x02, new byte[] { 0x00, 0x00 }) != null;
        }

        public string GetFirmware()
        {
            byte[] reply = Transact(0x00, 0x81, 0x02, null);
            return reply == null ? "unknown" : reply[9] + "." + reply[10];
        }

        public bool SetFrame(byte[,,] frame)
        {
            for (int row = 0; row < Rows; row++)
            {
                byte[] args = new byte[4 + Cols * 3];
                args[0] = 0xFF;              // frame id
                args[1] = (byte)row;
                args[2] = 0;                 // first column
                args[3] = (byte)(Cols - 1);  // last column
                for (int col = 0; col < Cols; col++)
                {
                    args[4 + col * 3] = frame[row, col, 0];
                    args[5 + col * 3] = frame[row, col, 1];
                    args[6 + col * 3] = frame[row, col, 2];
                }
                if (Transact(0x03, 0x0B, 0x46, args) == null)
                {
                    LastError = "row " + row + ": " + LastError;
                    return false;
                }
            }
            // Show the frame we just sent: custom-frame effect, not stored to flash.
            return Transact(0x03, 0x0A, 0x02, new byte[] { 0x05, 0x00 }) != null;
        }

        public void Dispose()
        {
            if (handle != null) handle.Dispose();
        }
    }

    // Notices key presses on the laptop's own keyboard (not what is typed: only that a key was pressed),
    // so GpuSnooze can tell a key press that wakes the keyboard lights from a change made with the Fn keys.
    // Raw input is delivered as an ordinary message, so it never slows typing down.
    class KeyWatcher : NativeWindow, IDisposable
    {
        public const int BurstGapMs = 1500;                 // a key press after this long a rest starts a new burst of typing
        public static volatile bool Active;
        public static volatile int LastKeyTick = Environment.TickCount;
        public static volatile int BurstStartTick;          // first key press of the current burst
        public static volatile int BurstRestMs;             // how long the keyboard had rested before it
        public static readonly AutoResetEvent KeyEvent = new AutoResetEvent(false);
        readonly Dictionary<IntPtr, bool> isLaptopKeyboard = new Dictionary<IntPtr, bool>();
        readonly int headerSize = Marshal.SizeOf(typeof(RAWINPUTHEADER));
        readonly string want;

        public KeyWatcher(ushort productId)
        {
            want = "VID_" + RazerKeyboard.RazerVid.ToString("X4") + "&PID_" + productId.ToString("X4");
            CreateParams cp = new CreateParams();
            cp.Parent = new IntPtr(-3); // message-only window
            CreateHandle(cp);
            RAWINPUTDEVICE[] d = new RAWINPUTDEVICE[1];
            d[0].UsagePage = 0x01;
            d[0].Usage = 0x06;          // keyboards
            d[0].Flags = 0x100;         // RIDEV_INPUTSINK: also while another app has the focus
            d[0].Target = Handle;
            Active = Native.RegisterRawInputDevices(d, 1, Marshal.SizeOf(typeof(RAWINPUTDEVICE)));
            if (!Active) Log.Write("Couldn't watch for key presses (error " + Marshal.GetLastWin32Error() + "); using the general idle time instead.");
        }

        public void Dispose()
        {
            RAWINPUTDEVICE[] d = new RAWINPUTDEVICE[1];
            d[0].UsagePage = 0x01;
            d[0].Usage = 0x06;
            d[0].Flags = 0x1;           // RIDEV_REMOVE
            Native.RegisterRawInputDevices(d, 1, Marshal.SizeOf(typeof(RAWINPUTDEVICE)));
            Active = false;
            DestroyHandle();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x00FF) // WM_INPUT
            {
                try { OnInput(m.LParam); } catch { }
            }
            base.WndProc(ref m);
        }

        void OnInput(IntPtr raw)
        {
            byte[] buf = new byte[headerSize];
            int size = headerSize;
            if (Native.GetRawInputData(raw, 0x10000005, buf, ref size, headerSize) <= 0) return; // RID_HEADER
            if (BitConverter.ToInt32(buf, 0) != 1) return; // RIM_TYPEKEYBOARD
            IntPtr device = IntPtr.Size == 8 ? new IntPtr(BitConverter.ToInt64(buf, 8)) : new IntPtr(BitConverter.ToInt32(buf, 8));
            if (!IsLaptopKeyboard(device)) return;
            int now = Environment.TickCount;
            int rest = unchecked(now - LastKeyTick);
            if (rest >= BurstGapMs)
            {
                BurstRestMs = rest;
                BurstStartTick = now;
            }
            LastKeyTick = now;
            KeyEvent.Set();
        }

        bool IsLaptopKeyboard(IntPtr device)
        {
            if (device == IntPtr.Zero) return false;
            bool yes;
            if (isLaptopKeyboard.TryGetValue(device, out yes)) return yes;
            int chars = 0;
            Native.GetRawInputDeviceInfo(device, 0x20000007, null, ref chars); // RIDI_DEVICENAME
            StringBuilder sb = new StringBuilder(chars + 1);
            yes = chars > 0 && Native.GetRawInputDeviceInfo(device, 0x20000007, sb, ref chars) > 0 &&
                  sb.ToString().IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0;
            isLaptopKeyboard[device] = yes;
            return yes;
        }
    }

    // Keyboard colours and brightness for a Razer Blade, in place of Synapse. Off unless you turn it on.
    //
    // How the keyboard behaves (found by testing): after a short rest it switches its own lights off, and a key press
    // brings them back with its own rainbow effect at its own brightness. Being read over USB counts as activity. So:
    //   on battery   it's left alone while you're away; the first key press after a rest puts your colours back
    //   plugged in   (optional) the brightness is read every few seconds, which keeps the lights on
    // Any other brightness change is taken as the Fn keys, and kept.
    class KeyLights
    {
        // Laptops this has been tested on. Nothing is ever sent to any other.
        public static readonly ushort[] Tested = new ushort[] { 0x0270 };
        public static readonly string[] TestedNames = new string[] { "Razer Blade 14 (2021)" };

        const int KeepAliveMs = 4000, RefreshAfterMs = 5000;

        readonly Settings settings;
        readonly ushort productId;
        readonly AutoResetEvent applyNow = new AutoResetEvent(false);
        readonly ManualResetEvent stopping = new ManualResetEvent(false);
        Thread thread;
        KeyWatcher watcher;
        RazerKeyboard kb;

        byte[,,] frame;
        int preferred = -1, prevRead = -1, overrideMains = -1, overrideBattery = -1, wakeLevel = 90, handledBurst;
        int lastKeepAlive = Environment.TickCount, lastOpenFail = Environment.TickCount - 60000;
        bool onBattery;
        volatile bool forgetFn;
        public volatile string Status = "Off";

        // The product id if this laptop has a keyboard GpuSnooze knows, otherwise 0. Only looks at the device list.
        public static ushort Detect()
        {
            Guid hid;
            Native.HidD_GetHidGuid(out hid);
            foreach (string p in Native.DevicePaths(hid))
                foreach (ushort id in Tested)
                    if (p.IndexOf("vid_1532&pid_" + id.ToString("x4"), StringComparison.OrdinalIgnoreCase) >= 0) return id;
            return 0;
        }

        // "Razer Blade 16 - RZ09-0510" and so on, or null if this isn't a Razer laptop.
        public static string RazerModel()
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
            {
                string maker = k == null ? null : k.GetValue("SystemManufacturer") as string;
                return maker != null && maker.IndexOf("Razer", StringComparison.OrdinalIgnoreCase) >= 0 ? (k.GetValue("SystemProductName") as string ?? "Razer laptop") : null;
            }
        }

        public KeyLights(Settings settings, ushort productId)
        {
            this.settings = settings;
            this.productId = productId;
        }

        public bool Running { get { return thread != null; } }

        // Call on the window's thread: key presses arrive as window messages.
        public void Start()
        {
            if (thread != null) return;
            if (watcher == null) watcher = new KeyWatcher(productId);
            stopping.Reset();
            thread = new Thread(Run);
            thread.IsBackground = true;
            thread.Name = "BladeBattery keyboard";
            thread.Start();
        }

        public void Stop()
        {
            if (thread == null) return;
            stopping.Set();
            thread.Join(3000);
            thread = null;
            if (watcher != null) watcher.Dispose();
            watcher = null;
            Drop();
            Status = "Off";
        }

        // Put colours and brightness on again (plugged in or out, woke, unlocked, settings changed).
        public void Apply(bool forgetFnChoice)
        {
            if (forgetFnChoice) forgetFn = true;
            applyNow.Set();
        }

        public static bool ParseColour(string text, out byte r, out byte g, out byte b)
        {
            r = g = b = 0;
            string t = text.Trim().TrimStart('#');
            int v;
            if (t.Length != 6 || !int.TryParse(t, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out v)) return false;
            r = (byte)(v >> 16); g = (byte)(v >> 8); b = (byte)v;
            return true;
        }

        // The colours in [keys], as the keyboard's own grid. Lines with a mistake are skipped and logged.
        public static byte[,,] BuildFrame(List<KeyValuePair<string, string>> lines)
        {
            byte[,,] f = new byte[RazerKeyboard.Rows, RazerKeyboard.Cols, 3];
            List<KeyValuePair<string, string>> all = new List<KeyValuePair<string, string>>();
            all.Add(new KeyValuePair<string, string>("all", "#FFFFFF"));
            all.AddRange(lines);
            foreach (KeyValuePair<string, string> line in all)
            {
                byte r, g, b;
                if (!ParseColour(line.Value, out r, out g, out b)) { Log.Write("Keyboard: '" + line.Value + "' isn't a colour like #00FF00."); continue; }
                foreach (string name in line.Key.Split(new char[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    List<int[]> cells;
                    if (name.Equals("all", StringComparison.OrdinalIgnoreCase))
                    {
                        for (int row = 0; row < RazerKeyboard.Rows; row++)
                            for (int col = 0; col < RazerKeyboard.Cols; col++) { f[row, col, 0] = r; f[row, col, 1] = g; f[row, col, 2] = b; }
                    }
                    else if (RazerKeyboard.KeyCells.TryGetValue(name.ToLowerInvariant(), out cells))
                    {
                        foreach (int[] c in cells) { f[c[0], c[1], 0] = r; f[c[0], c[1], 1] = g; f[c[0], c[1], 2] = b; }
                    }
                    else Log.Write("Keyboard: there's no key called '" + name + "'.");
                }
            }
            return f;
        }

        bool KeepingLit { get { return !onBattery && preferred > 0 && settings.On("keyboard.keep_lit_on_mains", true); } }

        void Run()
        {
            Guarded(delegate { ApplyAll(); });
            WaitHandle[] handles = new WaitHandle[] { stopping, applyNow, KeyWatcher.KeyEvent };
            bool trailing = false;
            while (true)
            {
                int now = Environment.TickCount, wait = 5000;
                if (KeepingLit) wait = Math.Min(wait, Math.Max(0, unchecked(LastTouch() + KeepAliveMs - now)));
                if (trailing) wait = Math.Min(wait, Math.Max(0, unchecked(KeyWatcher.LastKeyTick + KeyWatcher.BurstGapMs - now)));
                int which = WaitHandle.WaitAny(handles, wait);
                if (which == 0) return;
                Guarded(delegate
                {
                    if (which == 1 || Native.OnBattery() != onBattery) { ApplyAll(); trailing = false; return; }
                    int burst = KeyWatcher.BurstStartTick;
                    if (which == 2)
                    {
                        trailing = true;
                        if (burst == handledBurst) return;
                        // First key after a rest: the lights may have just come back by themselves.
                        handledBurst = burst;
                        int rest = Math.Min(KeyWatcher.BurstRestMs, unchecked(burst - RazerKeyboard.LastTrafficTick));
                        Thread.Sleep(120);
                        Look(rest, rest >= RefreshAfterMs);
                    }
                    else if (trailing && unchecked(Environment.TickCount - KeyWatcher.LastKeyTick) >= KeyWatcher.BurstGapMs)
                    {
                        // Typing has stopped: one more look, to catch a change made with the Fn keys.
                        trailing = false;
                        if (unchecked(KeyWatcher.LastKeyTick - RazerKeyboard.LastTrafficTick) > 0) Look(0, false);
                    }
                    if (KeepingLit && unchecked(Environment.TickCount - LastTouch()) >= KeepAliveMs) KeepAlive();
                });
            }
        }

        int LastTouch() { return unchecked(RazerKeyboard.LastTrafficTick - lastKeepAlive) > 0 ? RazerKeyboard.LastTrafficTick : lastKeepAlive; }

        void Guarded(Action work)
        {
            try { work(); }
            catch (Exception ex) { Log.Write("Keyboard error: " + ex.Message); Drop(); }
        }

        void Drop()
        {
            if (kb != null) kb.Dispose();
            kb = null;
        }

        RazerKeyboard Open(bool patient)
        {
            if (kb != null) return kb;
            if (!patient && unchecked(Environment.TickCount - lastOpenFail) < 30000) return null; // don't hammer a missing keyboard
            kb = RazerKeyboard.Open(productId, false);
            for (int i = 0; kb == null && patient && i < 3; i++) // it can take a moment to come back after waking
            {
                if (stopping.WaitOne(2000)) return null;
                kb = RazerKeyboard.Open(productId, false);
            }
            if (kb == null) lastOpenFail = Environment.TickCount;
            return kb;
        }

        void ApplyAll()
        {
            onBattery = Native.OnBattery();
            if (forgetFn) { forgetFn = false; overrideMains = overrideBattery = -1; }
            frame = BuildFrame(settings.KeyColours);
            RazerKeyboard k = Open(true);
            if (k == null) { Status = "The keyboard isn't answering"; return; }
            int mode = k.GetDeviceMode();
            if (mode < 0)
            {
                Drop(); // the handle can go stale over a sleep: open it again, once
                k = Open(true);
                if (k == null) { Status = "The keyboard isn't answering"; return; }
                mode = k.GetDeviceMode();
            }
            if (mode > 0) { k.SetNormalMode(); Log.Write("Keyboard: another program (probably Synapse) had control; put it back to normal."); }
            int over = onBattery ? overrideBattery : overrideMains;
            int level = over >= 0 ? over : settings.Number(onBattery ? "keyboard.brightness_battery" : "keyboard.brightness_mains", onBattery ? 30 : 100, 0, 100) * 255 / 100;
            bool ok = k.SetFrame(frame) && k.SetBrightness(level);
            if (!ok) { Log.Write("Keyboard: " + k.LastError); Drop(); }
            preferred = prevRead = level;
            Status = ok ? "On, " + Math.Round(level / 2.55) + "% brightness" + (over >= 0 ? " (set with the Fn keys)" : "") : "The keyboard isn't answering";
        }

        // Only just after a key press. rest = how long the keyboard had been left alone (ms).
        void Look(int rest, bool resend)
        {
            RazerKeyboard k = Open(false);
            if (k == null) return;
            int now = k.GetBrightness();
            if (now == 0 && resend) { Thread.Sleep(300); now = k.GetBrightness(); } // still lighting up
            if (now < 0) { Drop(); return; }
            Decide(k, now, rest, resend);
        }

        void Decide(RazerKeyboard k, int now, int rest, bool resend)
        {
            int target = -1;
            if (now == prevRead) { if (resend && now > 0) target = now; }
            else if (now == 0) prevRead = 0; // turned off with the Fn keys: leave it off
            else if (preferred >= 0 && (prevRead == 0 || (now == wakeLevel && rest >= KeyWatcher.BurstGapMs)))
            {
                // It woke its own lights. Put your level back.
                if (prevRead == 0 && rest >= KeyWatcher.BurstGapMs) wakeLevel = now;
                target = prevRead = preferred;
            }
            else
            {
                preferred = prevRead = now;
                if (onBattery) overrideBattery = now; else overrideMains = now;
                Status = "On, " + Math.Round(now / 2.55) + "% brightness (set with the Fn keys)";
                if (resend) target = now;
            }
            if (target < 0) return;
            bool ok = (!resend || k.SetFrame(frame)) && (!resend && target == now || k.SetBrightness(target));
            if (!ok) { Log.Write("Keyboard: " + k.LastError); Drop(); }
        }

        void KeepAlive()
        {
            lastKeepAlive = Environment.TickCount;
            RazerKeyboard k = Open(false);
            if (k == null) return;
            int now = k.GetBrightness();
            if (now < 0) { Drop(); return; }
            if (now == prevRead) return;
            if (now == 0)
            {
                if (unchecked(Environment.TickCount - KeyWatcher.LastKeyTick) < 3000) { prevRead = 0; return; } // the Fn keys
                prevRead = preferred;
                Decide(k, preferred, 0, true);
                return;
            }
            Decide(k, now, 0, false);
        }
    }
}
