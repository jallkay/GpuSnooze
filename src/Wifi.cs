// Is the Wi-Fi driver old? Windows Update often doesn't offer newer ones: on the test laptop it offered nothing, with a
// driver from 2021 in use and one from this month on Intel's site. This only reads what Windows knows about the driver.
// It never goes online itself: the button opens the maker's own page in the browser.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security;
using Microsoft.Win32;

namespace GpuSnooze
{
    class WifiDriver
    {
        public string Name, Version, Provider, Id;
        public DateTime Date;

        const int OldYears = 2;
        static readonly Guid NetClass = new Guid("4d36e972-e325-11ce-bfc1-08002be10318");
        static readonly Guid DriverInfo = new Guid("a8b865dd-2e3d-4094-ad97-e593a70c75d6"), DeviceInfo = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0");

        // Windows' own drivers carry a made-up date, so nothing can be said about those.
        public bool IsOld(DateTime now) { return Date.Year >= 2010 && Date < now.AddYears(-OldYears) && Provider.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) < 0; }

        // Where to get a newer one. Only Intel offers its drivers to everyone; the others leave it to the laptop's maker.
        public bool FromIntel { get { return Id.IndexOf("VEN_8086", StringComparison.OrdinalIgnoreCase) >= 0 || Id.IndexOf("VID_8087", StringComparison.OrdinalIgnoreCase) >= 0; } }

        public const string IntelPage = "https://www.intel.com/content/www/us/en/download/19351/intel-wireless-wi-fi-drivers-for-windows-10-and-windows-11.html";

        // The Wi-Fi cards that are here now.
        public static List<WifiDriver> Read()
        {
            List<WifiDriver> found = new List<WifiDriver>();
            foreach (string id in Native.DeviceIds(NetClass))
            {
                if (!id.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase) && !id.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase)) continue; // the rest are made of software
                try
                {
                    if (!IsWifi(Native.DeviceText(id, DeviceInfo, 11))) continue;
                    byte[] date = Native.DeviceProperty(id, DriverInfo, 2, 16);
                    WifiDriver w = new WifiDriver();
                    w.Id = id;
                    w.Name = Native.DeviceName(id) ?? "Wi-Fi card";
                    w.Version = Native.DeviceText(id, DriverInfo, 3) ?? "";
                    w.Provider = Native.DeviceText(id, DriverInfo, 9) ?? "";
                    if (date != null && date.Length >= 8) w.Date = DateTime.FromFileTimeUtc(BitConverter.ToInt64(date, 0));
                    found.Add(w);
                }
                catch (ArgumentOutOfRangeException) { } // a date that isn't one
                catch (SecurityException) { }
                catch (UnauthorizedAccessException) { }
            }
            return found;
        }

        // The driver's registry entry says what kind of network it is: 9 is Wi-Fi.
        static bool IsWifi(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + key))
                return k != null && Convert.ToString(k.GetValue("*PhysicalMediaType"), CultureInfo.InvariantCulture) == "9";
        }

        public string Title { get { return "Your Wi-Fi driver is from " + Date.ToString("MMMM yyyy", Fmt.Inv); } }

        public string Detail
        {
            get
            {
                return Name + ", version " + Version + ". Newer drivers fix bugs and security holes, and can handle power better. Windows Update often doesn't offer them. " +
                    (FromIntel ? "Get it from Intel's own page, not a \"driver download\" site: choose the Windows 11 and 10, 64-bit file."
                               : "Get it from your laptop maker's support page for your exact model, not a \"driver download\" site. Windows sometimes has one too, under optional updates.") +
                    " Do it while plugged in. Wi-Fi drops out for a minute, and you may need to restart the laptop before the new driver is used.";
            }
        }
    }
}
