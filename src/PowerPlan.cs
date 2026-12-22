// Windows power plans, through powrprof.dll.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace GpuSnooze
{
    // Thin wrapper over powrprof.dll (the same calls powercfg makes; no admin rights needed for your own plans).
    static class PowerPlan
    {
        public static readonly Guid Balanced = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e");
        public static readonly Guid SubProcessor = new Guid("54533251-82be-4824-96c1-47b60b740d00");
        public static readonly Guid SubVideo = new Guid("7516b95f-f776-4464-8c53-06167f40cc99");
        public static readonly Guid SubSleep = new Guid("238c9fa8-0aad-41ed-83f4-97be242c8f20");
        public static readonly Guid SubEnergySaver = new Guid("de830923-a562-41af-a086-e3a2c6bad2da");
        public static readonly Guid SubWifi = new Guid("19cbb8fa-5279-450e-9fac-8a3d5fedd0c1");
        public static readonly Guid SubMedia = new Guid("9596fb26-9850-41fd-ac3e-f7c3c00afd4b");
        public static readonly Guid Boost = new Guid("be337238-0d82-4146-a960-4f3749d470c7");
        public static readonly Guid Epp = new Guid("36687f9e-e3a5-4dbf-b1dc-15eb381c6863");
        public static readonly Guid Brightness = new Guid("aded5e82-b909-4619-9949-f5d71dac0bcb");
        public static readonly Guid ScreenOff = new Guid("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e");
        public static readonly Guid ScreenDim = new Guid("17aaa29b-8b43-4b94-aafe-35f64daaf1ee");
        public static readonly Guid SleepAfter = new Guid("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");
        public static readonly Guid EnergySaverAt = new Guid("e69653ca-cf7f-4f05-aa73-cb833fa90ad4");
        public static readonly Guid WifiSaving = new Guid("12bbebe6-58d6-4636-95bb-3217ef867c1a");
        public static readonly Guid VideoPlayback = new Guid("34c7b99f-9a6d-4b3c-8dc7-b6693b78cef4");

        [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr guid);
        [DllImport("powrprof.dll")] static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
        [DllImport("powrprof.dll")] static extern uint PowerDuplicateScheme(IntPtr root, ref Guid source, ref IntPtr dest);
        [DllImport("powrprof.dll")] static extern uint PowerDeleteScheme(IntPtr root, ref Guid scheme);
        [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
        [DllImport("powrprof.dll")] static extern uint PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr sub, IntPtr setting, byte[] buffer, ref uint size);
        [DllImport("powrprof.dll")] static extern uint PowerWriteFriendlyName(IntPtr root, ref Guid scheme, IntPtr sub, IntPtr setting, byte[] buffer, uint size);
        [DllImport("powrprof.dll")] static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
        [DllImport("powrprof.dll")] static extern uint PowerReadDescription(IntPtr root, ref Guid scheme, IntPtr sub, IntPtr setting, byte[] buffer, ref uint size);
        [DllImport("powrprof.dll")] static extern uint PowerWriteDescription(IntPtr root, ref Guid scheme, IntPtr sub, IntPtr setting, byte[] buffer, uint size);
        [DllImport("powrprof.dll")] static extern uint PowerEnumerate(IntPtr root, ref Guid scheme, IntPtr sub, uint what, uint index, byte[] buffer, ref uint size);
        [DllImport("powrprof.dll")] static extern uint PowerEnumerate(IntPtr root, ref Guid scheme, ref Guid sub, uint what, uint index, byte[] buffer, ref uint size);
        [DllImport("kernel32.dll")] static extern IntPtr LocalAlloc(uint flags, UIntPtr bytes);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr mem);

        public static Guid Active()
        {
            IntPtr p;
            if (PowerGetActiveScheme(IntPtr.Zero, out p) != 0 || p == IntPtr.Zero) return Guid.Empty;
            try
            {
                byte[] b = new byte[16];
                Marshal.Copy(p, b, 0, 16);
                return new Guid(b);
            }
            finally { LocalFree(p); }
        }

        public static uint SetActive(Guid scheme) { return PowerSetActiveScheme(IntPtr.Zero, ref scheme); }

        // The plan's name, or null if there is no such plan.
        public static string Name(Guid scheme)
        {
            if (scheme == Guid.Empty) return null;
            uint size = 0;
            if (PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, null, ref size) != 0 || size == 0) return null;
            byte[] buf = new byte[size];
            if (PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, buf, ref size) != 0) return null;
            return Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0');
        }

        public static uint Duplicate(Guid source, Guid dest)
        {
            IntPtr p = LocalAlloc(0x40, new UIntPtr(16));
            if (p == IntPtr.Zero) return 8;
            Marshal.Copy(dest.ToByteArray(), 0, p, 16);
            IntPtr q = p;
            try { return PowerDuplicateScheme(IntPtr.Zero, ref source, ref q); }
            finally { LocalFree(q); if (q != p) LocalFree(p); }
        }

        public static uint Delete(Guid scheme) { return PowerDeleteScheme(IntPtr.Zero, ref scheme); }

        public static uint Rename(Guid scheme, string name)
        {
            byte[] b = Encoding.Unicode.GetBytes(name + "\0");
            return PowerWriteFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, b, (uint)b.Length);
        }

        // The note Windows keeps with a plan, or null.
        public static string Description(Guid scheme)
        {
            uint size = 0;
            if (PowerReadDescription(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, null, ref size) != 0 || size == 0) return null;
            byte[] buf = new byte[size];
            if (PowerReadDescription(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, buf, ref size) != 0) return null;
            return Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0');
        }

        public static uint Describe(Guid scheme, string text)
        {
            byte[] b = Encoding.Unicode.GetBytes(text + "\0");
            return PowerWriteDescription(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, b, (uint)b.Length);
        }

        // Every setting in a plan, as group and setting.
        public static List<Guid[]> Settings(Guid scheme)
        {
            List<Guid[]> all = new List<Guid[]>();
            byte[] b = new byte[16];
            for (uint i = 0; i < 500; i++)
            {
                uint size = 16;
                if (PowerEnumerate(IntPtr.Zero, ref scheme, IntPtr.Zero, 17, i, b, ref size) != 0) break; // ACCESS_SUBGROUP
                Guid sub = new Guid(b);
                for (uint j = 0; j < 500; j++)
                {
                    size = 16;
                    if (PowerEnumerate(IntPtr.Zero, ref scheme, ref sub, 18, j, b, ref size) != 0) break; // ACCESS_INDIVIDUAL_SETTING
                    all.Add(new Guid[] { sub, new Guid(b) });
                }
            }
            return all;
        }

        // Copies whatever differs in one plan to another, except what 'skip' says to leave. Returns how many changed.
        public static int CarryOver(Guid from, Guid to, Func<Guid, bool, long, bool> skip)
        {
            int n = 0;
            foreach (Guid[] g in Settings(from))
                foreach (bool battery in new bool[] { false, true })
                {
                    long now = Read(from, g[0], g[1], battery), old = Read(to, g[0], g[1], battery);
                    if (now < 0 || old < 0 || now == old || skip(g[1], battery, now)) continue;
                    if (Write(to, g[0], g[1], battery, (uint)now) == 0) n++;
                }
            return n;
        }

        // -1 if it can't be read.
        public static long Read(Guid scheme, Guid sub, Guid setting, bool battery)
        {
            uint v;
            uint r = battery ? PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out v)
                             : PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out v);
            return r == 0 ? (long)v : -1L;
        }

        public static uint WriteBattery(Guid scheme, Guid sub, Guid setting, uint value) { return Write(scheme, sub, setting, true, value); }

        public static uint Write(Guid scheme, Guid sub, Guid setting, bool battery, uint value)
        {
            return battery ? PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, value)
                           : PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, value);
        }

        // The laptop screen's brightness (percent) in the active plan for the current power source. Windows keeps
        // this up to date when you use the brightness keys or slider, so it's a free read (no WMI).
        public static int ScreenBrightness(bool battery)
        {
            long v = Read(Active(), SubVideo, Brightness, battery);
            return v < 0 || v > 100 ? -1 : (int)v;
        }
    }
}
