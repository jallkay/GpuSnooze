// The battery saver's screen brightness.
//
// It can't simply be a battery value in the plan like the rest. When you plug in or unplug, Windows keeps the brightness
// as it is by copying it over the other value, and changing it by hand sets both. So the saver dims the screen each time
// you unplug, remembers what it was, and puts that back when you plug in. It never makes the screen brighter than you had
// it, and leaves it alone if you change it by hand while on battery.

using System;

namespace GpuSnooze
{
    class Dimmer
    {
        const string Key = "saver.screen_was"; // your own brightness while the saver has the screen dimmed, otherwise 0
        const double SettleSeconds = 6;

        readonly Settings settings;
        readonly Func<bool, long> read;           // the plan's brightness on battery (true) or plugged in (false), or -1
        readonly Func<bool, int, string, bool> put; // sets it, for the log says why, and has Windows use it
        bool started, done;
        int doneFor;

        bool settling, settleBattery;
        int settleWant, settleOther;
        double settleUntil;

        public Dimmer(Settings settings, Func<bool, long> read, Func<bool, int, string, bool> put)
        {
            this.settings = settings;
            this.read = read;
            this.put = put;
        }

        public bool Settling { get { return settling; } }

        int Was { get { return settings.Number(Key, 0, 0, 100); } }

        // Settings from 0.9.0, or lost ones, don't say.
        public bool Known { get { return settings.Text(Key, "").Length > 0; } }

        // Your own brightness, whether or not the screen is dimmed now. -1 if it can't be read.
        public int Usual { get { return Was > 0 ? Was : (int)read(false); } }

        // The saver has just been turned on, with a fresh copy of your plan.
        public bool Begin()
        {
            started = true;
            done = settling = false;
            return settings.Set(Key, 0);
        }

        // The saver was already on, but nothing says what your brightness was. 0.9.0 let Windows copy the dimmed value over
        // the plugged-in one, so if they match, use the one in your own plan.
        public void Adopt(int want, long own)
        {
            if (Known) return;
            long now = read(false);
            settings.Set(Key, want > 0 && now == want && own > now && own <= 100 ? (int)own : 0);
        }

        public void End()
        {
            started = done = settling = false;
            if (Was > 0) settings.Set(Key, 0);
        }

        // After plugging in or out, waking, or a change of settings.
        public void Apply(bool onBattery, int want)
        {
            bool first = !started;
            started = true;
            if (onBattery)
            {
                if (first && Was > 0) { done = true; doneFor = want; return; } // dimmed before GpuSnooze restarted
                if (done && doneFor == want) return;
                int usual = Usual;
                long now = read(true);
                if (usual < 0 || now < 0) return; // no brightness setting on this PC
                bool again = done;
                settling = false;
                if (want > 0 && usual > want)
                {
                    if (Was != usual && !settings.Set(Key, usual)) return; // never dim what couldn't be put back
                    if (now > want || again) Put(true, want, "on battery");
                    Settle(true, want, usual);
                }
                else if (Was > 0)
                {
                    if (Put(true, usual, "the saver no longer dims it")) settings.Set(Key, 0);
                }
                done = true;
                doneFor = want;
            }
            else
            {
                done = false;
                int was = Was;
                if (was == 0 || (settling && !settleBattery)) return;
                long dimmed = read(true);
                if (Put(false, was, "plugged in")) Settle(false, was, (int)dimmed);
            }
        }

        bool Put(bool onBattery, int value, string why) { return read(onBattery) == value || put(onBattery, value, why); }

        void Settle(bool onBattery, int want, int other)
        {
            settling = true;
            settleBattery = onBattery;
            settleWant = want;
            settleOther = other;
            settleUntil = -1;
        }

        // Every look for a few seconds after that, in case Windows copied the other value across afterwards.
        public void Check(double up)
        {
            if (!settling) return;
            if (settleUntil < 0) settleUntil = up + SettleSeconds;
            long now = read(settleBattery);
            if (now == settleOther && now != settleWant) put(settleBattery, settleWant, "again, because Windows had put it back");
            else if (now != settleWant) settling = false; // you've changed it by hand
            if (up >= settleUntil) settling = false;
            if (!settling && !settleBattery) settings.Set(Key, 0); // only now is your own brightness safely back
        }
    }
}
