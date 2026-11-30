using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("AutoTask Setup")]
[assembly: AssemblyProduct("AutoTask")]
[assembly: AssemblyDescription("Installs and uninstalls AutoTask")]

namespace AutoTask.Setup
{
    /// <summary>
    /// One program for both jobs. Run as "AutoTask Setup.exe" it installs; the same file is copied into the install
    /// folder as "Uninstall AutoTask.exe", and started under that name (or with /uninstall) it removes AutoTask.
    /// Per-user install: no administrator rights, everything under HKCU and %LocalAppData%.
    /// </summary>
    static class SetupProgram
    {
        public const string AppExe = "AutoTask.exe";
        public const string UninstallExe = "Uninstall AutoTask.exe";
        public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\AutoTask";

        [STAThread]
        static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) Theme.Scale = g.DpiX / 96f;

            var opt = Options.Parse(args);
            string self = Assembly.GetEntryAssembly().Location;
            bool uninstall = opt.Uninstall || Path.GetFileName(self).StartsWith("Uninstall", StringComparison.OrdinalIgnoreCase);

            if (!uninstall)
            {
                if (opt.Silent) return Engine.RunSilent(() => Engine.Install(opt.Dir ?? Engine.DefaultDir(),
                    SetupForm.PreviousChoice("Desktop", true), SetupForm.PreviousChoice("StartMenu", true), SetupForm.PreviousChoice("Associate", true), null)) ? 0 : 1;
                Application.Run(new SetupForm(false, opt.Dir ?? Engine.DefaultDir()));
                return 0;
            }

            string dir = opt.Dir ?? Engine.InstalledDir() ?? Path.GetDirectoryName(self);

            // An exe cannot delete itself, so the uninstaller runs from a temp copy that cleans itself up afterwards.
            if (!opt.Relaunched && IsInside(self, dir))
            {
                string temp = Path.Combine(Path.GetTempPath(), "AutoTask-Uninstall-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".exe");
                File.Copy(self, temp, true);
                string a = "/uninstall /relaunched /dir=\"" + dir.TrimEnd('\\') + "\"" + (opt.Silent ? " /S" : "");
                Process.Start(new ProcessStartInfo(temp, a) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
                return 0;
            }

            int code = 0;
            if (opt.Silent) code = Engine.RunSilent(() => Engine.Uninstall(dir, false, null)) ? 0 : 1;
            else Application.Run(new SetupForm(true, dir));
            if (opt.Relaunched) ScheduleSelfDelete(self, dir);
            return code;
        }

        public static bool IsInside(string file, string dir)
        {
            try
            {
                string f = Path.GetFullPath(file), d = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
                return f.StartsWith(d, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return false; }
        }

        /// <summary>Once this temp copy has exited: deletes it, and the install folder too if it is empty by then
        /// (rmdir without /s only ever removes an empty folder). Retries every second for up to 30 s.</summary>
        static void ScheduleSelfDelete(string self, string dir)
        {
            try
            {
                string me = "\"" + self + "\"", folder = "\"" + dir.TrimEnd('\\') + "\"";
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                    "/d /c for /l %i in (1,1,30) do @(ping 127.0.0.1 -n 2 >nul & del /f /q " + me + " 2>nul & rmdir " + folder +
                    " 2>nul & if not exist " + me + " exit)")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = Path.GetTempPath()
                };
                Process.Start(psi);
            }
            catch (Exception) { }
        }
    }

    sealed class Options
    {
        public bool Uninstall, Silent, Relaunched;
        public string Dir;

        public static Options Parse(string[] args)
        {
            var o = new Options();
            foreach (string raw in args)
            {
                string a = raw.Trim();
                string low = a.ToLowerInvariant();
                if (low == "/uninstall" || low == "-uninstall") o.Uninstall = true;
                else if (low == "/s" || low == "/silent" || low == "/quiet") o.Silent = true;
                else if (low == "/relaunched") o.Relaunched = true;
                else if (low.StartsWith("/dir=") || low.StartsWith("/d=")) o.Dir = a.Substring(a.IndexOf('=') + 1).Trim('"');
            }
            return o;
        }
    }

    // ---- The work itself ----------------------------------------------------------------------------------------------

    static class Engine
    {
        [DllImport("shell32.dll")]
        static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        public static string DefaultDir()
        {
            return InstalledDir() ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\AutoTask");
        }

        public static string InstalledDir()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(SetupProgram.UninstallKey))
                {
                    string d = k == null ? null : k.GetValue("InstallLocation") as string;
                    return string.IsNullOrEmpty(d) ? null : d;
                }
            }
            catch (Exception) { return null; }
        }

        public static bool IsInstalled()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(SetupProgram.UninstallKey))
                    return k != null && k.GetValue("DisplayName") != null;
            }
            catch (Exception) { return false; }
        }

        static Stream Payload()
        {
            return Assembly.GetExecutingAssembly().GetManifestResourceStream("AutoTask.payload.exe");
        }

        static string StartMenuLink()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "AutoTask.lnk");
        }

        static string DesktopLink()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "AutoTask.lnk");
        }

        /// <summary>AutoTask processes started from this folder.</summary>
        public static List<Process> RunningFrom(string dir)
        {
            var list = new List<Process>();
            foreach (var p in Process.GetProcessesByName("AutoTask"))
            {
                try
                {
                    if (SetupProgram.IsInside(p.MainModule.FileName, dir)) list.Add(p);
                    else p.Dispose();
                }
                catch (Exception) { p.Dispose(); }
            }
            return list;
        }

        public static void CloseRunning(string dir)
        {
            foreach (var p in RunningFrom(dir))
            {
                using (p)
                {
                    try
                    {
                        p.CloseMainWindow();
                        if (!p.WaitForExit(4000)) { p.Kill(); p.WaitForExit(2000); }
                    }
                    catch (Exception) { }
                }
            }
        }

        /// <summary>Runs work without UI; returns false on any failure.</summary>
        public static bool RunSilent(Action work)
        {
            try { work(); return true; }
            catch (Exception) { return false; }
        }

        static void Step(Action<int, string> progress, int percent, string text)
        {
            if (progress != null) progress(percent, text);
            Thread.Sleep(progress != null ? 140 : 0); // Lets each step register on screen; installing takes under a second anyway.
        }

        public static void Install(string dir, bool desktop, bool startMenu, bool associate, Action<int, string> progress)
        {
            dir = Path.GetFullPath(dir.Trim());
            Step(progress, 5, "Closing AutoTask if it's open");
            CloseRunning(dir);

            Step(progress, 15, "Creating the folder");
            Directory.CreateDirectory(dir);

            Step(progress, 30, "Copying AutoTask.exe");
            string exe = Path.Combine(dir, SetupProgram.AppExe);
            string tmp = exe + ".new";
            using (var src = Payload())
            using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                src.CopyTo(dst);
            if (File.Exists(exe)) File.Delete(exe);
            File.Move(tmp, exe);

            Step(progress, 50, "Adding the uninstaller");
            string self = Assembly.GetEntryAssembly().Location;
            string uninstaller = Path.Combine(dir, SetupProgram.UninstallExe);
            if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(uninstaller), StringComparison.OrdinalIgnoreCase))
                File.Copy(self, uninstaller, true);

            Step(progress, 62, "Creating shortcuts");
            if (startMenu) Shortcut(StartMenuLink(), exe, dir); else TryDelete(StartMenuLink());
            if (desktop) Shortcut(DesktopLink(), exe, dir); else TryDelete(DesktopLink());

            Step(progress, 76, "Registering with Windows");
            long sizeKb = (new FileInfo(exe).Length + new FileInfo(uninstaller).Length) / 1024;
            using (var k = Registry.CurrentUser.CreateSubKey(SetupProgram.UninstallKey))
            {
                k.SetValue("DisplayName", "AutoTask");
                k.DeleteValue("DisplayVersion", false);
                k.SetValue("Publisher", AppInfo.Publisher);
                k.SetValue("DisplayIcon", exe + ",0");
                k.SetValue("InstallLocation", dir);
                k.SetValue("UninstallString", "\"" + uninstaller + "\"");
                k.SetValue("QuietUninstallString", "\"" + uninstaller + "\" /S");
                k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                k.SetValue("EstimatedSize", (int)sizeKb, RegistryValueKind.DWord);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                k.SetValue("StartMenu", startMenu ? 1 : 0, RegistryValueKind.DWord);
                k.SetValue("Desktop", desktop ? 1 : 0, RegistryValueKind.DWord);
                k.SetValue("Associate", associate ? 1 : 0, RegistryValueKind.DWord);
            }
            // Lets Win+R "autotask" start it.
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\AutoTask.exe"))
            {
                k.SetValue("", exe);
                k.SetValue("Path", dir);
            }

            Step(progress, 88, associate ? "Linking .rec recordings to AutoTask" : "Finishing up");
            RegisterApplication(exe);
            if (associate) Associate(exe); else Unassociate();
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);

            Step(progress, 100, "Done");
        }

        public static void Uninstall(string dir, bool removeSettings, Action<int, string> progress)
        {
            Step(progress, 8, "Closing AutoTask if it's open");
            CloseRunning(dir);

            Step(progress, 24, "Removing shortcuts");
            TryDelete(StartMenuLink());
            TryDelete(DesktopLink());

            Step(progress, 44, "Removing file associations");
            Unassociate();
            TryDeleteKey(@"Software\Classes\Applications\AutoTask.exe");
            TryDeleteKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\AutoTask.exe");
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);

            Step(progress, 64, "Deleting program files");
            // Only files setup put there. Anything else the user saved in the folder stays.
            DeleteWithRetry(Path.Combine(dir, SetupProgram.AppExe));
            DeleteWithRetry(Path.Combine(dir, SetupProgram.UninstallExe));
            TryDelete(Path.Combine(dir, SetupProgram.AppExe + ".new"));
            try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); } catch (Exception) { }

            if (removeSettings)
            {
                Step(progress, 80, "Deleting your settings");
                string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AutoTask");
                TryDelete(Path.Combine(appData, "settings.ini"));
                try { if (Directory.Exists(appData) && !Directory.EnumerateFileSystemEntries(appData).Any()) Directory.Delete(appData); } catch (Exception) { }
                try { string t = Path.Combine(Path.GetTempPath(), "AutoTask"); if (Directory.Exists(t)) Directory.Delete(t, true); } catch (Exception) { }
            }

            Step(progress, 92, "Unregistering from Windows");
            TryDeleteKey(SetupProgram.UninstallKey);
            Step(progress, 100, "Done");
        }

        static void DeleteWithRetry(string path)
        {
            for (int i = 0; i < 10; i++)
            {
                try { if (File.Exists(path)) File.Delete(path); return; }
                catch (IOException) { Thread.Sleep(200); }
                catch (UnauthorizedAccessException) { Thread.Sleep(200); }
            }
            throw new IOException("Couldn't delete " + Path.GetFileName(path) + ". Close any program using it and try again.");
        }

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }
        }

        static void TryDeleteKey(string key)
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(key, false); } catch (Exception) { }
        }

        static void Shortcut(string link, string target, string workDir)
        {
            // Always recreate: drop any existing shortcut so a stale target or icon never survives
            if (File.Exists(link)) { File.SetAttributes(link, FileAttributes.Normal); File.Delete(link); }
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(t);
            try
            {
                dynamic sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { link });
                sc.TargetPath = target;
                sc.WorkingDirectory = workDir;
                sc.IconLocation = target + ",0";
                sc.Description = "AutoTask";
                sc.Save();
                Marshal.FinalReleaseComObject(sc);
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }

        // "Open with" support for recordings and scripts, without taking over other programs' defaults.
        static void RegisterApplication(string exe)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\Applications\AutoTask.exe"))
            {
                k.SetValue("FriendlyAppName", "AutoTask");
                using (var c = k.CreateSubKey(@"shell\open\command")) c.SetValue("", "\"" + exe + "\" \"%1\"");
                using (var s = k.CreateSubKey("SupportedTypes"))
                    foreach (string ext in new[] { ".rec", ".ahk", ".ahk1", ".ahk2", ".py" }) s.SetValue(ext, "");
            }
        }

        const string ProgId = "AutoTask.Recording";

        static void Associate(string exe)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ProgId))
            {
                k.SetValue("", "AutoTask recording");
                using (var i = k.CreateSubKey("DefaultIcon")) i.SetValue("", exe + ",0");
                using (var c = k.CreateSubKey(@"shell\open\command")) c.SetValue("", "\"" + exe + "\" \"%1\"");
            }
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\.rec"))
            {
                string current = k.GetValue("") as string;
                if (string.IsNullOrEmpty(current) || current == ProgId) k.SetValue("", ProgId);
                using (var o = k.CreateSubKey("OpenWithProgids")) o.SetValue(ProgId, new byte[0], RegistryValueKind.None);
            }
        }

        static void Unassociate()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\.rec", true))
                {
                    if (k != null)
                    {
                        if ((k.GetValue("") as string) == ProgId) k.DeleteValue("", false);
                        using (var o = k.OpenSubKey("OpenWithProgids", true)) if (o != null) o.DeleteValue(ProgId, false);
                    }
                }
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\.rec"))
                {
                    bool empty = k != null && k.ValueCount == 0 && k.GetSubKeyNames().All(n =>
                    {
                        using (var s = k.OpenSubKey(n)) return s != null && s.ValueCount == 0 && s.SubKeyCount == 0;
                    });
                    if (empty) TryDeleteKey(@"Software\Classes\.rec");
                }
            }
            catch (Exception) { }
            TryDeleteKey(@"Software\Classes\" + ProgId);
        }
    }

    // ---- Window ---------------------------------------------------------------------------------------------------

    sealed class SetupForm : Form
    {
        const int W = 520, H = 452;
        readonly bool uninstall;
        readonly bool reinstall; // AutoTask was already installed when this window opened
        readonly Image logo = Theme.LoadLogo();
        readonly Panel[] pages;
        readonly UiButton backBtn, nextBtn;
        int page;
        bool working;

        // Install options
        PathBox pathBox;
        UiToggle desktopToggle, startToggle, assocToggle, launchToggle, settingsToggle;
        Label spaceLabel;

        // Progress
        Label progressTitle, progressText;
        UiProgress bar;

        // Finish
        Label doneTitle, doneText;

        readonly string dir;

        public SetupForm(bool uninstall, string dir)
        {
            this.uninstall = uninstall;
            this.reinstall = !uninstall && Engine.IsInstalled();
            this.dir = dir;
            Text = uninstall ? "Uninstall AutoTask" : reinstall ? "Reinstall AutoTask" : "AutoTask Setup";
            BackColor = Theme.Navy;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(Theme.S(W), Theme.S(H));
            DoubleBuffered = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            Ui.Place(this, new Header(this), 0, 0, W, 76);

            pages = uninstall
                ? new[] { BuildUninstallPage(), BuildProgressPage(), BuildDonePage() }
                : new[] { BuildWelcomePage(), BuildProgressPage(), BuildDonePage() };

            Ui.Place(this, new Divider(), 0, H - 66, W, 1);
            backBtn = Ui.Place(this, new UiButton("Cancel", ButtonKind.Ghost), W - 24 - 120 - 10 - 104, H - 52, 104, 38);
            nextBtn = Ui.Place(this, new UiButton(uninstall ? "Uninstall" : reinstall ? "Reinstall" : "Install", ButtonKind.Primary), W - 24 - 120, H - 52, 120, 38);
            backBtn.Click += (s, e) => Close();
            nextBtn.Click += (s, e) => Next();
            ShowPage(0);
            AcceptButtonFocus();
        }

        void AcceptButtonFocus() { ActiveControl = nextBtn; }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.DarkTitleBar(Handle);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (working) { e.Cancel = true; return; }
            base.OnFormClosing(e);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape && !working) { Close(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        Panel NewPage()
        {
            var p = new Panel { BackColor = Theme.Navy };
            Ui.Place(this, p, 0, 76, W, H - 76 - 66);
            return p;
        }

        void ShowPage(int index)
        {
            page = index;
            for (int i = 0; i < pages.Length; i++) pages[i].Visible = i == index;
        }

        // ---- Header ---------------------------------------------------------------------------------------------

        sealed class Header : Control
        {
            readonly SetupForm form;
            public Header(SetupForm form)
            {
                this.form = form;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                Theme.Prepare(g);
                g.Clear(Theme.NavyDeep);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(form.logo, Theme.S(22), Theme.S(15), Theme.S(46), Theme.S(46));
                using (var b = new SolidBrush(Theme.White))
                using (var f = new StringFormat { LineAlignment = StringAlignment.Center })
                    g.DrawString("AutoTask", Theme.Ui(23f, true), b, new RectangleF(Theme.S(78), 0, Theme.S(200), Height), f);

                string pill = (form.uninstall ? "Uninstaller" : "Setup");
                Font pf = Theme.Ui(13f, true);
                float tw = g.MeasureString(pill, pf).Width;
                float h = Theme.S(30), w = tw + Theme.S(36);
                var r = new RectangleF(Width - Theme.S(22) - w, (Height - h) / 2f, w, h);
                using (var path = Theme.Rounded(r, h / 2f))
                using (var b = new SolidBrush(Theme.Card))
                    g.FillPath(b, path);
                float dot = Theme.S(9);
                using (var b = new SolidBrush(form.uninstall ? Theme.Muted : Theme.Green))
                    g.FillEllipse(b, r.X + Theme.S(12), r.Y + (h - dot) / 2f, dot, dot);
                using (var b = new SolidBrush(Theme.White))
                using (var f = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                    g.DrawString(pill, pf, b, new RectangleF(r.X + Theme.S(27), r.Y, w, h), f);
            }
        }

        // ---- Install: welcome and options -------------------------------------------------------------------------

        Panel BuildWelcomePage()
        {
            var p = NewPage();
            bool existing = reinstall;
            string title = existing ? "Reinstall AutoTask" : "Install AutoTask";
            Ui.Text(p, title, 24, 14, 472, 34, 21f, Theme.White, true);
            string blurb = existing
                ? "AutoTask is already installed. Setup will reinstall it. Your settings are kept."
                : "Record and replay macros, auto click, and run AutoHotkey or Python scripts.";
            var b = Ui.Text(p, blurb, 24, 48, 472, 40, 13.5f);
            b.TextAlign = ContentAlignment.TopLeft;

            Ui.Text(p, "Install to", 24, 92, 300, 24, 13.5f, Theme.White, true);
            pathBox = Ui.Place(p, new PathBox(dir), 24, 118, 376, 38);
            var browse = Ui.Place(p, new UiButton("Browse", ButtonKind.Ghost), 408, 118, 88, 38);
            browse.Click += (s, e) => Browse();
            spaceLabel = Ui.Text(p, "No administrator rights needed.", 24, 158, 472, 24, 12.5f);

            var card = Ui.Place(p, new UiCard(), 24, 190, 472, 116);
            desktopToggle = Ui.Place(card, new UiToggle("Create a desktop shortcut"), 16, 6, 440, 34);
            startToggle = Ui.Place(card, new UiToggle("Add AutoTask to the Start menu"), 16, 41, 440, 34);
            assocToggle = Ui.Place(card, new UiToggle("Open .rec recordings with AutoTask"), 16, 76, 440, 34);
            desktopToggle.On = PreviousChoice("Desktop", true);
            startToggle.On = PreviousChoice("StartMenu", true);
            assocToggle.On = PreviousChoice("Associate", true);
            return p;
        }

        internal static bool PreviousChoice(string name, bool fallback)
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(SetupProgram.UninstallKey))
                {
                    object v = k == null ? null : k.GetValue(name);
                    return v is int ? (int)v != 0 : fallback;
                }
            }
            catch (Exception) { return fallback; }
        }

        void Browse()
        {
            using (var d = new FolderBrowserDialog { Description = "Choose where to install AutoTask", ShowNewFolderButton = true })
            {
                try { d.SelectedPath = Directory.Exists(pathBox.Value) ? pathBox.Value : Path.GetDirectoryName(pathBox.Value); } catch (Exception) { }
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string chosen = d.SelectedPath;
                // Picking a parent such as "D:\Apps" installs into "D:\Apps\AutoTask".
                if (!Path.GetFileName(chosen.TrimEnd('\\')).Equals("AutoTask", StringComparison.OrdinalIgnoreCase))
                    chosen = Path.Combine(chosen, "AutoTask");
                pathBox.Value = chosen;
            }
        }

        // ---- Uninstall: confirm -----------------------------------------------------------------------------------

        Panel BuildUninstallPage()
        {
            var p = NewPage();
            Ui.Text(p, "Uninstall AutoTask", 24, 14, 472, 34, 21f, Theme.White, true);
            var b = Ui.Text(p, "This removes AutoTask, its shortcuts and its file associations from this PC.", 24, 48, 472, 40, 13.5f);
            b.TextAlign = ContentAlignment.TopLeft;

            var card = Ui.Place(p, new UiCard(), 24, 96, 472, 72);
            Ui.Text(card, "Installed in", 16, 8, 300, 24, 12.5f);
            Ui.Text(card, dir, 16, 32, 440, 28, 13.5f, Theme.White, true);

            var c2 = Ui.Place(p, new UiCard(), 24, 180, 472, 50);
            settingsToggle = Ui.Place(c2, new UiToggle("Also delete my AutoTask settings and hotkeys"), 16, 8, 440, 34);
            var note = Ui.Text(p, "Recordings, scripts and macro programs you saved are never touched.", 24, 238, 472, 40, 12.5f);
            note.TextAlign = ContentAlignment.TopLeft;
            return p;
        }

        // ---- Progress and finish ----------------------------------------------------------------------------------

        Panel BuildProgressPage()
        {
            var p = NewPage();
            progressTitle = Ui.Text(p, uninstall ? "Removing AutoTask" : reinstall ? "Reinstalling AutoTask" : "Installing AutoTask", 24, 40, 472, 34, 21f, Theme.White, true);
            progressText = Ui.Text(p, "Starting", 24, 80, 472, 26, 13.5f);
            bar = Ui.Place(p, new UiProgress(), 24, 120, 472, 12);
            return p;
        }

        Panel BuildDonePage()
        {
            var p = NewPage();
            Ui.Place(p, new CheckBadge(), (W - 72) / 2, 18, 72, 72);
            doneTitle = Ui.Text(p, "", 24, 100, 472, 34, 21f, Theme.White, true);
            doneTitle.TextAlign = ContentAlignment.MiddleCenter;
            doneText = Ui.Text(p, "", 24, 136, 472, 44, 13.5f);
            doneText.TextAlign = ContentAlignment.TopCenter;
            if (!uninstall)
            {
                var card = Ui.Place(p, new UiCard(), 100, 196, 320, 50);
                launchToggle = Ui.Place(card, new UiToggle("Open AutoTask now"), 16, 8, 288, 34);
                launchToggle.On = true;
            }
            return p;
        }

        void Next()
        {
            if (working) return;
            if (page == 0) Start();
            else if (page == 2) Finish();
        }

        void Start()
        {
            string target = uninstall ? dir : pathBox.Value.Trim();
            if (!uninstall)
            {
                string error = ValidateTarget(target);
                if (error != null) { UiDialog.Ask(this, Text, error, "OK"); return; }
                target = Path.GetFullPath(target);
            }

            var running = Engine.RunningFrom(target);
            if (running.Count > 0)
            {
                foreach (var pr in running) pr.Dispose();
                int a = UiDialog.Ask(this, Text, "AutoTask is open. It needs to close before " + (uninstall ? "it can be removed." : "setup can continue."), "Close AutoTask", "Cancel");
                if (a != 0) return;
            }

            bool desktop = !uninstall && desktopToggle.On, startMenu = !uninstall && startToggle.On, assoc = !uninstall && assocToggle.On;
            bool removeSettings = uninstall && settingsToggle.On;

            working = true;
            ShowPage(1);
            backBtn.Visible = false;
            nextBtn.Enabled = false;
            ControlBox = false;

            Action<int, string> report = (pct, text) => Post(() => { bar.Value = pct; progressText.Text = text; });
            var t = new Thread(() =>
            {
                Exception failure = null;
                try
                {
                    if (uninstall) Engine.Uninstall(target, removeSettings, report);
                    else Engine.Install(target, desktop, startMenu, assoc, report);
                }
                catch (Exception ex) { failure = ex; }
                Post(() => Completed(target, failure));
            }) { IsBackground = true, Name = "AutoTask setup" };
            t.Start();
        }

        static string ValidateTarget(string target)
        {
            if (target.Length == 0) return "Choose a folder to install AutoTask in.";
            string full;
            try { full = Path.GetFullPath(target); }
            catch (Exception) { return "That folder path isn't valid."; }
            if (!Path.IsPathRooted(target) || full.Length <= 3) return "Choose a folder, not the root of a drive.";
            try
            {
                Directory.CreateDirectory(full);
                string probe = Path.Combine(full, ".autotask-write-test");
                File.WriteAllText(probe, "");
                File.Delete(probe);
            }
            catch (UnauthorizedAccessException) { return "Setup can't write to that folder. Choose one in your user folder, or run setup as administrator."; }
            catch (Exception ex) { return "Setup can't use that folder. " + ex.Message; }
            return null;
        }

        void Post(Action a)
        {
            if (!IsHandleCreated || IsDisposed) return;
            try { BeginInvoke(a); } catch (InvalidOperationException) { }
        }

        void Completed(string target, Exception failure)
        {
            working = false;
            ControlBox = true;
            nextBtn.Enabled = true;
            if (failure != null)
            {
                bar.Failed = true;
                progressTitle.Text = uninstall ? "Couldn't finish removing AutoTask" : reinstall ? "Couldn't reinstall AutoTask" : "Couldn't install AutoTask";
                progressText.Text = failure.Message;
                nextBtn.Text = "Close";
                page = 2; // Next() on page 2 closes.
                launchToggle = null;
                return;
            }
            installedTo = target;
            if (uninstall)
            {
                doneTitle.Text = "AutoTask has been removed";
                doneText.Text = "Thanks for using it. You can close this window.";
                nextBtn.Text = "Close";
            }
            else
            {
                doneTitle.Text = reinstall ? "AutoTask is reinstalled" : "AutoTask is ready";
                doneText.Text = "Find it in the Start menu" + (desktopToggle.On ? " or on your desktop" : "") + ". Uninstall it any time from Settings > Apps.";
                nextBtn.Text = "Finish";
            }
            ShowPage(2);
            ActiveControl = nextBtn;
        }

        string installedTo;

        void Finish()
        {
            if (!uninstall && launchToggle != null && launchToggle.On && installedTo != null)
            {
                try
                {
                    string exe = Path.Combine(installedTo, SetupProgram.AppExe);
                    Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = installedTo, UseShellExecute = true });
                }
                catch (Exception) { }
            }
            Close();
        }
    }

    // ---- Small themed controls used only by setup ----------------------------------------------------------------

    sealed class Divider : Control
    {
        public Divider() { BackColor = Theme.Card; }
    }

    sealed class UiProgress : Control
    {
        int value;
        bool failed;

        public UiProgress()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        public int Value { get { return value; } set { this.value = Math.Max(0, Math.Min(100, value)); Invalidate(); } }
        public bool Failed { get { return failed; } set { failed = value; Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(Parent != null ? Parent.BackColor : Theme.Navy);
            var r = new RectangleF(0, 0, Width - 1f, Height - 1f);
            using (var path = Theme.Rounded(r, r.Height / 2f))
            using (var b = new SolidBrush(Theme.Card))
                g.FillPath(b, path);
            if (value <= 0) return;
            var fill = new RectangleF(0, 0, Math.Max(r.Height, r.Width * value / 100f), r.Height);
            using (var path = Theme.Rounded(fill, r.Height / 2f))
            using (var b = new SolidBrush(failed ? ColorTranslator.FromHtml("#E5534B") : Theme.Green))
                g.FillPath(b, path);
        }
    }

    sealed class CheckBadge : Control
    {
        public CheckBadge()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(Parent != null ? Parent.BackColor : Theme.Navy);
            float s = Math.Min(Width, Height) - 2;
            using (var b = new SolidBrush(Theme.Green))
                g.FillEllipse(b, 1, 1, s, s);
            using (var pen = new Pen(Theme.Navy, s * 0.09f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawLines(pen, new[] { new PointF(s * 0.30f, s * 0.52f), new PointF(s * 0.45f, s * 0.66f), new PointF(s * 0.72f, s * 0.38f) });
        }
    }

    /// <summary>A text field drawn like AutoTask's number boxes.</summary>
    sealed class PathBox : UserControl
    {
        readonly TextBox box;

        public PathBox(string initial)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            box = new TextBox { BorderStyle = BorderStyle.None, BackColor = Theme.NavyDeep, ForeColor = Theme.White, Font = Theme.Ui(14f), Text = initial };
            box.GotFocus += (s, e) => Invalidate();
            box.LostFocus += (s, e) => Invalidate();
            Controls.Add(box);
        }

        public string Value { get { return box.Text; } set { box.Text = value; box.SelectionStart = box.TextLength; } }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int pad = Theme.S(11);
            box.SetBounds(pad, (Height - box.PreferredHeight) / 2, Width - pad * 2, box.PreferredHeight);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Theme.Prepare(g);
            g.Clear(Parent != null ? Parent.BackColor : Theme.Navy);
            var r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            using (var path = Theme.Rounded(r, Theme.S(8)))
            using (var fill = new SolidBrush(Theme.NavyDeep))
            using (var pen = new Pen(box.Focused ? Theme.Green : Theme.Line, Theme.S(1)))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }
        }
    }
}
