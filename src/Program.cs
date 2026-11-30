using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace AutoTask
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) Theme.Scale = g.DpiX / 96f;

            EmbeddedMacro macro = null;
            try { macro = EmbeddedMacro.TryReadFrom(Assembly.GetEntryAssembly().Location); }
            catch (IOException) { }
            if (macro != null)
            {
                Application.Run(new MacroRunnerForm(macro));
                return 0;
            }

            bool created;
            using (var mutex = new Mutex(true, "AutoTask.SingleInstance.v1", out created))
            {
                if (!created)
                {
                    IntPtr other = Native.FindWindow(null, MainForm.BaseTitle);
                    if (other != IntPtr.Zero)
                    {
                        Native.ShowWindow(other, 9);
                        Native.SetForegroundWindow(other);
                    }
                    return 0;
                }
                Application.Run(new MainForm(args));
                GC.KeepAlive(mutex);
            }
            return 0;
        }
    }

    /// <summary>The small window shown by a macro built with Make EXE: plays once and exits, like TinyTask's compiled files.</summary>
    sealed class MacroRunnerForm : Form
    {
        readonly EmbeddedMacro macro;
        readonly Player player = new Player();
        readonly InputHook hook = new InputHook();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 100 };
        readonly Label status;

        public MacroRunnerForm(EmbeddedMacro macro)
        {
            this.macro = macro;
            Text = "AutoTask macro";
            BackColor = Theme.Navy;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            TopMost = true;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(Theme.S(340), Theme.S(112));
            try { Icon = Icon.ExtractAssociatedIcon(Assembly.GetEntryAssembly().Location); } catch (ArgumentException) { }

            status = Ui.Text(this, "Starting", 20, 16, 300, 26, 16f, Theme.White, true);
            Ui.Text(this, "Pause or Scroll Lock stops it", 20, 42, 190, 22, 13f);
            var stop = Ui.Place(this, new UiButton("Stop", ButtonKind.Primary) { Glyph = Glyph.Stop }, 216, 54, 104, 40);
            stop.Click += (s, e) => player.Stop();

            hook.StopPressed = () => player.Stop();
            hook.StopKeysActive = true;
            timer.Tick += OnTick;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.DarkTitleBar(Handle);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            hook.Start();
            player.Start(macro.Events, macro.Speed, macro.Loops);
            timer.Start();
        }

        void OnTick(object sender, EventArgs e)
        {
            if (!player.IsRunning) { timer.Stop(); Close(); return; }
            status.Text = macro.Loops == 1 ? "Playing" : macro.Loops == 0 ? "Playing, loop " + player.Loop : "Playing, loop " + player.Loop + " of " + macro.Loops;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            player.Stop();
            for (int i = 0; i < 40 && player.IsRunning; i++) Thread.Sleep(25);
            hook.Dispose();
            base.OnFormClosing(e);
        }
    }
}
