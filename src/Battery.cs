// The laptop's battery, read straight from its driver: the figures WMI shows, without starting WMI.
// Laptops with two batteries are added together.

using System;
using System.Collections.Generic;
using Microsoft.Win32.SafeHandles;

namespace GpuSnooze
{
    class BatteryStatus
    {
        public bool Discharging;
        public double RemainWh = double.NaN;
        public double Watts = double.NaN;      // draw while discharging, otherwise NaN
        public double FullWh = double.NaN;
        public double DesignWh = double.NaN;
        public int Cycles;
    }

    class Battery : IDisposable
    {
        static readonly Guid BatteryClass = new Guid("72631e54-78a4-11d0-bcf7-00aa00b7b32a");
        const uint QueryTag = 0x294040, QueryInformation = 0x294044, QueryStatus = 0x29404C;
        // No laptop draws this much from its battery; some report nonsense for a moment after waking.
        const double ImpossibleWatts = 250;

        class Cell { public SafeFileHandle Handle; public uint Tag; }
        List<Cell> cells;

        void Open()
        {
            if (cells != null) return;
            cells = new List<Cell>();
            foreach (string path in Native.DevicePaths(BatteryClass))
            {
                SafeFileHandle h = Native.CreateFile(path, Native.GENERIC_READ | Native.GENERIC_WRITE, Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE, IntPtr.Zero, Native.OPEN_EXISTING, 0x80, IntPtr.Zero);
                byte[] tag = new byte[4];
                int got;
                if (!h.IsInvalid && Native.DeviceIoControl(h, QueryTag, new byte[4], 4, tag, 4, out got, IntPtr.Zero) && got == 4 && BitConverter.ToUInt32(tag, 0) != 0)
                {
                    Cell c = new Cell();
                    c.Handle = h;
                    c.Tag = BitConverter.ToUInt32(tag, 0);
                    cells.Add(c);
                }
                else h.Dispose();
            }
        }

        void Close()
        {
            if (cells != null) foreach (Cell c in cells) c.Handle.Dispose();
            cells = null;
        }

        static bool Ask(Cell c, uint code, byte[] input, byte[] output)
        {
            Array.Copy(BitConverter.GetBytes(c.Tag), 0, input, 0, 4);
            int got;
            return Native.DeviceIoControl(c.Handle, code, input, input.Length, output, output.Length, out got, IntPtr.Zero) && got >= output.Length;
        }

        // Null if there's no battery or it can't be read.
        public BatteryStatus Read(bool withCapacity)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                Open();
                if (cells.Count == 0) { Close(); return null; }
                BatteryStatus s = new BatteryStatus();
                bool ok = true;
                foreach (Cell c in cells)
                {
                    byte[] output = new byte[16];
                    if (!Ask(c, QueryStatus, new byte[20], output)) { ok = false; break; }
                    int flags = BitConverter.ToInt32(output, 0);
                    uint capacity = BitConverter.ToUInt32(output, 4);
                    int rate = BitConverter.ToInt32(output, 12);
                    if (capacity != 0xFFFFFFFF) s.RemainWh = (double.IsNaN(s.RemainWh) ? 0 : s.RemainWh) + capacity / 1000.0;
                    if ((flags & 2) != 0)
                    {
                        s.Discharging = true;
                        if (rate < 0 && rate != int.MinValue) s.Watts = (double.IsNaN(s.Watts) ? 0 : s.Watts) + -(double)rate / 1000.0;
                    }
                    if (!withCapacity) continue;
                    byte[] info = new byte[36];
                    if (!Ask(c, QueryInformation, new byte[12], info)) continue;
                    int design = BitConverter.ToInt32(info, 12), full = BitConverter.ToInt32(info, 16);
                    if (design > 0) s.DesignWh = (double.IsNaN(s.DesignWh) ? 0 : s.DesignWh) + design / 1000.0;
                    if (full > 0) s.FullWh = (double.IsNaN(s.FullWh) ? 0 : s.FullWh) + full / 1000.0;
                    s.Cycles = Math.Max(s.Cycles, BitConverter.ToInt32(info, 32));
                }
                if (ok)
                {
                    if (s.Watts > ImpossibleWatts) s.Watts = double.NaN;
                    return s;
                }
                Close(); // the battery's tag changes after a battery event: open it again
            }
            return null;
        }

        public void Dispose() { Close(); }
    }
}
