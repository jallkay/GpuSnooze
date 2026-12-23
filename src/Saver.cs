// Battery saver.
//
// Turning it on makes a power plan of GpuSnooze's own, copied from the plan you use, changes only its battery values,
// and switches Windows to it. Plugged-in values stay exactly as in your plan. Turning it off switches back and deletes
// the copy, so nothing is left behind. Every change is logged with its old and new value. No admin rights needed.
// Screen brightness works differently, because Windows doesn't keep the two apart: see Dimmer.cs.
//
// Of the CPU limits Windows offers, only "boost off" did anything on the Ryzen 9 5900HX this was built on. Maximum
// processor state, maximum frequency and core parking were all ignored, so they aren't used.

using System;
using System.Collections.Generic;

namespace GpuSnooze
{
    class Saver
    {
        public static readonly Guid PlanGuid = new Guid("6e5a11ee-9d5e-4b0a-8c3e-5a7e5a7e0001");
        const string PlanName = "BladeBattery saver";
        static readonly Guid Epp2 = new Guid("36687f9e-e3a5-4dbf-b1dc-15eb381c6864"); // the same preference for a second kind of core

        readonly Settings settings;
        readonly object gate = new object();
        bool seenActive;          // the saver plan has been active since GpuSnooze started
        bool userAsked;
        string applied;           // the settings last written into the plan
        readonly Dimmer screen;
        bool battery;             // on battery, as of the last Sync

        public volatile bool On;
        public volatile string Status = "Off";

        public Saver(Settings settings)
        {
            this.settings = settings;
            screen = new Dimmer(settings, delegate(bool onBattery) { return Screen(PlanGuid, onBattery); }, PutScreen);
        }

        static long Screen(Guid plan, bool onBattery)
        {
            long v = PowerPlan.Read(plan, PowerPlan.SubVideo, PowerPlan.Brightness, onBattery);
            return v > 100 ? -1 : v;
        }

        bool PutScreen(bool onBattery, int value, string why)
        {
            long was = Screen(PlanGuid, onBattery);
            uint e = PowerPlan.Write(PlanGuid, PowerPlan.SubVideo, PowerPlan.Brightness, onBattery, (uint)value);
            if (e == 0) e = PowerPlan.SetActive(PlanGuid); // Windows only looks at the plan again when it's chosen
            Log.Write("Screen brightness: " + was + "% -> " + value + "% (" + why + ")" + (e == 0 ? "." : " failed (error " + e + ")."));
            return e == 0;
        }

        class Item
        {
            public string Label;
            public Guid Sub, Setting;
            public uint Value;
            public Func<long, string> Show;
        }

        static string Boost(long v) { return v == 0 ? "off" : "on"; }
        static string Mins(long v) { return v == 0 ? "never" : v % 60 == 0 ? v / 60 + " min" : v + " s"; }
        static string Percent(long v) { return v + "%"; }
        static string Level(long v) { return v.ToString(Fmt.Inv); }

        bool WantBoostOff { get { return settings.On("saver.cpu_boost_off", true); } }
        int WantEpp { get { return settings.Number("saver.cpu_efficiency", 80, -1, 100); } }
        int WantScreen { get { return settings.Number("saver.screen_brightness", 40, 0, 100); } }
        bool WantEnergySaver { get { return settings.On("saver.energy_saver", true); } }
        bool WantWifi { get { return settings.On("saver.wifi", true); } }
        int WantScreenOff { get { return settings.Number("saver.screen_off_minutes", 5, 0, 600); } }
        int WantSleep { get { return settings.Number("saver.sleep_minutes", 15, 0, 600); } }

        string Signature() { return WantBoostOff + "|" + WantEpp + "|" + WantScreen + "|" + WantEnergySaver + "|" + WantWifi + "|" + WantScreenOff + "|" + WantSleep; }

        List<Item> Wanted(Guid basePlan)
        {
            List<Item> list = new List<Item>();
            if (WantBoostOff) Add(list, "CPU boost", PowerPlan.SubProcessor, PowerPlan.Boost, 0, Boost);
            if (WantEpp >= 0)
            {
                Add(list, "CPU efficiency preference", PowerPlan.SubProcessor, PowerPlan.Epp, (uint)WantEpp, Level);
                if (PowerPlan.Read(basePlan, PowerPlan.SubProcessor, Epp2, true) >= 0) Add(list, "CPU efficiency preference (second core type)", PowerPlan.SubProcessor, Epp2, (uint)WantEpp, Level);
            }
            if (WantEnergySaver) Add(list, "Windows Energy Saver starts at", PowerPlan.SubEnergySaver, PowerPlan.EnergySaverAt, 100, Percent);
            if (WantWifi) Add(list, "Wi-Fi power saving", PowerPlan.SubWifi, PowerPlan.WifiSaving, 3, Level);
            if (WantScreenOff > 0)
            {
                uint off = Shorter(basePlan, PowerPlan.SubVideo, PowerPlan.ScreenOff, (uint)WantScreenOff * 60);
                Add(list, "screen off after", PowerPlan.SubVideo, PowerPlan.ScreenOff, off, Mins);
                long dim = PowerPlan.Read(basePlan, PowerPlan.SubVideo, PowerPlan.ScreenDim, true);
                if (dim > 0 && off > 30 && dim >= off) Add(list, "screen dims after", PowerPlan.SubVideo, PowerPlan.ScreenDim, off - 30, Mins);
            }
            if (WantSleep > 0) Add(list, "sleep after", PowerPlan.SubSleep, PowerPlan.SleepAfter, Shorter(basePlan, PowerPlan.SubSleep, PowerPlan.SleepAfter, (uint)WantSleep * 60), Mins);
            return list;
        }

        static void Add(List<Item> list, string label, Guid sub, Guid setting, uint value, Func<long, string> show)
        {
            Item i = new Item();
            i.Label = label; i.Sub = sub; i.Setting = setting; i.Value = value; i.Show = show;
            list.Add(i);
        }

        // Times are only ever shortened: the saver's, or your plan's if that's already shorter.
        static uint Shorter(Guid basePlan, Guid sub, Guid setting, uint want)
        {
            long now = PowerPlan.Read(basePlan, sub, setting, true);
            return now > 0 && now < want ? (uint)now : want;
        }

        List<string> Write(Guid plan, Guid basePlan)
        {
            List<string> changes = new List<string>();
            foreach (Item i in Wanted(basePlan))
            {
                long was = PowerPlan.Read(plan, i.Sub, i.Setting, true);
                if (was == i.Value || was < 0) continue; // already right, or this PC doesn't have the setting
                uint r = PowerPlan.WriteBattery(plan, i.Sub, i.Setting, i.Value);
                changes.Add(i.Label + (r == 0 ? " " + i.Show(was) + " -> " + i.Show(i.Value) : ": couldn't change (error " + r + ")"));
            }
            return changes;
        }

        // The switch in the window or tray.
        public void Switch(bool on)
        {
            lock (gate) { userAsked = true; settings.Set("saver.enabled", on); }
        }

        // Bring Windows in line with the settings. Called at start, when settings change, and on plugging in or out.
        public void Sync(bool onBattery)
        {
            lock (gate)
            {
                Guid active = PowerPlan.Active();
                battery = onBattery;
                if (settings.On("saver.enabled", false))
                {
                    if (active == PlanGuid) Update();
                    else if (seenActive && !userAsked) GiveWay(active);
                    else TurnOn(active);
                }
                else if (active == PlanGuid)
                {
                    // Power plans belong to the whole PC. If this account didn't turn the saver on (or its settings have
                    // been lost), show it as on, with its off switch, rather than turn it off unasked.
                    if (userAsked || Ours) { if (TurnOff()) Reset(); else On = true; }
                    else
                    {
                        Log.Write("Battery saver: already on, from another account or from before the settings were reset.");
                        settings.Set("saver.previous_plan", BasePlan().ToString());
                        settings.Set("saver.enabled", true);
                        Update();
                    }
                }
                else
                {
                    if (Ours && PowerPlan.Name(PlanGuid) != null) Discard();
                    Reset();
                }
                userAsked = false;
                Status = !On ? "Off" : onBattery ? "On" : "On, waiting for battery";
            }
        }

        // Every 30 s: has someone picked another plan in Windows?
        public void Watch()
        {
            lock (gate)
            {
                if (!On || userAsked) return;
                Guid active = PowerPlan.Active();
                if (active != PlanGuid && active != Guid.Empty) { GiveWay(active); Status = "Off"; }
            }
        }

        // Every look: finishes off a change of brightness.
        public void Tick(double up)
        {
            lock (gate) if (On && screen.Settling && PowerPlan.Active() == PlanGuid) screen.Check(up);
        }

        void Reset() { seenActive = false; applied = null; screen.End(); On = false; }

        bool Ours { get { return settings.Text("saver.previous_plan", "").Length > 0; } }

        // Another plan was chosen, by you or by the laptop maker's own software. Take that as "off" rather than fight it.
        void GiveWay(Guid active)
        {
            Log.Write("Battery saver: the power plan was changed to '" + (PowerPlan.Name(active) ?? active.ToString()) + "' outside BladeBattery, so the saver is now off.");
            settings.Set("saver.enabled", false);
            Discard();
            Reset();
        }

        // Deletes the copy, once anything you changed in Windows while it was in use has been put into your own plan.
        void Discard()
        {
            if (PowerPlan.Name(PlanGuid) == null) return;
            Guid basePlan = BasePlan();
            if (GiveBackScreen(basePlan) && PowerPlan.Active() == basePlan) PowerPlan.SetActive(basePlan);
            Dictionary<Guid, long> written = new Dictionary<Guid, long>();
            foreach (Item i in Wanted(basePlan)) written[i.Setting] = i.Value;
            int kept = PowerPlan.CarryOver(PlanGuid, basePlan, delegate(Guid setting, bool battery, long value) { return IsSavers(written, setting, battery, value); });
            if (kept > 0) Log.Write("Battery saver: " + Fmt.Count(kept, "power setting", "power settings") + " you changed while it was on now in '" + PowerPlan.Name(basePlan) + "'.");
            PowerPlan.Delete(PlanGuid);
            settings.Set("saver.previous_plan", "");
        }

        // Your own brightness, into your own plan, in case you changed it while the saver was on. True if that changed the plan.
        bool GiveBackScreen(Guid basePlan)
        {
            if (basePlan == PlanGuid) return false;
            screen.Adopt(WantScreen, Screen(basePlan, false));
            return SetScreen(basePlan, screen.Usual);
        }

        // Sets a plan's plugged-in brightness, and its battery one if they were the same, as Windows keeps them.
        public static bool SetScreen(Guid plan, int value)
        {
            long mains = Screen(plan, false), onBattery = Screen(plan, true);
            if (value < 0 || mains < 0 || mains == value) return false;
            bool ok = PowerPlan.Write(plan, PowerPlan.SubVideo, PowerPlan.Brightness, false, (uint)value) == 0;
            if (onBattery == mains) PowerPlan.Write(plan, PowerPlan.SubVideo, PowerPlan.Brightness, true, (uint)value);
            return ok;
        }

        // True for a value that's there because the saver put it there. Brightness is never copied: GiveBackScreen does that.
        public static bool IsSavers(Dictionary<Guid, long> written, Guid setting, bool battery, long value)
        {
            long w;
            return setting == PowerPlan.Brightness || (battery && written.TryGetValue(setting, out w) && w == value);
        }

        void Update()
        {
            string sig = Signature();
            if (applied != sig)
            {
                Guid basePlan = BasePlan();
                if (applied != null) RestoreBattery(basePlan); // a setting may have been switched off, so start from your plan's values
                List<string> changes = Write(PlanGuid, basePlan);
                if (PowerPlan.Name(PlanGuid) != PlanName) { PowerPlan.Rename(PlanGuid, PlanName); PowerPlan.Describe(PlanGuid, Note(basePlan)); } // from when it was called GpuSnooze
                PowerPlan.SetActive(PlanGuid);
                if (changes.Count > 0) Log.Write("Battery saver updated: " + string.Join("; ", changes.ToArray()) + ".");
                applied = sig;
                screen.Adopt(WantScreen, Screen(basePlan, false));
            }
            screen.Apply(battery, WantScreen);
            seenActive = true;
            On = true;
        }

        void RestoreBattery(Guid basePlan)
        {
            Guid[][] all = new Guid[][] {
                new Guid[] { PowerPlan.SubProcessor, PowerPlan.Boost }, new Guid[] { PowerPlan.SubProcessor, PowerPlan.Epp }, new Guid[] { PowerPlan.SubProcessor, Epp2 },
                new Guid[] { PowerPlan.SubEnergySaver, PowerPlan.EnergySaverAt }, new Guid[] { PowerPlan.SubWifi, PowerPlan.WifiSaving },
                new Guid[] { PowerPlan.SubVideo, PowerPlan.ScreenOff }, new Guid[] { PowerPlan.SubVideo, PowerPlan.ScreenDim }, new Guid[] { PowerPlan.SubSleep, PowerPlan.SleepAfter } };
            foreach (Guid[] g in all)
            {
                long v = PowerPlan.Read(basePlan, g[0], g[1], true);
                if (v >= 0 && v != PowerPlan.Read(PlanGuid, g[0], g[1], true)) PowerPlan.WriteBattery(PlanGuid, g[0], g[1], (uint)v);
            }
        }

        // The plan to go back to: from the settings, or if they've been lost, from the note kept with the copy.
        Guid BasePlan()
        {
            Guid g;
            if (Guid.TryParse(settings.Text("saver.previous_plan", ""), out g) && g != PlanGuid && PowerPlan.Name(g) != null) return g;
            g = InNote(PowerPlan.Description(PlanGuid));
            return g != Guid.Empty && g != PlanGuid && PowerPlan.Name(g) != null ? g : PowerPlan.Balanced;
        }

        public static string Note(Guid basePlan) { return "Made by BladeBattery from the plan {" + basePlan + "}. Turn it off in BladeBattery."; }

        public static Guid InNote(string note)
        {
            Guid g;
            int a = note == null ? -1 : note.IndexOf('{'), b = a < 0 ? -1 : note.IndexOf('}', a);
            return b > 0 && Guid.TryParse(note.Substring(a, b - a + 1), out g) ? g : Guid.Empty;
        }

        void TurnOn(Guid active)
        {
            Guid basePlan = active == Guid.Empty || PowerPlan.Name(active) == null ? PowerPlan.Balanced : active;
            string baseName = PowerPlan.Name(basePlan) ?? "your plan";
            if (PowerPlan.Name(PlanGuid) != null) Discard(); // always a fresh copy of your plan as it is today
            if (!settings.Set("saver.previous_plan", basePlan.ToString()))
            {
                Log.Write("Battery saver: not turned on, because the plan to go back to couldn't be saved.");
                settings.Set("saver.enabled", false);
                Reset();
                return;
            }
            uint r = PowerPlan.Duplicate(basePlan, PlanGuid);
            if (r == 0)
            {
                PowerPlan.Rename(PlanGuid, PlanName);
                PowerPlan.Describe(PlanGuid, Note(basePlan));
                List<string> changes = Write(PlanGuid, basePlan);
                r = PowerPlan.SetActive(PlanGuid);
                if (r == 0)
                {
                    Log.Write("Battery saver on, using a copy of '" + baseName + "'. On battery: " + (changes.Count > 0 ? string.Join("; ", changes.ToArray()) : "nothing needed changing") + ". Plugged-in settings unchanged.");
                    seenActive = true;
                    applied = Signature();
                    if (screen.Begin()) screen.Apply(battery, WantScreen);
                    On = true;
                    return;
                }
                PowerPlan.Delete(PlanGuid);
            }
            Log.Write("Battery saver: Windows wouldn't make or use a copy of '" + baseName + "' (error " + r + "). Nothing was changed.");
            settings.Set("saver.enabled", false);
            settings.Set("saver.previous_plan", "");
            Reset();
        }

        bool TurnOff()
        {
            Guid back = BasePlan();
            string name = PowerPlan.Name(back) ?? back.ToString();
            GiveBackScreen(back);
            uint r = PowerPlan.SetActive(back);
            if (r != 0) { Log.Write("Battery saver: couldn't switch back to '" + name + "' (error " + r + "). Pick a plan in Control Panel > Power Options."); return false; }
            Discard();
            Log.Write("Battery saver off: switched back to '" + name + "' and removed the copy.");
            return true;
        }

        // For uninstalling: leave Windows as it was, whatever the settings say. False if that didn't work.
        public bool Remove()
        {
            lock (gate)
            {
                if (PowerPlan.Active() == PlanGuid) { if (!TurnOff()) return false; }
                else Discard();
                settings.Set("saver.enabled", false);
                Reset();
                return PowerPlan.Name(PlanGuid) == null;
            }
        }
    }
}
