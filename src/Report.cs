// A plain-text report to paste into a bug report. Leaves out names and folders.

using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Win32;

namespace GpuSnooze
{
    static class Report
    {
        static string Reg(string key, string name)
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(key)) return k == null ? "?" : Convert.ToString(k.GetValue(name) ?? "?", Fmt.Inv).Trim();
        }

        // Takes out the user name, computer name, account ids and any file path.
        public static string Clean(string text, string user, string computer)
        {
            StringBuilder sb = new StringBuilder();
            foreach (string line in text.Split('\n'))
            {
                string l = System.Text.RegularExpressions.Regex.Replace(line, @"[A-Za-z]:\\[^\t\r""|]*", "[folder]");
                l = System.Text.RegularExpressions.Regex.Replace(l, @"S-1-\d+(-\d+)+", "[account]");
                if (user.Length > 2) l = System.Text.RegularExpressions.Regex.Replace(l, System.Text.RegularExpressions.Regex.Escape(user), "[user]", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (computer.Length > 2) l = System.Text.RegularExpressions.Regex.Replace(l, System.Text.RegularExpressions.Regex.Escape(computer), "[computer]", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                sb.Append(l).Append('\n');
            }
            return sb.ToString().TrimEnd('\n') + "\n";
        }

        public static string Build(View v, Settings settings, Monitor monitor)
        {
            const string bios = @"HARDWARE\DESCRIPTION\System\BIOS", windows = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
            StringBuilder b = new StringBuilder();
            b.Append("BladeBattery ").Append(About.Version).Append('\n');
            b.Append("Laptop: ").Append(Reg(bios, "SystemManufacturer")).Append(' ').Append(Reg(bios, "SystemProductName")).Append('\n');
            b.Append("Processor: ").Append(Reg(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString")).Append('\n');
            b.Append("Windows: ").Append(Reg(windows, "DisplayVersion")).Append(", build ").Append(Reg(windows, "CurrentBuild")).Append('.').Append(Reg(windows, "UBR")).Append('\n');
            b.Append("GPU: ").Append(v.HasGpu ? v.GpuName : "no NVIDIA GPU found").Append(v.HasOtherGpu ? ", plus built-in graphics" : ", no other graphics").Append("; now ").Append(v.CardHeld ? "card still powered, GPU " : "").Append(v.Power.ToString().ToLowerInvariant()).Append('\n');
            foreach (ScreenInfo s in v.Screens) b.Append("Screen: ").Append(s.Kind).Append(s.OnNvidia ? " on NVIDIA" : " on built-in graphics").Append('\n');
            b.Append("Battery: ").Append(v.Pct < 0 ? "none" : v.Pct + "%, full charge " + Fmt.N(v.FullWh, "0.0") + " Wh of " + Fmt.N(v.DesignWh, "0.0") + " Wh").Append(v.OnBattery ? ", on battery, " + Fmt.Watts(v.Watts) : ", plugged in").Append('\n');
            b.Append("Battery saver: ").Append(v.SaverOn ? "on" : "off").Append("; Windows Energy Saver: ").Append(v.EnergySaver ? "on" : "off").Append('\n');
            b.Append("\nBattery days\n");
            foreach (Usage u in v.Days)
                if (u.Seconds >= 600) b.Append("  ").Append(u.From.ToString("yyyy-MM-dd", Fmt.Inv)).Append("  ").Append(Fmt.Dur(u.Seconds)).Append(", ").Append(Fmt.Watts(u.AvgWatts)).Append(", ").Append(Fmt.N(u.WakesPerHour, "0.0")).Append(" wakes an hour\n");
            b.Append("Cost of a wake: ").Append(double.IsNaN(v.CostPerWake) ? "not measured yet" : Fmt.N(v.CostPerWake, "0.000") + " Wh").Append('\n');
            b.Append("\nCauses\n");
            foreach (Suspect s in v.Suspects) b.Append("  ").Append(s.Level).Append(": ").Append(s.Key).Append(", ").Append(s.Hits).Append(" of ").Append(s.Total).Append(", ").Append(s.Clear).Append(" clearly before (chance ").Append(s.Chance.ToString("0.00", Fmt.Inv)).Append(")").Append(s.With.Count > 0 ? "; with " + string.Join(", ", s.With.ConvertAll(delegate(Suspect w) { return w.Key; }).ToArray()) : "").Append('\n');
            b.Append("\nCheck-up\n");
            foreach (Finding f in Checkup.Run(v, settings, monitor)) b.Append("  ").Append(f.Level).Append(": ").Append(f.Title).Append('\n');
            b.Append("\nLast wakes\n");
            for (int i = 0; i < v.Wakes.Count && i < 15; i++)
            {
                Wake w = v.Wakes[i];
                b.Append("  ").Append(w.Start.ToString("MM-dd HH:mm:ss", Fmt.Inv)).Append(w.OnBattery ? " battery " : " mains ").Append(Fmt.N(w.AwakeSeconds, "0")).Append(" s | before: ").Append(string.Join(", ", w.Before.ToArray()))
                 .Append(" | using: ").Append(string.Join(", ", w.Holders.ToArray())).Append(" | busy: ").Append(string.Join(", ", w.Active.ToArray())).Append('\n');
            }
            return Clean(b.ToString(), Environment.UserName, Environment.MachineName).Replace("\n", "\r\n");
        }
    }
}
