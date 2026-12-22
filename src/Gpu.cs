// The NVIDIA GPU's power state, what's using it, and which screens it drives.
//
// Nothing here talks to the NVIDIA driver, because that wakes the GPU. The power state is the one Plug and Play
// already keeps for every device (the "Power data" line in Device Manager). The per-app GPU memory counters are only
// read while the GPU is awake anyway.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace GpuSnooze
{
    enum GpuPower { Unknown, Awake, Asleep }

    class Gpu
    {
        static readonly Guid DisplayClass = new Guid("4d36e968-e325-11ce-bfc1-08002be10318");
        static readonly Guid PowerDataKey = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0");

        public string InstanceId;
        public string Name = "NVIDIA GPU";
        public bool HasOtherGpu;          // a second GPU (AMD or Intel) that could run the laptop on its own
        public readonly List<long> Luids = new List<long>();
        PerformanceCounterCategory memory;

        public void Find()
        {
            InstanceId = null;
            HasOtherGpu = false;
            foreach (string id in Native.DeviceIds(DisplayClass))
            {
                if (id.StartsWith("PCI\\VEN_10DE", StringComparison.OrdinalIgnoreCase))
                {
                    if (InstanceId == null) InstanceId = id;
                }
                else if (id.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase)) HasOtherGpu = true;
            }
            if (InstanceId != null) Name = Native.DeviceName(InstanceId) ?? Name;
            ReadLuids();
        }

        public GpuPower Power()
        {
            byte[] raw = Native.DeviceProperty(InstanceId, PowerDataKey, 32, 64); // DEVPKEY_Device_PowerData
            return ParsePower(raw);
        }

        // CM_POWER_DATA: size, then the most recent power state (1 = D0, fully on, to 4 = D3, off).
        public static GpuPower ParsePower(byte[] raw)
        {
            if (raw == null || raw.Length < 8) return GpuPower.Unknown;
            int state = BitConverter.ToInt32(raw, 4);
            return state == 1 ? GpuPower.Awake : state >= 2 && state <= 4 ? GpuPower.Asleep : GpuPower.Unknown;
        }

        // The NVIDIA adapter's ids, as DirectX records them. They change when the driver restarts.
        public void ReadLuids()
        {
            List<long> found = new List<long>();
            try
            {
                using (RegistryKey dx = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\DirectX"))
                {
                    if (dx != null)
                        foreach (string name in dx.GetSubKeyNames())
                            using (RegistryKey k = dx.OpenSubKey(name))
                            {
                                if (k == null) continue;
                                object luid = k.GetValue("AdapterLuid"), vendor = k.GetValue("VendorId");
                                if (luid is long && vendor is int && (int)vendor == 0x10DE && !found.Contains((long)luid)) found.Add((long)luid);
                            }
                }
            }
            catch (Exception ex) { Log.Write("Couldn't read the graphics adapter list: " + ex.Message); }
            lock (Luids) { Luids.Clear(); Luids.AddRange(found); }
        }

        public bool IsNvidia(long luid) { lock (Luids) return Luids.Contains(luid); }

        // Process ids holding memory on the NVIDIA GPU. Only call this while the GPU is already awake.
        public List<long> Holders()
        {
            List<long> pids = new List<long>();
            try
            {
                if (memory == null) memory = new PerformanceCounterCategory("GPU Process Memory");
                InstanceDataCollection dedicated = memory.ReadCategory()["Dedicated Usage"];
                if (dedicated == null) return pids;
                List<string> wanted = new List<string>();
                lock (Luids) foreach (long l in Luids) wanted.Add("luid_0x" + ((uint)(l >> 32)).ToString("x8") + "_0x" + ((uint)l).ToString("x8"));
                foreach (InstanceData d in dedicated.Values)
                {
                    long pid;
                    if (d.RawValue <= 0 || !ParseHolder(d.InstanceName, wanted, out pid) || pids.Contains(pid)) continue;
                    pids.Add(pid);
                }
            }
            catch (InvalidOperationException) { memory = null; } // the counters aren't there on this PC, or came and went
            catch (System.ComponentModel.Win32Exception) { memory = null; }
            catch (UnauthorizedAccessException) { memory = null; }
            return pids;
        }

        // Counter names look like pid_1234_luid_0x00000000_0x0000F933_phys_0.
        public static bool ParseHolder(string instance, List<string> luidTexts, out long pid)
        {
            pid = 0;
            if (!instance.StartsWith("pid_", StringComparison.OrdinalIgnoreCase)) return false;
            int end = instance.IndexOf('_', 4);
            if (end < 0 || !long.TryParse(instance.Substring(4, end - 4), NumberStyles.None, CultureInfo.InvariantCulture, out pid)) return false;
            foreach (string l in luidTexts) if (instance.IndexOf(l, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }
    }

    class ScreenInfo
    {
        public string Device;      // \\.\DISPLAY1
        public string Kind;
        public bool OnNvidia;
        public bool Internal;
    }

    static class Screens
    {
        // Active screens and which GPU drives each. Doesn't wake the GPU (tested).
        public static List<ScreenInfo> Read(Gpu gpu)
        {
            List<ScreenInfo> list = new List<ScreenInfo>();
            for (int attempt = 0; attempt < 3; attempt++)
            {
                uint np, nm;
                if (Native.GetDisplayConfigBufferSizes(2, out np, out nm) != 0) return list; // QDC_ONLY_ACTIVE_PATHS
                byte[] paths = new byte[np * 72], modes = new byte[nm * 64];
                int r = Native.QueryDisplayConfig(2, ref np, paths, ref nm, modes, IntPtr.Zero);
                if (r == 122) continue; // the setup changed between the two calls
                if (r != 0) return list;
                for (int i = 0; i < np; i++)
                {
                    int source = i * 72, target = source + 20;
                    long luid = (long)BitConverter.ToUInt32(paths, target) | ((long)BitConverter.ToInt32(paths, target + 4) << 32);
                    uint tech = BitConverter.ToUInt32(paths, target + 16);
                    ScreenInfo s = new ScreenInfo();
                    s.OnNvidia = gpu.IsNvidia(luid);
                    s.Internal = tech == 0x80000000 || tech == 11 || tech == 6 || tech == 13;
                    s.Kind = s.Internal ? "laptop screen" : tech == 5 ? "HDMI screen" : tech == 10 ? "DisplayPort/USB-C screen" : "external screen";
                    s.Device = SourceName(paths, source);
                    list.Add(s);
                }
                return list;
            }
            return list;
        }

        static string SourceName(byte[] paths, int source)
        {
            byte[] packet = new byte[84];                                    // DISPLAYCONFIG_SOURCE_DEVICE_NAME
            Array.Copy(BitConverter.GetBytes(1), 0, packet, 0, 4);           // type: source name
            Array.Copy(BitConverter.GetBytes(packet.Length), 0, packet, 4, 4);
            Array.Copy(paths, source, packet, 8, 12);                        // adapter LUID + source id
            if (Native.DisplayConfigGetDeviceInfo(packet) != 0) return null;
            string name = Encoding.Unicode.GetString(packet, 20, 64);
            int end = name.IndexOf('\0');
            return end >= 0 ? name.Substring(0, end) : name;
        }
    }

    // Refresh rate of the laptop's own screen.
    static class ScreenRate
    {
        static DEVMODE NewMode()
        {
            DEVMODE dm = new DEVMODE();
            dm.dmDeviceName = "";
            dm.dmFormName = "";
            dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            return dm;
        }

        public static string LaptopScreen(List<ScreenInfo> screens)
        {
            foreach (ScreenInfo s in screens) if (s.Internal && !string.IsNullOrEmpty(s.Device)) return s.Device;
            return null;
        }

        // Rates offered at the current resolution, lowest first; current = 0 if the screen can't be read.
        public static List<int> Rates(string device, out int current)
        {
            List<int> rates = new List<int>();
            current = 0;
            DEVMODE now = NewMode();
            if (device == null || !Native.EnumDisplaySettings(device, Native.ENUM_CURRENT_SETTINGS, ref now)) return rates;
            current = now.dmDisplayFrequency;
            DEVMODE mode = NewMode();
            for (int i = 0; Native.EnumDisplaySettings(device, i, ref mode); i++)
                if (mode.dmPelsWidth == now.dmPelsWidth && mode.dmPelsHeight == now.dmPelsHeight && !rates.Contains(mode.dmDisplayFrequency)) rates.Add(mode.dmDisplayFrequency);
            rates.Sort();
            return rates;
        }

        // The rate to use: the one asked for if the screen has it, otherwise 60 Hz (or the nearest above) on battery
        // and the highest on mains.
        public static int Pick(List<int> rates, int wanted, bool battery)
        {
            if (rates.Count == 0) return 0;
            if (wanted > 0 && rates.Contains(wanted)) return wanted;
            if (!battery) return rates[rates.Count - 1];
            foreach (int r in rates) if (r >= 59) return r;
            return rates[rates.Count - 1];
        }

        // Turns the automatic switch on or off. The rate to go back to is noted once, when it's turned on, and kept until
        // it has been put back. Returns null, or something to tell the user.
        public static string Choose(Settings settings, bool on, int now, Func<int, bool> set)
        {
            int was = settings.Number("refresh.was", 0, 0, 1000);
            if (on)
            {
                if (was == 0 && now > 0 && !settings.Set("refresh.was", now)) return "That couldn't be saved, so nothing was changed.";
                settings.Set("refresh.enabled", true);
                return null;
            }
            settings.Set("refresh.enabled", false);
            if (was == 0) return null;
            if (!set(was)) return "It won't switch any more, but the screen couldn't be set back to " + was + " Hz just now. You can do that in Windows' display settings.";
            settings.Set("refresh.was", 0);
            return null;
        }

        public static string Choose(Settings settings, bool on, Gpu gpu)
        {
            string screen = LaptopScreen(Screens.Read(gpu));
            int now;
            Rates(screen, out now);
            return Choose(settings, on, now, delegate(int hz) { return Set(screen, hz); });
        }

        // True if the screen is now at that rate.
        public static bool Set(string device, int hz)
        {
            DEVMODE now = NewMode();
            if (hz <= 0 || device == null || !Native.EnumDisplaySettings(device, Native.ENUM_CURRENT_SETTINGS, ref now)) return false;
            if (now.dmDisplayFrequency == hz) return true;
            int was = now.dmDisplayFrequency;
            now.dmDisplayFrequency = hz;
            now.dmFields = Native.DM_PELSWIDTH | Native.DM_PELSHEIGHT | Native.DM_DISPLAYFREQUENCY;
            int result = Native.ChangeDisplaySettingsEx(device, ref now, IntPtr.Zero, Native.CDS_UPDATEREGISTRY, IntPtr.Zero);
            Log.Write("Laptop screen: " + was + " Hz -> " + hz + " Hz" + (result == 0 ? "." : " failed (code " + result + ")."));
            return result == 0;
        }
    }
}
