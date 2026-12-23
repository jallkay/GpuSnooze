// The scheduled tasks run this as SYSTEM, from folders in Program Files that only administrators can change.
//   no arguments   turns NVIDIA's HDMI sound device off or on to suit the power source. See src/Hdmi.cs.
//   --block        keeps apps from opening the NVIDIA GPU on battery, for as long as the app asks. See src/Block.cs.

using System;
using System.Reflection;

[assembly: AssemblyTitle("BladeBattery helper")]
[assembly: AssemblyProduct("BladeBattery")]
[assembly: AssemblyCompany("BladeBattery contributors")]
[assembly: AssemblyVersion("1.1.0.0")]

namespace GpuSnooze
{
    static class Helper
    {
        static int Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--block")
            {
                try { Block.Run(); return 0; }
                catch (Exception ex) { Block.Note("Error: " + ex.Message); return 1; }
            }
            try { return Hdmi.Switch(2000) ? 0 : 1; }
            catch (Exception ex) { Hdmi.Note("Error: " + ex.Message); return 1; }
        }
    }
}
