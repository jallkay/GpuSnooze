// Start-up and the tray icon.
//
//   GpuSnooze.exe                 open the window (or, the first time, offer to install)
//   GpuSnooze.exe --tray          start quietly in the tray
//   GpuSnooze.exe --portable      run without installing
//   GpuSnooze.exe --data <dir>    keep settings and logs in another folder
//   GpuSnooze.exe --uninstall     put changes back and remove it
//   GpuSnooze.exe --admin <job>   used by GpuSnooze itself, after Windows has asked for permission (see Admin.cs)

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("BladeBattery")]
[assembly: AssemblyDescription("Shows what wakes your laptop's NVIDIA GPU, and helps you stop it")]
[assembly: AssemblyProduct("BladeBattery")]
[assembly: AssemblyCompany("BladeBattery contributors")]
[assembly: AssemblyCopyright("MIT licence")]
[assembly: AssemblyVersion("0.16.2.0")]
[assembly: AssemblyFileVersion("0.16.2.0")]
[assembly: AssemblyInformationalVersion(GpuSnooze.About.Version)]
[assembly: ComVisible(false)]

namespace GpuSnooze
{
    static class Program
    {
        const string RunningName = "Local\\GpuSnoozeRunning", ShowName = "Local\\GpuSnoozeShow", ExitName = "Local\\GpuSnoozeExit";
        static string startNext, startNextArgs;

        static string Arg(string[] args, string name)
        {
            for (int i = 0; i < args.Length - 1; i++) if (args[i] == name) return args[i + 1];
            return null;
        }

        [STAThread]
        static int Main(string[] args)
        {
            // The job with special rights comes first and touches nothing of the user's.
            string job = Arg(args, "--admin");
            if (job != null) return Admin.Run(job);

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (Admin.RaisedOnPurpose())
            {
                // With another person's password this would even install into, and read, the wrong account.
                MessageBox.Show("BladeBattery doesn't need \"Run as administrator\". Please open it normally. It asks for permission itself for the one fix that needs it.", About.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            try { Paths.Data = Arg(args, "--data") ?? Paths.DefaultData; }
            catch (Exception ex) { MessageBox.Show("BladeBattery can't use its data folder: " + ex.Message, About.Name); return 3; }
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log.Write("Window error: " + e.Exception); Log.Flush(); };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { Log.Write("Fatal error: " + e.ExceptionObject); Log.Flush(); };

            bool tray = Array.IndexOf(args, "--tray") >= 0, portable = Array.IndexOf(args, "--portable") >= 0;
            if (Array.IndexOf(args, "--uninstall") >= 0) return Setup.Uninstall();

            if (!tray && !portable && !Setup.RunningInstalled && Arg(args, "--data") == null)
            {
                bool startup;
                bool same = Setup.InstalledVersion() == About.Version;
                if (!same)
                {
                    string choice = Setup.Ask(out startup);
                    if (choice == null) return 0;
                    if (choice == "install")
                    {
                        try
                        {
                            StopRunningCopy();
                            Setup.Install(startup);
                            Log.Flush();
                            using (Process.Start(Setup.InstalledExe)) { }
                            return 0;
                        }
                        catch (Exception ex) { MessageBox.Show("Couldn't install: " + ex.Message, About.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning); return 4; }
                    }
                }
            }

            bool first;
            using (Mutex running = new Mutex(true, RunningName, out first))
            {
                if (!first)
                {
                    if (!tray) Signal(ShowName);
                    return 0;
                }
                using (EventWaitHandle show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowName))
                using (EventWaitHandle exit = new EventWaitHandle(false, EventResetMode.AutoReset, ExitName))
                {
                    exit.Reset();
                    Log.Write("BladeBattery " + About.Version + " started.");
                    using (Tray t = new Tray(show, exit, !tray)) Application.Run(t);
                    Log.Write("BladeBattery closed.");
                    Log.Flush();
                }
                running.ReleaseMutex();
            }
            if (startNext != null) using (Process.Start(startNext, startNextArgs)) { }
            return 0;
        }

        static bool Signal(string name)
        {
            try { using (EventWaitHandle e = EventWaitHandle.OpenExisting(name)) return e.Set(); }
            catch (WaitHandleCannotBeOpenedException) { return false; }
        }

        // Asks a running copy to close, and waits up to 8 seconds for it.
        public static void StopRunningCopy()
        {
            if (!Signal(ExitName)) return;
            for (int i = 0; i < 80; i++)
            {
                bool free;
                using (Mutex m = new Mutex(false, RunningName, out free)) if (free) return;
                Thread.Sleep(100);
            }
        }

        // Close this copy, then start another.
        public static void RestartInto(string exe, string args)
        {
            startNext = exe;
            startNextArgs = args;
            Signal(ExitName);
        }
    }

    // Hears about things only windows are told: devices coming and going, screens changing, and the laptop sleeping.
    class Ears : NativeWindow, IDisposable
    {
        static readonly Guid MonitorKind = new Guid("e6f07b5f-ee97-4a90-b076-33f57bf4eaa7");
        static readonly Guid Audio = new Guid("6994ad04-93ef-11d0-a3cc-00a0c9223196"), AudioOut = new Guid("e6327cad-dcec-4949-ae8a-991e976a79d2"), AudioIn = new Guid("2eef81be-33fa-4800-9670-1cd474972c3f");
        readonly Action<string, string> push;
        readonly Action suspend, resume;
        static readonly Guid DisplayState = new Guid("6fe69556-704a-47a0-8f24-c28d936fda47"); // GUID_CONSOLE_DISPLAY_STATE
        public Action Screen = delegate { };
        public Action<bool> Lit = delegate { }; // the screen went off (false) or came on. Also said once at the start
        IntPtr registration, power, display;
        bool asleep;
        int resumedTick = Environment.TickCount - 60000;

        public Ears(Action<string, string> push, Action suspend, Action resume)
        {
            this.push = push;
            this.suspend = suspend;
            this.resume = resume;
            CreateHandle(new CreateParams()); // an ordinary hidden window: message-only ones don't get broadcasts
            Native.DEV_BROADCAST_DEVICEINTERFACE f = new Native.DEV_BROADCAST_DEVICEINTERFACE();
            f.Size = Marshal.SizeOf(typeof(Native.DEV_BROADCAST_DEVICEINTERFACE));
            f.DeviceType = 5; // DBT_DEVTYP_DEVICEINTERFACE
            registration = Native.RegisterDeviceNotification(Handle, ref f, 4); // DEVICE_NOTIFY_ALL_INTERFACE_CLASSES
            if (registration == IntPtr.Zero) Log.Write("Can't hear about devices connecting (error " + Marshal.GetLastWin32Error() + ").");
            // Laptops with Modern Standby don't tell desktop apps they're going to sleep unless they ask.
            power = Native.RegisterSuspendResumeNotification(Handle, 0); // DEVICE_NOTIFY_WINDOW_HANDLE
            if (power == IntPtr.Zero) Log.Write("Can't ask to hear about sleep (error " + Marshal.GetLastWin32Error() + ").");
            Guid state = DisplayState;
            display = Native.RegisterPowerSettingNotification(Handle, ref state, 0);
            if (display == IntPtr.Zero) Log.Write("Can't ask to hear about the screen going off (error " + Marshal.GetLastWin32Error() + ").");
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0219 && (m.WParam.ToInt64() == 0x8000 || m.WParam.ToInt64() == 0x8004) && m.LParam != IntPtr.Zero) // arrived, removed
            {
                try { OnDevice(m.LParam, m.WParam.ToInt64() == 0x8000); } catch (Exception ex) { Log.Write("Device notice: " + ex.Message); }
            }
            else if (m.Msg == 0x007E) push("dev:screen", "Screens changed");
            else if (m.Msg == 0x0218 && m.WParam.ToInt64() == 0x8013) OnSetting(m.LParam); // PBT_POWERSETTINGCHANGE
            else if (m.Msg == 0x0218) OnPower(m.WParam.ToInt64()); // WM_POWERBROADCAST
            base.WndProc(ref m);
        }

        // The same news can arrive two or three times: once broadcast, once because it was asked for, and once more
        // when someone touches the laptop.
        internal void OnPower(long what)
        {
            if (what == 4) // PBT_APMSUSPEND
            {
                if (asleep) return;
                asleep = true;
                suspend();
            }
            else if (what == 0x12 || what == 7) // PBT_APMRESUMEAUTOMATIC, PBT_APMRESUMESUSPEND
            {
                if (!asleep && unchecked(Environment.TickCount - resumedTick) < 30000) return;
                asleep = false;
                resumedTick = Environment.TickCount;
                resume();
            }
        }

        // Which setting (16 bytes), the size of its value, then the value: 0 off, 1 on, 2 dimmed.
        void OnSetting(IntPtr p)
        {
            if (p == IntPtr.Zero || Marshal.ReadInt32(p, 16) < 4) return;
            byte[] g = new byte[16];
            Marshal.Copy(p, g, 0, 16);
            if (new Guid(g) == DisplayState) Lit(Marshal.ReadInt32(p, 20) != 0);
        }

        void OnDevice(IntPtr p, bool arrived)
        {
            if (Marshal.ReadInt32(p, 4) != 5) return;
            byte[] g = new byte[16];
            Marshal.Copy(new IntPtr(p.ToInt64() + 12), g, 0, 16);
            if (arrived && new Guid(g) == MonitorKind) Screen();
            string[] s = Describe(new Guid(g), Marshal.PtrToStringUni(new IntPtr(p.ToInt64() + 28)) ?? "");
            if (s != null) push(s[0], s[1]);
        }

        // NVIDIA's own devices are left out: they come and go because of a wake, or because GpuSnooze switched them.
        public static string[] Describe(Guid kind, string path)
        {
            string u = path.ToUpperInvariant();
            if (u.Contains("VEN_10DE")) return null;
            if (kind == Audio || kind == AudioOut || kind == AudioIn) return new string[] { "dev:sound", "A sound device connected or disconnected" };
            if (u.Contains("BTHENUM") || u.Contains("BTHLE") || u.Contains("BTH#")) return new string[] { "dev:bluetooth", "A Bluetooth device connected or disconnected" };
            if (u.StartsWith(@"\\?\USB#")) return new string[] { "dev:usb", "A USB device was plugged in or removed" };
            return null;
        }

        public void Dispose()
        {
            if (registration != IntPtr.Zero) Native.UnregisterDeviceNotification(registration);
            registration = IntPtr.Zero;
            if (power != IntPtr.Zero) Native.UnregisterSuspendResumeNotification(power);
            power = IntPtr.Zero;
            if (display != IntPtr.Zero) Native.UnregisterPowerSettingNotification(display);
            display = IntPtr.Zero;
            DestroyHandle();
        }
    }

    class Tray : ApplicationContext
    {
        readonly Settings settings;
        readonly Monitor monitor;
        readonly KeyLights lights;
        readonly string razer;
        readonly NotifyIcon icon;
        readonly Ears ears;
        readonly ToolStripMenuItem saver, gpu;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly Dictionary<string, Icon> icons = new Dictionary<string, Icon>();
        readonly Control ui = new Control();   // for getting back onto this thread
        readonly RegisteredWaitHandle showWait, exitWait;
        MainForm window;
        Popup popup;
        GpuPopup gpuPopup;
        ChromePopup chromePopup;
        string noticePage = "now";
        bool wasBattery;

        public Tray(EventWaitHandle show, EventWaitHandle exit, bool openWindow)
        {
            ui.CreateControl();
            IntPtr force = ui.Handle;
            settings = new Settings(Paths.Settings);
            monitor = new Monitor(settings);
            Undo.Chrome = monitor.Chrome;
            monitor.Notify = delegate(string title, string text, string page) { Later(delegate { noticePage = page; icon.ShowBalloonTip(10000, title, text.Length > 250 ? text.Substring(0, 250) : text, ToolTipIcon.Info); }); };
            monitor.Ask = delegate(Offer o) { Later(delegate { ShowPopup(o); }); };
            razer = KeyLights.RazerModel();
            ushort id = razer == null ? (ushort)0 : KeyLights.Detect();
            if (id != 0) lights = new KeyLights(settings, id);

            ContextMenuStrip menu = new ContextMenuStrip();
            ToolStripMenuItem open = new ToolStripMenuItem("Open BladeBattery", null, delegate { Show("now"); });
            open.Font = new Font(open.Font, FontStyle.Bold);
            menu.Items.Add(open);
            menu.Items.Add("What's waking the GPU", null, delegate { Show("wakes"); });
            menu.Items.Add("Run the check-up", null, delegate { Show("checkup"); });
            menu.Items.Add(new ToolStripSeparator());
            saver = new ToolStripMenuItem("Battery saver", null, delegate { monitor.Saver.Switch(!monitor.Saver.On); monitor.Resync(); });
            menu.Items.Add(saver);
            gpu = new ToolStripMenuItem("NVIDIA GPU");
            ToolStripMenuItem state = new ToolStripMenuItem("");
            state.Enabled = false;
            ToolStripMenuItem hour = new ToolStripMenuItem("Let apps use it for an hour", null, delegate { monitor.Guard.AllowAll(60); }),
                mains = new ToolStripMenuItem("Let apps use it until I plug in", null, delegate { monitor.Guard.AllowAll(0); }),
                again = new ToolStripMenuItem("Keep apps off it again", null, delegate { monitor.Guard.BlockAgain(); });
            gpu.DropDownItems.AddRange(new ToolStripItem[] { state, hour, mains, again });
            menu.Items.Add(gpu);
            menu.Opening += delegate
            {
                gpu.Visible = Block.Installed && settings.On("gpu.block", true);
                state.Text = monitor.Guard.Status;
                hour.Visible = mains.Visible = monitor.Latest.OnBattery && !monitor.Guard.AllowedForNow;
                again.Visible = monitor.Guard.AllowedForNow;
            };
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { Quit(); });
            menu.Opening += delegate { saver.Checked = monitor.Saver.On; saver.Text = monitor.Saver.On ? "Battery saver (" + monitor.Saver.Status.ToLowerInvariant() + ")" : "Battery saver"; };

            icon = new NotifyIcon();
            icon.ContextMenuStrip = menu;
            icon.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) Show("now"); };
            icon.BalloonTipClicked += delegate { Show(noticePage); };

            ears = new Ears(monitor.Push, monitor.OnSuspend, delegate { monitor.OnResume(); if (lights != null) lights.Apply(false); });
            ears.Screen = monitor.OnScreen;
            ears.Lit = monitor.OnLit;
            monitor.Guard.Ask = delegate(GpuUser u) { Later(delegate { AskGpu(u); }); };
            monitor.Chrome.AskRestart = delegate { Later(AskChrome); };
            if (lights != null) monitor.SettingsEdited = delegate
            {
                Later(delegate
                {
                    if (!settings.On("keyboard.enabled", false)) { lights.Stop(); return; }
                    lights.Start();
                    lights.Apply(true);
                });
            };
            monitor.Start();
            if (lights != null && settings.On("keyboard.enabled", false)) lights.Start();
            SystemEvents.SessionSwitch += OnSession;

            timer.Interval = 2000;
            timer.Tick += delegate { UpdateIcon(); };
            timer.Start();
            UpdateIcon();
            icon.Visible = true;

            showWait = ThreadPool.RegisterWaitForSingleObject(show, delegate { Later(delegate { Show("now"); }); }, null, -1, false);
            exitWait = ThreadPool.RegisterWaitForSingleObject(exit, delegate { Later(delegate { Quit(); }); }, null, -1, false);
            if (openWindow) Later(delegate { Show("now"); });
        }

        void Later(Action a)
        {
            try { ui.BeginInvoke(a); } catch (InvalidOperationException) { } // closing
        }

        void AskChrome()
        {
            if (chromePopup != null && !chromePopup.IsDisposed) return;
            if (window == null || window.IsDisposed) Theme.Load();
            chromePopup = new ChromePopup(monitor.Chrome.TurningOn, monitor.Chrome.Restart);
            chromePopup.FormClosed += delegate { chromePopup = null; };
            chromePopup.Show();
        }

        void AskGpu(GpuUser app)
        {
            if (gpuPopup != null && !gpuPopup.IsDisposed) return;
            if (window == null || window.IsDisposed) Theme.Load();
            gpuPopup = new GpuPopup(app, delegate { return monitor.Guard.Allow(app.Path); }, delegate { monitor.Guard.NeverAsk(app.Path); });
            gpuPopup.FormClosed += delegate { gpuPopup = null; };
            gpuPopup.Show();
        }

        void ShowPopup(Offer offer)
        {
            if (popup != null && !popup.IsDisposed) return;
            if (window == null || window.IsDisposed) Theme.Load();
            popup = new Popup(offer);
            popup.CloseApp = delegate(string key)
            {
                string label = key;
                foreach (OfferedApp a in offer.Apps) if (a.Key == key) label = a.Label;
                return monitor.CloseApp(key, label);
            };
            popup.Quiet = monitor.Quieten;
            popup.Never = monitor.NeverAsk;
            popup.FormClosed += delegate { popup = null; };
            popup.Show();
        }

        void UpdateIcon()
        {
            Glance v = monitor.Latest;
            GpuPower shown = v.CardHeld ? GpuPower.Awake : v.Power;
            string key = shown + "|" + v.OnBattery;
            Icon i;
            if (!icons.TryGetValue(key, out i)) { i = Theme.TrayIcon(shown, v.OnBattery, Math.Max(16, SystemInformation.SmallIconSize.Width)); icons[key] = i; }
            if (icon.Icon != i) icon.Icon = i;
            string t = !v.Ready ? About.Name : !v.HasGpu ? "No NVIDIA GPU found" : v.CardHeld ? "NVIDIA card still powered" : v.Power == GpuPower.Asleep ? "NVIDIA GPU asleep" : v.Power == GpuPower.Awake ? "NVIDIA GPU awake" : "NVIDIA GPU: unknown";
            if (v.OnBattery && !double.IsNaN(v.Watts)) t += ", " + Fmt.Watts(v.Watts);
            if (!double.IsNaN(v.HoursLeft)) t += ", " + Fmt.Dur(v.HoursLeft * 3600) + " left";
            if (t.Length > 63) t = t.Substring(0, 63); // the longest Windows allows
            if (icon.Text != t) icon.Text = t;
            if (lights != null && wasBattery != v.OnBattery) lights.Apply(false);
            wasBattery = v.OnBattery;
        }

        void Show(string page)
        {
            if (window == null || window.IsDisposed)
            {
                window = new MainForm(settings, monitor, lights, razer);
                window.FormClosed += delegate { window = null; };
            }
            window.Go(page);
            window.Show();
            if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
            window.Activate();
            Native.SetForegroundWindow(window.Handle);
        }

        void OnSession(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason != SessionSwitchReason.SessionUnlock) return;
            monitor.OnUnlock();
            if (lights != null) lights.Apply(false);
        }

        void Quit()
        {
            timer.Stop();
            if (popup != null && !popup.IsDisposed) popup.Close();
            if (gpuPopup != null && !gpuPopup.IsDisposed) gpuPopup.Close();
            if (chromePopup != null && !chromePopup.IsDisposed) chromePopup.Close();
            if (window != null && !window.IsDisposed) window.Close();
            icon.Visible = false;
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                SystemEvents.SessionSwitch -= OnSession;
                showWait.Unregister(null);
                exitWait.Unregister(null);
                if (lights != null) lights.Stop();
                monitor.Stop();
                ears.Dispose();
                icon.Dispose();
                timer.Dispose();
                foreach (Icon i in icons.Values) i.Dispose();
                ui.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
