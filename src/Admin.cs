// The one fix that needs admin rights: NVIDIA's HDMI sound device off on battery, on when plugged in.
//
// Why: when Windows audio opens that device, the whole GPU powers up. It does that whenever sound devices change, such
// as Bluetooth headphones connecting. On the test laptop, opening it woke the GPU 3 times out of 3; the laptop's own
// sound chip, 0 out of 3.
//
// How: a scheduled task runs a small helper as SYSTEM at start-up, on plugging in or out, and on waking. Anything SYSTEM
// runs must be out of reach of ordinary programs, so:
//   - the helper lives in a folder in Program Files that only administrators can change, made fresh each time
//   - it's carried inside this exe and written from memory. Copying a file from the user's folder instead would let
//     another program swap that file at the last moment
//   - Windows is only asked for permission from the installed copy, with nothing unexpected beside it to be loaded

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace GpuSnooze
{
    static class Admin
    {
        public const int Ok = 0, Declined = 1, NotAdmin = 2, NoDevice = 3, Failed = 4, Missing = 5, NoFiles = 6, NoTask = 7, NoSwitch = 8;
        // Goes up when helper/Helper.cs or src/Hdmi.cs changes, so people who already have the fix are offered the new one.
        public const string HelperVersion = "2";
        const string TaskName = "GpuSnooze HDMI sound", BlockTask = "BladeBattery GPU block", HelperName = "GpuSnoozeHelper.exe";

        static string HelperExe { get { return Path.Combine(Hdmi.Dir, HelperName); } }

        // In place now? Readable without admin rights.
        public static bool HdmiInstalled { get { return File.Exists(Hdmi.StateFile); } }

        public static bool HelperIsOld
        {
            get
            {
                try { return HdmiInstalled && Hdmi.Load().Helper != HelperVersion; }
                catch (Exception) { return false; }
            }
        }

        // pnputil can switch devices from Windows 10 version 2004.
        public static bool WindowsCanSwitch
        {
            get
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                    return k != null && Fmt.Int(k.GetValue("CurrentBuild") as string, 0) >= 19041;
            }
        }

        public static bool IsAdmin()
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent()) return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool GetTokenInformation(IntPtr token, int what, out int value, int size, out int needed);

        // Started with "Run as administrator" on a PC where that's a separate thing from starting normally.
        public static bool RaisedOnPurpose()
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
            {
                int type, needed;
                return GetTokenInformation(id.Token, 18, out type, 4, out needed) && type == 2; // TokenElevationType, Full
            }
        }

        // Why this copy shouldn't be given admin rights, or null if it's fine.
        public static string WhyNot(string exe, string installed)
        {
            if (!string.Equals(exe, installed, StringComparison.OrdinalIgnoreCase))
                return "Install BladeBattery first (on the Settings page), then try again. This fix keeps working when BladeBattery isn't running, so BladeBattery needs to stay on the laptop to undo it.";
            foreach (string f in Directory.GetFiles(Path.GetDirectoryName(exe)))
                if (!string.Equals(f, exe, StringComparison.OrdinalIgnoreCase))
                    return "There's a file next to GpuSnooze.exe that shouldn't be there: " + f + "\n\nBladeBattery won't ask for admin rights while it is. Move or delete it, then try again.";
            return null;
        }

        // Asks Windows for admin rights and runs one of the fixed jobs below. Returns null, or what went wrong.
        // Blocks: call it off the window's thread.
        public static string Do(string job, out int code)
        {
            code = Failed;
            string why = WhyNot(Setup.ThisExe, Setup.InstalledExe);
            if (why != null) return why;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Setup.InstalledExe, "--admin " + job);
                psi.Verb = "runas";
                psi.UseShellExecute = true;
                psi.WorkingDirectory = Environment.SystemDirectory;
                using (Process p = Process.Start(psi)) if (p.WaitForExit(180000)) code = p.ExitCode;
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 1223) code = Declined; // "No" at the Windows prompt
                else Log.Write("Couldn't start with admin rights: " + ex.Message);
            }
            string text = Explain(code);
            Log.Write("Admin job " + job + ": " + text);
            return code == Ok ? null : text;
        }

        public static string Explain(int code)
        {
            switch (code)
            {
                case Ok: return "Done.";
                case Declined: return "Nothing was changed, because Windows wasn't given permission.";
                case NotAdmin: return "This needs an administrator account. Nothing was changed.";
                case NoDevice: return "No NVIDIA HDMI sound device was found, so there's nothing to do.";
                case Missing: return "Windows can't see the NVIDIA sound device at the moment, so it can't be turned back on. Your laptop maker's software may have switched the NVIDIA GPU off (\"eco\" or \"integrated only\" mode). Switch it back on there, then try again.";
                case NoFiles: return "Windows wouldn't let the helper be written to Program Files. Nothing was changed. Security software sometimes blocks this.";
                case NoTask: return "Windows wouldn't add the scheduled task. Nothing was changed.";
                case NoSwitch: return "Windows wouldn't switch the NVIDIA sound device. Nothing was changed.";
                default: return "That didn't work.";
            }
        }

        // The elevated side. Only these jobs exist; nothing else can be asked for.
        public static int Run(string job)
        {
            if (!IsAdmin()) return NotAdmin;
            try
            {
                if (job == "hdmi-battery") return Install("battery");
                if (job == "hdmi-always") return Install("always");
                if (job == "hdmi-undo") return Remove(false);
                if (job == "hdmi-undo-anyway") return Remove(true);
                if (job == "block-on") return BlockOn();
                if (job == "block-off") return BlockOff();
                if (job == "block-off-hdmi-undo") { int code = BlockOff(); return code != Ok ? code : Remove(false); } // for the uninstaller, to ask only once
            }
            catch (Exception ex) { Hdmi.Note("Error: " + ex.Message); Block.Note("Error: " + ex.Message); }
            return Failed;
        }

        static int Install(string mode)
        {
            return Hdmi.Devices().Count == 0 ? NoDevice : PutInPlace(mode);
        }

        // Apart, so the tests can run it on a PC without the device.
        internal static int PutInPlace(string mode)
        {
            HdmiState state = Hdmi.Load(); // an older version of this fix may already have turned devices off
            state.Mode = mode;
            state.Helper = HelperVersion;
            try
            {
                FreshFolder(Hdmi.Dir, TaskName);
                Hdmi.Save(state); // before anything else, so that a half-finished job can still be seen and undone
                WriteHelper();
            }
            catch (Exception) { Remove(true); return NoFiles; }

            string xml = Path.Combine(Hdmi.Dir, "task.xml");
            File.WriteAllText(xml, TaskXml(HelperExe), Encoding.Unicode);
            int code = Hdmi.Tool("schtasks.exe", "/create /f /tn \"" + TaskName + "\" /xml \"" + xml + "\"");
            File.Delete(xml);
            if (code != 0) { Remove(true); return NoTask; }

            if (!Hdmi.Switch(0)) { Remove(true); return NoSwitch; }
            Hdmi.Note("Installed, mode: " + mode + ".");
            return Ok;
        }

        // Turns back on whatever this fix turned off, then removes the task and the folder.
        static int Remove(bool evenIfMissing)
        {
            HdmiState state = Hdmi.Load();
            if (!evenIfMissing) foreach (string id in state.Off) if (Hdmi.IsMissing(id)) return Missing;

            Hdmi.Tool("schtasks.exe", "/end /tn \"" + TaskName + "\"");
            Hdmi.Tool("schtasks.exe", "/delete /f /tn \"" + TaskName + "\"");
            if (Hdmi.Tool("schtasks.exe", "/query /tn \"" + TaskName + "\"") == 0) return Failed;

            bool ok = true;
            foreach (string id in state.Off) if (Hdmi.IsDisabled(id)) ok &= Hdmi.Set(id, true, Native.OnBattery());
            if (!ok) return Failed; // the record stays, so it can be tried again
            File.Delete(Hdmi.StateFile);
            try { DeleteFolder(Hdmi.Dir); }
            catch (IOException) { }                  // the helper is still finishing: an empty-handed copy that nothing runs
            catch (UnauthorizedAccessException) { }
            return Ok;
        }

        // ---------- keeping apps off the GPU ----------
        internal static int BlockOn()
        {
            string exe = Path.Combine(Block.Dir, HelperName), xml = Path.Combine(Block.Dir, "task.xml");
            try
            {
                FreshFolder(Block.Dir, BlockTask);
                File.WriteAllBytes(exe, HelperBytes());
                File.WriteAllText(xml, BlockTaskXml(exe), Encoding.Unicode);
            }
            catch (Exception) { BlockOff(); return NoFiles; }
            int code = Hdmi.Tool("schtasks.exe", "/create /f /tn \"" + BlockTask + "\" /xml \"" + xml + "\"");
            File.Delete(xml);
            if (code != 0) { BlockOff(); return NoTask; }
            File.WriteAllLines(Block.StateFile, new string[] { "helper=" + Block.HelperVersion });
            Block.Note("Installed.");
            return Hdmi.Tool("schtasks.exe", "/run /tn \"" + BlockTask + "\"") == 0 ? Ok : NoTask;
        }

        internal static int BlockOff()
        {
            Hdmi.Tool("schtasks.exe", "/end /tn \"" + BlockTask + "\""); // which also lets go of the files
            Hdmi.Tool("schtasks.exe", "/delete /f /tn \"" + BlockTask + "\"");
            if (Hdmi.Tool("schtasks.exe", "/query /tn \"" + BlockTask + "\"") == 0) return Failed;
            for (int i = 0; i < 20; i++) // the helper can take a moment to finish
            {
                try { if (File.Exists(Block.StateFile)) File.Delete(Block.StateFile); DeleteFolder(Block.Dir); return Ok; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                System.Threading.Thread.Sleep(250);
            }
            return File.Exists(Block.StateFile) ? Failed : Ok;
        }

        public static bool BlockHelperIsOld
        {
            get
            {
                try { return Block.Installed && Array.IndexOf(File.ReadAllLines(Block.StateFile), "helper=" + Block.HelperVersion) < 0; }
                catch (IOException) { return false; }
                catch (UnauthorizedAccessException) { return false; }
            }
        }

        public static string BlockTaskXml(string exe)
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.3\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <RegistrationInfo><Description>BladeBattery: keeps apps from opening the NVIDIA GPU on battery, while BladeBattery is running. Turn it off on BladeBattery's Battery saver page.</Description></RegistrationInfo>\r\n" +
                "  <Triggers><BootTrigger><Enabled>true</Enabled></BootTrigger></Triggers>\r\n" +
                "  <Principals><Principal id=\"Author\"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
                "  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>" +
                "<StartWhenAvailable>true</StartWhenAvailable><Enabled>true</Enabled><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>7</Priority><RestartOnFailure><Interval>PT1M</Interval><Count>3</Count></RestartOnFailure></Settings>\r\n" +
                "  <Actions Context=\"Author\"><Exec><Command>" + SecurityElement.Escape("\"" + exe + "\"") + "</Command><Arguments>--block</Arguments></Exec></Actions>\r\n" +
                "</Task>\r\n";
        }

        // A folder that only administrators and SYSTEM can change, whatever was there before.
        static void FreshFolder(string dir, string task)
        {
            Hdmi.Tool("schtasks.exe", "/end /tn \"" + task + "\"");
            DeleteFolder(dir);
            DirectorySecurity s = new DirectorySecurity();
            s.SetAccessRuleProtection(true, false);
            SecurityIdentifier admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            Allow(s, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl);
            Allow(s, admins, FileSystemRights.FullControl);
            Allow(s, new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute);
            s.SetOwner(admins);
            Directory.CreateDirectory(dir, s);
        }

        static void Allow(DirectorySecurity s, SecurityIdentifier who, FileSystemRights what)
        {
            s.AddAccessRule(new FileSystemAccessRule(who, what, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        }

        static void DeleteFolder(string dir)
        {
            if (!Directory.Exists(dir)) return;
            bool link = (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0;
            Directory.Delete(dir, !link); // if it's a link to somewhere else, remove the link and leave that place alone
        }

        public static byte[] HelperBytes()
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(HelperName))
            using (MemoryStream m = new MemoryStream())
            {
                s.CopyTo(m);
                return m.ToArray();
            }
        }

        static void WriteHelper() { File.WriteAllBytes(HelperExe, HelperBytes()); }

        public static string TaskXml(string exe)
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.3\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <RegistrationInfo><Description>BladeBattery: turns NVIDIA's HDMI sound device off on battery and back on when plugged in, because Windows audio opening it wakes the GPU. Undo it from BladeBattery's Check-up page.</Description></RegistrationInfo>\r\n" +
                "  <Triggers>\r\n" +
                "    <BootTrigger><Enabled>true</Enabled><Delay>PT10S</Delay></BootTrigger>\r\n" +
                EventTrigger("Microsoft-Windows-Kernel-Power", 105, "") +          // plugged in or unplugged
                EventTrigger("Microsoft-Windows-Power-Troubleshooter", 1, "<Delay>PT3S</Delay>") + // woke from sleep
                EventTrigger("Microsoft-Windows-Kernel-Power", 507, "") +          // left Modern Standby
                "  </Triggers>\r\n" +
                "  <Principals><Principal id=\"Author\"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
                "  <Settings><MultipleInstancesPolicy>Queue</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>" +
                "<StartWhenAvailable>true</StartWhenAvailable><Enabled>true</Enabled><ExecutionTimeLimit>PT2M</ExecutionTimeLimit><Priority>7</Priority></Settings>\r\n" +
                "  <Actions Context=\"Author\"><Exec><Command>" + SecurityElement.Escape("\"" + exe + "\"") + "</Command></Exec></Actions>\r\n" +
                "</Task>\r\n";
        }

        static string EventTrigger(string provider, int id, string extra)
        {
            string query = "<QueryList><Query Id=\"0\" Path=\"System\"><Select Path=\"System\">*[System[Provider[@Name='" + provider + "'] and EventID=" + id + "]]</Select></Query></QueryList>";
            return "    <EventTrigger><Enabled>true</Enabled><Subscription>" + SecurityElement.Escape(query) + "</Subscription>" + extra + "</EventTrigger>\r\n";
        }
    }
}
