// A small app for tests.exe --closing to close. An ordinary windowed program, because Windows closes command-line ones differently.
//   plain: closes when asked.  saving: asks about saving, so it stays.  tray: hides when closed, and carries on.
//   hidden: has never shown a window.  stubborn: the same, and won't be closed.
//   family: hidden, with a helper that has no windows at all, as browsers and chat apps have.

using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

static class StandIn
{
    [STAThread]
    static void Main(string[] args)
    {
        string kind = args.Length > 0 ? args[0] : "plain";
        Timer t = new Timer(); // never left behind
        t.Interval = 60000;
        t.Tick += delegate { Environment.Exit(9); };
        t.Start();
        if (kind == "helper") // finishes when the one that started it does
        {
            try { using (Process p = Process.GetProcessById(int.Parse(args[1]))) p.WaitForExit(60000); } catch (ArgumentException) { }
            return;
        }
        if (kind == "family") Process.Start(Process.GetCurrentProcess().MainModule.FileName, "helper " + Process.GetCurrentProcess().Id);
        TestForm f = new TestForm(kind);
        if (kind == "hidden" || kind == "stubborn" || kind == "family") { IntPtr h = f.Handle; Application.Run(); GC.KeepAlive(h); }
        else Application.Run(f);
    }

    class TestForm : Form
    {
        readonly string kind;

        public TestForm(string kind)
        {
            this.kind = kind;
            Text = "GpuSnooze test: " + kind;
            Size = new Size(240, 80);
            StartPosition = FormStartPosition.Manual;
            Location = new Point(10, 10);
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x11) { m.Result = (IntPtr)(kind == "stubborn" ? 0 : 1); return; }                        // may it be closed?
            if (m.Msg == 0x16) { if (m.WParam != IntPtr.Zero && kind != "stubborn") Environment.Exit(5); return; } // it's being closed
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (kind == "saving") e.Cancel = true;            // "Save your work?"
            if (kind == "tray") { e.Cancel = true; Hide(); }  // carries on by the clock
            base.OnFormClosing(e);
        }
    }
}
