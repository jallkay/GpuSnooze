// The scheduled task runs this as SYSTEM, from C:\Program Files\GpuSnooze. It takes no arguments and does one thing:
// turns NVIDIA's HDMI sound device off or on to suit the power source. See src/Hdmi.cs.

using System;
using System.Reflection;

[assembly: AssemblyTitle("GpuSnooze HDMI sound helper")]
[assembly: AssemblyProduct("GpuSnooze")]
[assembly: AssemblyCompany("GpuSnooze contributors")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace GpuSnooze
{
    static class Helper
    {
        static int Main()
        {
            try { return Hdmi.Switch(2000) ? 0 : 1; }
            catch (Exception ex) { Hdmi.Note("Error: " + ex.Message); return 1; }
        }
    }
}
