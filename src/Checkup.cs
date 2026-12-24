// The check-up: known reasons an NVIDIA laptop runs flat early, checked on this laptop.
//
// Each finding says where the advice comes from. "Measured" means the effect was measured on the laptop GpuSnooze was
// built on. "Reported" means other people report it, and it hasn't been tested here.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.ServiceProcess;

namespace GpuSnooze
{
    enum Level { Fix, Note, Good }

    class Finding
    {
        public string Id, Title, Detail, Evidence;
        public Level Level;
        public string ActionText, UndoText;
        public Func<string> Action, Undo;     // run off the window's thread; return null, or a message to show
        public string Confirm;                // asked before Action
    }

    static class Checkup
    {
        class Launcher { public string Match, Label, Why, Evidence; }

        static Launcher L(string match, string label, string why, string evidence)
        {
            Launcher l = new Launcher();
            l.Match = match; l.Label = label; l.Why = why; l.Evidence = evidence;
            return l;
        }

        const string HoldsMeasured = "Measured: Steam and Epic running in the background kept the GPU awake at about 11 W.";
        const string HoldsReported = "Reported by others; not measured here.";

        // Startup entries that are known to hold or wake the GPU.
        static readonly Launcher[] Launchers = new Launcher[]
        {
            L("Steam", "Steam", "Its built-in browser can hold the NVIDIA GPU awake the whole time it's open.", HoldsMeasured),
            L("EpicGamesLauncher", "Epic Games Launcher", "It can hold the NVIDIA GPU awake the whole time it's open.", HoldsMeasured),
            L("EADM", "EA app", "Game launchers often use the NVIDIA GPU to draw their own window.", HoldsReported),
            L("Ubisoft", "Ubisoft Connect", "Game launchers often use the NVIDIA GPU to draw their own window.", HoldsReported),
            L("GogGalaxy", "GOG Galaxy", "Game launchers often use the NVIDIA GPU to draw their own window.", HoldsReported),
            L("Battle.net", "Battle.net", "Game launchers often use the NVIDIA GPU to draw their own window.", HoldsReported),
            L("Overwolf", "Overwolf", "Game overlays hook into the GPU.", HoldsReported),
            L("Discord", "Discord", "Its overlay and video features can use the NVIDIA GPU.", HoldsReported)
        };

        // Programs that read the GPU's sensors. Asking the GPU anything wakes it.
        static readonly string[][] Readers = new string[][]
        {
            new string[] { "HWiNFO64", "HWiNFO" }, new string[] { "HWiNFO32", "HWiNFO" }, new string[] { "GPU-Z", "GPU-Z" }, new string[] { "MSIAfterburner", "MSI Afterburner" },
            new string[] { "RTSS", "RivaTuner Statistics Server" }, new string[] { "OpenHardwareMonitor", "Open Hardware Monitor" }, new string[] { "LibreHardwareMonitor", "Libre Hardware Monitor" },
            new string[] { "NZXT CAM", "NZXT CAM" }, new string[] { "FanControl", "Fan Control" }, new string[] { "nvidia-smi", "nvidia-smi" }
        };

        public static List<Finding> Run(View v, Settings settings, Monitor monitor)
        {
            List<Finding> list = new List<Finding>();
            if (!v.HasGpu)
            {
                list.Add(Make("gpu", Level.Note, "No NVIDIA GPU found", "BladeBattery only works with NVIDIA graphics for now. The battery saver and battery history still work.", null));
            }
            else
            {
                ScreenWiring(list, v);
                NvidiaApp(list);
                if (v.CardHeld) list.Add(Make("card", Level.Fix, "The NVIDIA card still has power, though the GPU is asleep", HeldAdvice, "Measured on the test laptop: 35 W like this, 9 W once cleared."));
                HdmiSound(list);
                StartupApps(list);
                SensorReaders(list);
                Culprits(list, v, monitor);
            }
            RefreshRate(list, v, settings, monitor);
            SaverCheck(list, v, settings, monitor);
            Updaters(list, settings, monitor);
            Chrome(list, monitor);
            Wifi(list, WifiDriver.Read(), DateTime.Now);
            Wear(list, v);
            list.Sort(delegate(Finding a, Finding b) { return a.Level != b.Level ? a.Level.CompareTo(b.Level) : 0; });
            return Stable(list);
        }

        // List.Sort isn't stable; keep the order above within each level.
        static List<Finding> Stable(List<Finding> list)
        {
            List<Finding> r = new List<Finding>();
            foreach (Level l in new Level[] { Level.Fix, Level.Note, Level.Good })
                foreach (Finding f in list) if (f.Level == l) r.Add(f);
            return r;
        }

        static Finding Make(string id, Level level, string title, string detail, string evidence)
        {
            Finding f = new Finding();
            f.Id = id; f.Level = level; f.Title = title; f.Detail = detail; f.Evidence = evidence;
            return f;
        }

        static string Open(string uri)
        {
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); return null; }
            catch (Exception ex) { return "Couldn't open that: " + ex.Message; }
        }

        static void Updaters(List<Finding> list, Settings settings, Monitor monitor)
        {
            if (settings.On("updates.hold", false))
            {
                Finding g = Make("updates", Level.Good, "App updates wait until you plug in", monitor.Updates.Holding.Length > 0 ? "Held at the moment: " + monitor.Updates.Holding + "." : "None need holding at the moment.", null);
                g.UndoText = "Undo";
                g.Undo = delegate { return Hold(settings, monitor, false); };
                list.Add(g);
                return;
            }
            List<string> names = new List<string>();
            foreach (TaskInfo t in Tasks.Updaters("\\")) if (!t.OnlyMains && !names.Contains(t.Name)) names.Add(t.Name);
            if (names.Count == 0) return;
            Finding f = Make("updates", Level.Fix, "App updaters run on battery", "Found: " + string.Join(", ", names.ToArray()) + ". Each one works the processor and can wake the GPU. This makes them wait until you're plugged in. They still run then, and Windows' own updates and security software aren't affected.",
                "Measured: Zoom's hourly updater started, and the GPU woke 2 seconds later.");
            f.ActionText = "Hold them until I plug in";
            f.Action = delegate { return Hold(settings, monitor, true); };
            list.Add(f);
        }

        public static string Hold(Settings settings, Monitor monitor, bool on)
        {
            if (!settings.Set("updates.hold", on)) return "That couldn't be saved, so nothing was changed.";
            monitor.Updates.Now();
            monitor.Resync();
            for (int i = 0; i < 20; i++) // done on the engine's thread
            {
                System.Threading.Thread.Sleep(150);
                if ((monitor.Updates.Holding.Length > 0) == on) break;
            }
            return null;
        }

        internal static void Wifi(List<Finding> list, List<WifiDriver> cards, DateTime now)
        {
            foreach (WifiDriver w in cards)
            {
                if (!w.IsOld(now)) continue;
                WifiDriver card = w;
                Finding f = Make("wifi", Level.Note, w.Title, w.Detail,
                    "Measured: on the test laptop, turning Wi-Fi off saved 1 to 2 W out of about 6 W at idle. What a newer driver saves hasn't been measured yet.");
                f.ActionText = w.FromIntel ? "Open Intel's download page" : "Open Windows' optional updates";
                f.Action = delegate { return Open(card.FromIntel ? WifiDriver.IntelPage : "ms-settings:windowsupdate-optionalupdates"); };
                list.Add(f);
            }
        }

        static void Chrome(List<Finding> list, Monitor monitor)
        {
            ChromeSaver c = monitor.Chrome;
            if (!c.Installed) return;
            Change done = GpuSnooze.Undo.Find("chrome", "Energy Saver");
            int? state = c.State();
            if (c.Waiting)
            {
                Finding w = Make("chrome", Level.Note, "Chrome needs to restart once", "Chrome overwrites its settings as it closes, so its Energy Saver can only be changed while it's closed. That happens by itself the next time you close Chrome. After that it needs no more restarts: Chrome switches Energy Saver on and off itself as you unplug and plug in.", null);
                if (c.WhyNotRestart() == null)
                {
                    w.ActionText = "Restart Chrome now";
                    w.Confirm = "Your windows and tabs come back.\n\nIncognito windows don't, and a download or a half-filled form would be lost.";
                    w.Action = c.Restart;
                }
                list.Add(w);
                return;
            }
            if (state == null) return;
            if (state >= ChromeSaver.Unplugged)
            {
                Finding g = Make("chrome", Level.Good, "Chrome saves power whenever you're unplugged", "It holds back background tabs and some animation.", null);
                if (done != null) { g.UndoText = "Undo"; g.Undo = delegate { return GpuSnooze.Undo.One(done); }; }
                list.Add(g);
                return;
            }
            Finding f = Make("chrome", Level.Fix, state == 0 ? "Chrome's Energy Saver is off" : "Chrome only saves power below 20%", "Its Energy Saver holds back background tabs and some animation. This turns it on whenever you're unplugged. You can also change it in Chrome's settings, under Performance.",
                "Not measured here yet.");
            f.ActionText = "Turn it on when unplugged";
            f.Action = delegate
            {
                string message = null;
                Journal.Make("chrome", "Energy Saver", state.Value.ToString(Fmt.Inv), "2", "Chrome's Energy Saver on whenever unplugged", delegate { message = c.Want(ChromeSaver.Unplugged); });
                return message;
            };
            list.Add(f);
        }

        static void ScreenWiring(List<Finding> list, View v)
        {
            bool panel = false, external = false;
            foreach (ScreenInfo s in v.Screens) if (s.OnNvidia) { if (s.Internal) panel = true; else external = true; }
            if (panel && v.HasOtherGpu)
                list.Add(Make("screen", Level.Note, "The laptop's own screen is running on the NVIDIA GPU",
                    "While it is, the GPU can never sleep. Many newer laptops have a switch for this, in the maker's software or the NVIDIA Control Panel (Manage Display Mode). Choose Optimus or hybrid for battery life.", null));
            else if (panel)
                list.Add(Make("screen", Level.Note, "The NVIDIA GPU is the only graphics Windows can see",
                    "The GPU can't sleep, because it's drawing the screen. If your laptop also has Intel or AMD graphics, look for a hybrid or Optimus setting in the maker's software or the BIOS.", null));
            else if (external)
                list.Add(Make("screen", Level.Note, "An external screen is plugged into the NVIDIA GPU",
                    "The GPU has to stay awake to drive it. That's normal, but on battery it's expensive. Another port, often USB-C, may be wired to the built-in graphics instead.", null));
            else if (v.Screens.Count > 0)
                list.Add(Make("screen", Level.Good, "Your screen runs on the built-in graphics", "The NVIDIA GPU is free to sleep.", null));
        }

        static bool ServiceRunning(string name)
        {
            try { using (ServiceController s = new ServiceController(name)) return s.Status == ServiceControllerStatus.Running; }
            catch (InvalidOperationException) { return false; } // not installed
        }

        static bool Running(string process)
        {
            Process[] p = Process.GetProcessesByName(process);
            foreach (Process x in p) x.Dispose();
            return p.Length > 0;
        }

        static void NvidiaApp(List<Finding> list)
        {
            if (ServiceRunning("NvContainerLocalSystem") || Running("NVIDIA App") || Running("NVIDIA Overlay"))
            {
                Finding f = Make("nvidia-app", Level.Fix, "The NVIDIA App is running in the background",
                    "Its background service can wake the GPU about once a minute, even with nothing open. The graphics driver works without it. If you don't need its overlay or automatic driver updates, uninstall \"NVIDIA App\" (or GeForce Experience) and leave everything else from NVIDIA in place.",
                    "Measured: 4 wakes in 140 seconds with it running, none with it paused.");
                f.ActionText = "Open installed apps";
                f.Action = delegate { return Open("ms-settings:appsfeatures"); };
                list.Add(f);
            }
            else list.Add(Make("nvidia-app", Level.Good, "The NVIDIA App isn't running", "Its background service is a common cause of regular wakes.", null));
        }

        public const string HeldAdvice = "Part of the card, usually its HDMI sound, has stayed on. That can use 25 W or more. To clear it, plug in for 15 seconds, then unplug.";

        static void HdmiSound(List<Finding> list)
        {
            List<string> devices = Hdmi.Devices();
            if (Admin.HdmiInstalled)
            {
                if (Admin.HelperIsOld)
                {
                    Finding u = Make("hdmi-old", Level.Fix, "The HDMI sound fix needs updating", "This version of BladeBattery has a newer helper than the one in use. Windows will ask for permission.", null);
                    u.ActionText = "Update it";
                    u.Action = delegate { int code; return Admin.Do("hdmi-battery", out code); };
                    list.Add(u);
                }
                Finding g = Make("hdmi", Level.Good, "NVIDIA HDMI sound is off on battery", "It comes back on when you plug in. Sound to a monitor or TV on the NVIDIA port won't work on battery; the picture will.", null);
                g.UndoText = "Undo";
                g.Undo = delegate { int code; return Admin.Do("hdmi-undo", out code); };
                list.Add(g);
                return;
            }
            bool on = false;
            foreach (string d in devices) if (!Hdmi.IsDisabled(d)) on = true;
            if (!on)
            {
                list.Add(Make("hdmi", Level.Good, devices.Count == 0 ? "No NVIDIA HDMI sound device" : "NVIDIA HDMI sound is already off", "So Windows audio can't wake the GPU through it.", null));
                return;
            }
            Finding f = Make("hdmi", Level.Fix, "NVIDIA HDMI sound can wake the GPU",
                "Windows opens every sound device when any of them changes, such as Bluetooth headphones connecting. Opening NVIDIA's HDMI sound device powers up the whole GPU. This turns that device off on battery and back on when you plug in. You'd lose sound to a monitor or TV on the NVIDIA port while on battery, but not the picture.",
                "Measured: opening it woke the GPU 3 times out of 3. The laptop's own sound chip, 0 out of 3.");
            if (!Admin.WindowsCanSwitch)
            {
                f.Level = Level.Note;
                f.Detail += "\n\nBladeBattery can only do this on Windows 10 version 2004 or later. You can turn it off for good in Device Manager: Sound, NVIDIA High Definition Audio, Disable device.";
                list.Add(f);
                return;
            }
            f.ActionText = "Turn it off on battery";
            f.Confirm = "This adds a small scheduled task that switches NVIDIA's HDMI sound device off on battery and on when plugged in. Windows will ask for permission.\n\nYou can undo it here at any time.";
            f.Action = delegate { int code; return Admin.Do("hdmi-battery", out code); };
            list.Add(f);
        }

        static void StartupApps(List<Finding> list)
        {
            foreach (StartupEntry e in Startup.List())
                foreach (Launcher l in Launchers)
                {
                    if (e.Name.IndexOf(l.Match, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    StartupEntry entry = e;
                    if (e.Enabled)
                    {
                        Finding f = Make("startup:" + e.Name, Level.Fix, l.Label + " starts with Windows", l.Why + " This stops it starting by itself. You can still open it whenever you like.", l.Evidence);
                        f.ActionText = "Stop it starting";
                        f.Action = delegate { Startup.TurnOff(entry); return null; };
                        list.Add(f);
                    }
                    else
                    {
                        Change c = Undo.Find("startup", e.Name);
                        if (c == null) break; // off already, and not by GpuSnooze
                        Finding g = Make("startup:" + e.Name, Level.Good, l.Label + " no longer starts with Windows", "It still opens normally when you want it.", null);
                        g.UndoText = "Undo";
                        g.Undo = delegate { return Undo.One(c); };
                        list.Add(g);
                    }
                    break;
                }
        }

        static void SensorReaders(List<Finding> list)
        {
            List<string> found = new List<string>();
            foreach (string[] r in Readers) if (!found.Contains(r[1]) && Running(r[0])) found.Add(r[1]);
            if (found.Count == 0) return;
            list.Add(Make("readers", Level.Note, string.Join(" and ", found.ToArray()) + (found.Count == 1 ? " is" : " are") + " reading hardware sensors",
                "Asking the NVIDIA GPU for its temperature or load wakes it up. Close this on battery, or look in its settings for an option to leave sleeping GPUs alone.",
                "Measured with nvidia-smi. The others are reported by their users."));
        }

        // What the wake log has found on this particular laptop.
        static void Culprits(List<Finding> list, View v, Monitor monitor)
        {
            foreach (Suspect s in v.Suspects)
            {
                if (s.Level != Confidence.Likely || s.Expected) continue;
                Suspect suspect = s;
                Finding f = Make("suspect:" + s.Key, Level.Fix, s.Label + " is waking the GPU", s.Sentence + " A random moment is followed by a wake " + (100 * s.Chance).ToString("0", Fmt.Inv) + "% of the time.", "Measured on this laptop in the last week.");
                f.ActionText = "See what to do";
                f.Action = delegate { return "page:suspect:" + suspect.Key; };
                list.Add(f);
            }
        }

        static void RefreshRate(List<Finding> list, View v, Settings settings, Monitor monitor)
        {
            if (v.Rates.Count < 2) return;
            int low = ScreenRate.Pick(v.Rates, 0, true), high = v.Rates[v.Rates.Count - 1];
            if (high - low < 20) return;
            if (settings.On("refresh.enabled", false))
            {
                Finding g = Make("refresh", Level.Good, "The screen drops to " + ScreenRate.Pick(v.Rates, settings.Number("refresh.battery", 0, 0, 1000), true) + " Hz on battery", "And goes back up when you plug in.", null);
                g.UndoText = "Undo";
                g.Undo = delegate { return ScreenRate.Choose(settings, false, monitor.Gpu); };
                list.Add(g);
                return;
            }
            Finding f = Make("refresh", Level.Fix, "The screen can run at " + low + " Hz on battery",
                "It goes up to " + high + " Hz, which costs power even when nothing moves. This switches to " + low + " Hz when you unplug and back to " + high + " Hz when you plug in.", "Used on the test laptop. Its saving wasn't measured separately.");
            f.ActionText = "Switch automatically";
            f.Action = delegate { string m = ScreenRate.Choose(settings, true, monitor.Gpu); monitor.Resync(); return m; };
            list.Add(f);
        }

        static void SaverCheck(List<Finding> list, View v, Settings settings, Monitor monitor)
        {
            if (v.Pct < 0) return; // no battery
            if (v.SaverOn)
            {
                Finding g = Make("saver", Level.Good, "Battery saver is on", "It changes battery settings only. Plugged in, the laptop runs as normal.", null);
                g.UndoText = "Turn off";
                g.Undo = delegate { monitor.Saver.Switch(false); monitor.Resync(); return null; };
                list.Add(g);
                return;
            }
            Finding f = Make("saver", Level.Fix, "Battery saver is off",
                "On battery it turns CPU boost off, dims the screen to " + settings.Number("saver.screen_brightness", 40, 0, 100) + "% and shortens the sleep timers. The laptop will feel slower in heavy work. You can choose what it changes on the Battery saver page.",
                "Measured: boost off cost 20% of single-core speed on a Ryzen 9 5900HX. On other processors it can cost more.");
            f.ActionText = "Turn on";
            f.Action = delegate { monitor.Saver.Switch(true); monitor.Resync(); return null; };
            list.Add(f);
        }

        static void Wear(List<Finding> list, View v)
        {
            if (double.IsNaN(v.FullWh) || double.IsNaN(v.DesignWh) || v.DesignWh <= 0) return;
            double health = 100 * v.FullWh / v.DesignWh;
            string text = "A full charge holds " + v.FullWh.ToString("0.0", Fmt.Inv) + " Wh, against " + v.DesignWh.ToString("0.0", Fmt.Inv) + " Wh when new.";
            if (health >= 80) list.Add(Make("wear", Level.Good, "The battery is at " + health.ToString("0", Fmt.Inv) + "% of its original capacity", text, null));
            else list.Add(Make("wear", Level.Note, "The battery is worn: " + health.ToString("0", Fmt.Inv) + "% of its original capacity", text + " No setting brings that back. If everything else here is green and it still runs flat early, a new battery is the fix.", null));
        }
    }
}
