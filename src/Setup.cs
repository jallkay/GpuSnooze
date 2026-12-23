// Installing and removing. One exe does everything: there's no separate installer, and none of this needs admin rights.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace GpuSnooze
{
    static class Setup
    {
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\GpuSnooze";

        public static string InstallDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", About.Id); } }
        public static string InstalledExe { get { return Path.Combine(InstallDir, About.Id + ".exe"); } }
        static string OldShortcut { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), About.Id + ".lnk"); } }
        static string Shortcut { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), About.Name + ".lnk"); } }
        public static string ThisExe { get { return Process.GetCurrentProcess().MainModule.FileName; } }
        public static bool RunningInstalled { get { return string.Equals(ThisExe, InstalledExe, StringComparison.OrdinalIgnoreCase); } }

        public static string InstalledVersion()
        {
            try { return File.Exists(InstalledExe) ? FileVersionInfo.GetVersionInfo(InstalledExe).ProductVersion : null; }
            catch (IOException) { return null; }
        }

        // The first thing people see. Returns "install", "run" or null.
        public static string Ask(out bool startup)
        {
            startup = true;
            string old = InstalledVersion();
            Theme.Load();
            using (Form f = new Form())
            {
                f.Text = About.Name + " " + About.Version;
                f.Font = Theme.Body;
                f.BackColor = Theme.Back;
                f.ForeColor = Theme.Text;
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.MaximizeBox = f.MinimizeBox = false;
                f.StartPosition = FormStartPosition.CenterScreen;
                f.AutoScaleMode = AutoScaleMode.None;
                f.Icon = Theme.TrayIcon(GpuPower.Asleep, false, 32);
                Stack s = new Stack();
                s.Dock = DockStyle.Fill;
                s.BackColor = Theme.Back;
                s.Gap = Theme.S(10);
                s.Padding = new Padding(Theme.S(22), Theme.S(20), Theme.S(22), Theme.S(20));
                s.Put(new TextBlock(old == null ? "Find out what's waking your NVIDIA GPU" : "Update " + About.Name + " " + old + " to " + About.Version, Theme.Title, Theme.Text));
                s.Put(new TextBlock("BladeBattery sits in the tray and watches what wakes the graphics card on battery. It never changes anything unless you press a button for it, and it never goes online.", Theme.Body, Theme.Text));
                CheckBox box = null;
                if (old == null)
                {
                    Option o = new Option("Start with Windows", "Recommended. It can only catch wakes while it's running.", true, delegate { });
                    box = o.Box;
                    s.Put(o);
                }
                s.Put(new TextBlock("It installs just for you, without admin rights, in " + (old == null ? "your Programs folder. Remove it from Installed apps like anything else." : "the same place. Your settings and history are kept."), Theme.Small, Theme.Muted));
                string result = null;
                Row r = new Row();
                FlatButton go = new FlatButton(old == null ? "Install" : "Update", true, delegate { result = "install"; f.Close(); });
                r.Controls.Add(go);
                if (old == null) r.Controls.Add(new FlatButton("Just run it", false, delegate { result = "run"; f.Close(); }));
                r.Controls.Add(new FlatButton("Cancel", false, delegate { f.Close(); }));
                s.Put(r);
                f.Controls.Add(s);
                f.AcceptButton = go;
                int width = Theme.S(520);
                f.ClientSize = new Size(width, s.HeightFor(width));
                f.Load += delegate { Theme.DarkTitle(f); };
                f.ShowDialog();
                if (box != null) startup = box.Checked;
                return result;
            }
        }

        // Copies this exe into place. Any copy already running must have been asked to stop first.
        public static void Install(bool startup)
        {
            bool update = File.Exists(InstalledExe);
            Directory.CreateDirectory(InstallDir);
            for (int i = 0; ; i++)
            {
                try { File.Copy(ThisExe, InstalledExe, true); break; }
                catch (IOException) { if (i >= 20) throw; Thread.Sleep(250); } // the old copy is still closing
            }
            MakeShortcut();
            try { File.Delete(OldShortcut); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            if (!update) Startup.SetSelf(InstalledExe, startup);
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", About.Name);
                k.SetValue("DisplayVersion", About.Version);
                k.SetValue("DisplayIcon", InstalledExe);
                k.SetValue("Publisher", About.Name + " contributors");
                k.SetValue("InstallLocation", InstallDir);
                k.SetValue("UninstallString", "\"" + InstalledExe + "\" --uninstall");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                k.SetValue("EstimatedSize", (int)(new FileInfo(InstalledExe).Length / 1024), RegistryValueKind.DWord);
            }
            Log.Write((update ? "Updated to " : "Installed ") + About.Version + ".");
        }

        static void MakeShortcut()
        {
            try
            {
                Type t = Type.GetTypeFromProgID("WScript.Shell", true);
                object shell = Activator.CreateInstance(t);
                object link = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { Shortcut });
                Type l = link.GetType();
                l.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { InstalledExe });
                l.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { InstallDir });
                l.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { "Shows what wakes your NVIDIA GPU" });
                l.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
            }
            catch (Exception ex) { Log.Write("Couldn't add the Start menu shortcut: " + ex.Message); } // handy, not essential
        }

        public static void InstallFromApp(Form owner)
        {
            try { Install(true); }
            catch (Exception ex) { MessageBox.Show(owner, "Couldn't install: " + ex.Message, About.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            Program.RestartInto(InstalledExe, "--show");
        }

        public static void UninstallFromApp(Form owner)
        {
            Program.RestartInto(InstalledExe, "--uninstall");
        }

        // Puts back everything GpuSnooze changed, then removes it.
        public static int Uninstall()
        {
            Environment.CurrentDirectory = Path.GetTempPath(); // Windows can't remove a folder that a program is working in
            Settings settings = new Settings(Paths.Settings);
            List<Change> changes;
            try { changes = Journal.InPlace(true); }
            catch (Exception ex)
            {
                MessageBox.Show("BladeBattery can't read its list of changes, so it can't put them back. Close any program that has changes.csv open, then try again.\n\n" + ex.Message, About.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 4;
            }
            string text = "Remove BladeBattery?";
            List<string> undo = new List<string>();
            foreach (Change c in changes) undo.Add(c.Label);
            if (Admin.HdmiInstalled) undo.Add("NVIDIA HDMI sound off on battery (Windows will ask for permission)");
            if (Block.Installed) undo.Add("Keeping apps off the NVIDIA GPU (Windows will ask for permission)");
            if (PowerPlan.Name(Saver.PlanGuid) != null) undo.Add("Battery saver");
            bool held = settings.Text("updates.held", "").Length > 0;
            if (held) undo.Add("App updates held until you plug in");
            int hz = settings.Number("refresh.was", 0, 0, 1000);
            if (hz > 0) undo.Add("Screen refresh rate, back to " + hz + " Hz");
            if (undo.Count > 0) text += "\n\nThese changes will be put back first:\n  - " + string.Join("\n  - ", undo.ToArray());
            if (MessageBox.Show(text, About.Name, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return 1;

            Program.StopRunningCopy();
            if (Block.Installed && !Admin.HdmiInstalled)
            {
                int code;
                string problem = Admin.Do("block-off", out code);
                if (problem != null)
                {
                    Log.Flush();
                    MessageBox.Show("BladeBattery hasn't been removed, because the helper that keeps apps off the NVIDIA GPU is still in place.\n\n" + problem, About.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return 4;
                }
            }
            if (Admin.HdmiInstalled)
            {
                int code;
                string problem = Admin.Do(Block.Installed ? "block-off-hdmi-undo" : "hdmi-undo", out code);
                if (code == Admin.Missing && MessageBox.Show(problem + "\n\nRemove the fix anyway? If the device comes back turned off, turn it on in Device Manager: Sound, NVIDIA High Definition Audio, Enable device.",
                    About.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes) problem = Admin.Do("hdmi-undo-anyway", out code);
                if (problem != null)
                {
                    // Stay installed: nothing else could remove that task.
                    Log.Flush();
                    MessageBox.Show("BladeBattery hasn't been removed, because the HDMI sound fix is still in place.\n\n" + problem, About.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return 4;
                }
            }
            List<string> failed = new List<string>();
            if (!new Saver(settings).Remove()) failed.Add("Battery saver. To put it back yourself: choose another plan in Control Panel > Power Options.");
            if (held) { string m = new Updates(settings).Release(); if (m != null) failed.Add("App updates. To put them back yourself: open each app's updater in Task Scheduler, Conditions, and untick 'Start the task only if the computer is on AC power'."); }
            foreach (Change c in changes) { string m = Undo.One(c); if (m != null) failed.Add(c.Label + ": " + m); }
            if (hz > 0)
            {
                Gpu gpu = new Gpu();
                gpu.Find();
                if (ScreenRate.Choose(settings, false, gpu) != null) failed.Add("Screen refresh rate. To put it back yourself: Settings > System > Display > Advanced display, " + hz + " Hz.");
            }
            if (failed.Count > 0)
            {
                Log.Flush();
                if (MessageBox.Show("Some changes couldn't be put back:\n\n" + string.Join("\n\n", failed.ToArray()) + "\n\nRemove BladeBattery anyway?", About.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return 4;
            }

            bool history = MessageBox.Show("Delete your BladeBattery settings and history too?", About.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
            Startup.SetSelf(InstalledExe, false);
            Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
            try { File.Delete(Shortcut); File.Delete(OldShortcut); } catch (IOException) { }
            Log.Flush();
            if (history && string.Equals(Paths.Data, Paths.DefaultData, StringComparison.OrdinalIgnoreCase)) DeleteOwnFiles();
            RemoveProgram();
            MessageBox.Show("BladeBattery has been removed.", About.Name);
            return 0;
        }

        // Only files GpuSnooze writes, by name. The folder goes too if that leaves it empty.
        static void DeleteOwnFiles()
        {
            foreach (string f in new string[] { Paths.Settings, Paths.Log, Paths.Wakes, Paths.Signals, Paths.History, Paths.Sleeps, Paths.Health, Paths.Changes, Paths.Apps, Paths.Usage })
                foreach (string p in new string[] { f, Path.ChangeExtension(f, null) + ".old.csv" })
                    try { File.Delete(p); } catch (IOException) { }
            try { Directory.Delete(Paths.Data, false); } catch (IOException) { }
        }

        // Windows won't delete a running exe but will move it, so it moves itself to the temp folder.
        static void RemoveProgram()
        {
            try
            {
                if (RunningInstalled) File.Move(InstalledExe, Path.Combine(Path.GetTempPath(), "GpuSnooze-removed-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp"));
                else File.Delete(InstalledExe);
                Directory.Delete(InstallDir, false);
            }
            catch (Exception ex)
            {
                if (File.Exists(InstalledExe)) MessageBox.Show("One file couldn't be removed: " + InstalledExe + "\n(" + ex.Message + ")", About.Name);
            }
        }
    }
}
