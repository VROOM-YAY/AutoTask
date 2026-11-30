using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace AutoTask
{
    sealed class MainForm : Form
    {
        public const string BaseTitle = "AutoTask";
        const int HkRecord = 0, HkPlay = 1, HkClick = 2, HkScript = 3;
        static readonly double[] SpeedPresets = { 0.5, 1, 2, 100 };
        static readonly string[] HotkeyLabels = { "Record", "Play", "Auto clicker", "Run script" };

        readonly Settings cfg = new Settings();
        readonly InputHook hook = new InputHook();
        readonly Player player = new Player();
        readonly Clicker clicker = new Clicker();
        readonly ScriptHost script = new ScriptHost();
        readonly System.Windows.Forms.Timer ticker = new System.Windows.Forms.Timer { Interval = 100 };
        readonly System.Windows.Forms.Timer detectDelay = new System.Windows.Forms.Timer { Interval = 500 };
        readonly Hotkey[] hotkeys = new Hotkey[4];
        readonly Image logo = Theme.LoadLogo();

        AhkInstall ahk;
        PythonInstall python;
        bool pythonSearched;
        Recording rec = new Recording();
        bool wasPlaying, wasClicking;
        string notice;
        DateTime noticeUntil;
        int pulse;

        // Header
        Control header;
        string pillText = "Ready";
        bool pillActive;
        UiTabs tabs;
        Panel[] pages;

        // Macro page
        Label timeLabel, macroInfo;
        UiButton recordBtn, playBtn;
        UiSegmented speedSeg, loopSeg;
        UiNumber speedBox, loopBox;

        // Clicker page
        UiNumber hours, minutes, seconds, millis, randomMs, repeatBox, xBox, yBox;
        UiSegmented buttonSeg, typeSeg, repeatSeg, positionSeg;
        UiButton clickBtn, pickBtn;
        Label clickInfo;

        // Scripts page
        TextBox editor, output;
        UiSegmented versionSeg;
        UiButton runBtn;
        Label detectLabel;
        string scriptPath;
        Encoding scriptEncoding = new UTF8Encoding(true);
        bool scriptDirty, loadingScript, runPending;
        Detection lastDetection;
        int detectToken;

        // Settings page
        UiButton[] hotkeyButtons;
        UiToggle topmostToggle;
        Label v1Label, v2Label, pyLabel;

        public MainForm(string[] args)
        {
            Text = BaseTitle;
            BackColor = Theme.Navy;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(Theme.S(480), Theme.S(616));
            AllowDrop = true;
            DoubleBuffered = true;
            KeyPreview = true;
            try { Icon = Icon.ExtractAssociatedIcon(Assembly.GetEntryAssembly().Location); } catch (ArgumentException) { }

            LoadHotkeys();
            ahk = AhkInstall.Locate(cfg.Get("v1Exe"), cfg.Get("v2Exe"));

            BuildHeader();
            pages = new Panel[] { BuildMacroPage(), BuildClickerPage(), BuildScriptsPage(), BuildSettingsPage() };
            tabs.Changed += (s, e) => ShowPage(tabs.Selected);
            ShowPage(0);
            LoadPreferences();

            DragEnter += OnDragEnter;
            DragDrop += OnDragDrop;
            ticker.Tick += (s, e) => OnTick();
            detectDelay.Tick += (s, e) => { detectDelay.Stop(); StartDetection(); };

            hook.HotkeyPressed = i => Post(() => OnHotkey(i));
            hook.StopPressed = () => Post(StopAll);
            script.OutputLine = line => Post(() => Log(line));
            script.Exited = code => Post(() => OnScriptExited(code));

            if (args.Length > 0 && File.Exists(args[0])) OpenFile(args[0]);
            FindPython();
        }

        void FindPython()
        {
            string over = cfg.Get("pyExe");
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var found = PythonInstall.Locate(over);
                Post(() =>
                {
                    python = found;
                    pythonSearched = true;
                    UpdateAhkLabels();
                    UpdateDetectLabel();
                });
            });
        }

        void Post(Action a)
        {
            if (!IsHandleCreated || IsDisposed) return;
            try { BeginInvoke(a); }
            catch (InvalidOperationException) { }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.DarkTitleBar(Handle);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            hook.Bindings = (Hotkey[])hotkeys.Clone();
            hook.Start();
            UpdateExclude();
            ticker.Start();
            UpdateAll();
        }

        protected override void OnMove(EventArgs e) { base.OnMove(e); UpdateExclude(); }

        void UpdateExclude()
        {
            var r = new ScreenRect(Bounds.Left, Bounds.Top, Bounds.Right, Bounds.Bottom);
            hook.Exclude = r;
            clicker.Exclude = r;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SavePreferences();
            player.Stop();
            clicker.Stop();
            if (hook.IsRecording) hook.EndRecording();
            script.Stop();
            for (int i = 0; i < 40 && (player.IsRunning || clicker.IsRunning); i++) Thread.Sleep(25);
            hook.Dispose();
            base.OnFormClosing(e);
        }

        void ShowPage(int index)
        {
            for (int i = 0; i < pages.Length; i++) pages[i].Visible = i == index;
        }

        // ---- Header --------------------------------------------------------------------------------------------------

        void BuildHeader()
        {
            header = new HeaderBar(this);
            Ui.Place(this, header, 0, 0, 480, 68);
            tabs = Ui.Place(this, new UiTabs("Macro", "Clicker", "Scripts", "Settings"), 20, 68, 440, 42);
        }

        sealed class HeaderBar : Control
        {
            readonly MainForm form;

            public HeaderBar(MainForm form)
            {
                this.form = form;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                Theme.Prepare(g);
                g.Clear(Theme.Navy);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(form.logo, Theme.S(18), Theme.S(13), Theme.S(44), Theme.S(44));
                using (var b = new SolidBrush(Theme.White))
                using (var f = new StringFormat { LineAlignment = StringAlignment.Center })
                    g.DrawString("AutoTask", Theme.Ui(23f, true), b, new RectangleF(Theme.S(70), 0, Theme.S(170), Height), f);

                Font pillFont = Theme.Ui(13f, true);
                float textW = g.MeasureString(form.pillText, pillFont).Width;
                float h = Theme.S(30), w = textW + Theme.S(36);
                var r = new RectangleF(Width - Theme.S(20) - w, (Height - h) / 2f, w, h);
                using (var path = Theme.Rounded(r, h / 2f))
                using (var b = new SolidBrush(Theme.Card))
                    g.FillPath(b, path);
                float dot = Theme.S(9);
                Color dotColor = form.pillActive ? (form.pulse < 5 ? Theme.Green : Theme.White) : Theme.GreenDeep;
                using (var b = new SolidBrush(dotColor))
                    g.FillEllipse(b, r.X + Theme.S(12), r.Y + (h - dot) / 2f, dot, dot);
                using (var b = new SolidBrush(Theme.White))
                using (var f = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                    g.DrawString(form.pillText, pillFont, b, new RectangleF(r.X + Theme.S(27), r.Y, w, h), f);
            }
        }

        Panel NewPage()
        {
            var p = new Panel { BackColor = Theme.Navy };
            Ui.Place(this, p, 20, 122, 440, 482);
            return p;
        }

        // ---- Macro page ----------------------------------------------------------------------------------------------

        Panel BuildMacroPage()
        {
            var p = NewPage();
            var card = Ui.Place(p, new UiCard(), 0, 0, 440, 104);
            timeLabel = Ui.Text(card, "00:00.0", 0, 12, 440, 52, 40f, Theme.White, true);
            timeLabel.TextAlign = ContentAlignment.MiddleCenter;
            macroInfo = Ui.Text(card, "", 12, 68, 416, 24, 13.5f);
            macroInfo.TextAlign = ContentAlignment.MiddleCenter;

            recordBtn = Ui.Place(p, new UiButton("Record", ButtonKind.Secondary) { Glyph = Glyph.Record, Font = Theme.Ui(16f, true) }, 0, 116, 214, 64);
            playBtn = Ui.Place(p, new UiButton("Play", ButtonKind.Primary) { Glyph = Glyph.Play, Font = Theme.Ui(16f, true) }, 226, 116, 214, 64);
            recordBtn.Click += (s, e) => ToggleRecord();
            playBtn.Click += (s, e) => TogglePlay();

            Ui.Text(p, "Speed", 0, 194, 200, 26, 13.5f, Theme.White, true);
            speedBox = Ui.Place(p, new UiNumber(0.1, 1000, 4, "x", true), 340, 192, 100, 30);
            speedSeg = Ui.Place(p, new UiSegmented("0.5x", "1x", "2x", "100x", "Custom"), 0, 226, 440, 38);
            speedSeg.Selected = 1;
            speedSeg.Changed += (s, e) => UpdateAll();

            Ui.Text(p, "Repeat", 0, 276, 200, 26, 13.5f, Theme.White, true);
            loopBox = Ui.Place(p, new UiNumber(1, 99999, 3, "times"), 320, 274, 120, 30);
            loopSeg = Ui.Place(p, new UiSegmented("Once", "Times", "Forever"), 0, 308, 440, 38);
            loopSeg.Changed += (s, e) => UpdateAll();

            string[] names = { "Open", "Save", "Make EXE", "Export" };
            EventHandler[] actions = { (s, e) => OpenMacro(), (s, e) => SaveMacro(), (s, e) => MakeExe(), (s, e) => ExportScript() };
            for (int i = 0; i < names.Length; i++)
            {
                var b = Ui.Place(p, new UiButton(names[i], ButtonKind.Ghost), i * 112, 364, 104, 42);
                b.Click += actions[i];
            }

            var hint = Ui.Text(p, "Pause or Scroll Lock stops playback at any time.", 0, 416, 440, 24, 13f);
            hint.TextAlign = ContentAlignment.MiddleCenter;
            return p;
        }

        double CurrentSpeed()
        {
            return speedSeg.Selected < SpeedPresets.Length ? SpeedPresets[speedSeg.Selected] : speedBox.Value;
        }

        int CurrentLoops()
        {
            switch (loopSeg.Selected)
            {
                case 1: return loopBox.IntValue;
                case 2: return 0;
                default: return 1;
            }
        }

        bool Busy { get { return hook.IsRecording || player.IsRunning || clicker.IsRunning; } }

        void ToggleRecord()
        {
            if (hook.IsRecording)
            {
                rec = new Recording { Events = Recording.Clean(hook.EndRecording()) };
                UpdateAll();
                return;
            }
            if (player.IsRunning || clicker.IsRunning) return;
            hook.BeginRecording();
            UpdateAll();
        }

        void TogglePlay()
        {
            if (hook.IsRecording) return;
            if (player.IsRunning)
            {
                player.Stop();
                return;
            }
            if (clicker.IsRunning) return;
            if (rec.IsEmpty)
            {
                Notify("Nothing recorded yet");
                return;
            }
            player.Start(rec.Events, CurrentSpeed(), CurrentLoops());
            hook.StopKeysActive = true;
            wasPlaying = true;
            UpdateAll();
        }

        void StopAll()
        {
            player.Stop();
            clicker.Stop();
        }

        void OpenMacro()
        {
            using (var d = new OpenFileDialog { Filter = "Recordings (*.rec)|*.rec|All files (*.*)|*.*", Title = "Open a recording" })
                if (d.ShowDialog(this) == DialogResult.OK) LoadMacro(d.FileName);
        }

        void LoadMacro(string path)
        {
            if (Busy) return;
            Recording loaded;
            try
            {
                if (!Recording.TryLoad(path, out loaded))
                {
                    UiDialog.Ask(this, BaseTitle, "This file doesn't look like an AutoTask or TinyTask recording.", "OK");
                    return;
                }
            }
            catch (IOException ex)
            {
                UiDialog.Ask(this, BaseTitle, "Couldn't open the file. " + ex.Message, "OK");
                return;
            }
            rec = loaded;
            tabs.Selected = 0;
            UpdateAll();
        }

        bool RequireRecording()
        {
            if (!rec.IsEmpty) return true;
            UiDialog.Ask(this, BaseTitle, "Record something first, or open a recording.", "OK");
            return false;
        }

        void SaveMacro()
        {
            if (!RequireRecording()) return;
            using (var d = new SaveFileDialog { Filter = "Recordings (*.rec)|*.rec", DefaultExt = "rec", FileName = rec.Name ?? "macro", Title = "Save recording" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try { rec.Save(d.FileName); Notify("Saved"); UpdateAll(); }
                catch (IOException ex) { UiDialog.Ask(this, BaseTitle, "Couldn't save the file. " + ex.Message, "OK"); }
                catch (UnauthorizedAccessException ex) { UiDialog.Ask(this, BaseTitle, "Couldn't save the file. " + ex.Message, "OK"); }
            }
        }

        void MakeExe()
        {
            if (!RequireRecording()) return;
            using (var d = new SaveFileDialog { Filter = "Programs (*.exe)|*.exe", DefaultExt = "exe", FileName = rec.Name ?? "macro", Title = "Make a standalone macro" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    EmbeddedMacro.Build(d.FileName, rec, CurrentSpeed(), CurrentLoops());
                    string loops = CurrentLoops() == 0 ? "forever" : CurrentLoops() + (CurrentLoops() == 1 ? " time" : " times");
                    UiDialog.Ask(this, BaseTitle, Path.GetFileName(d.FileName) + " is ready. It plays at " + CurrentSpeed().ToString("0.##", CultureInfo.InvariantCulture) + "x, " + loops + ", when opened.", "OK");
                }
                catch (IOException ex) { UiDialog.Ask(this, BaseTitle, "Couldn't create the program. " + ex.Message, "OK"); }
                catch (UnauthorizedAccessException ex) { UiDialog.Ask(this, BaseTitle, "Couldn't create the program. " + ex.Message, "OK"); }
            }
        }

        void ExportScript()
        {
            if (!RequireRecording()) return;
            int choice = UiDialog.Ask(this, "Export", "Turn this recording into a script you can edit. Which language?", "AHK v2", "AHK v1", "Python");
            if (choice < 0) return;
            if (choice == 2)
            {
                SetEditor(rec.ToPython(CurrentSpeed(), CurrentLoops()), null, new UTF8Encoding(false));
                versionSeg.Selected = PythonInstall.Major;
            }
            else
            {
                SetEditor(rec.ToAhk(choice == 0 ? 2 : 1, CurrentSpeed(), CurrentLoops()), null, new UTF8Encoding(true));
                versionSeg.Selected = 0;
            }
            tabs.Selected = 2;
        }

        // ---- Clicker page --------------------------------------------------------------------------------------------

        Panel BuildClickerPage()
        {
            var p = NewPage();
            var card = Ui.Place(p, new UiCard(), 0, 0, 440, 134);
            Ui.Text(card, "Click every", 16, 10, 200, 24, 13.5f, Theme.White, true);
            hours = Ui.Place(card, new UiNumber(0, 999, 0, "hrs"), 16, 40, 96, 36);
            minutes = Ui.Place(card, new UiNumber(0, 59, 0, "min"), 118, 40, 96, 36);
            seconds = Ui.Place(card, new UiNumber(0, 59, 0, "sec"), 220, 40, 96, 36);
            millis = Ui.Place(card, new UiNumber(0, 999, 100, "ms"), 322, 40, 102, 36);
            Ui.Text(card, "Add a random delay of up to", 16, 86, 260, 36, 13.5f, Theme.White);
            randomMs = Ui.Place(card, new UiNumber(0, 60000, 0, "ms"), 322, 86, 102, 36);

            Ui.Text(p, "Mouse button", 0, 144, 210, 26, 13.5f, Theme.White, true);
            buttonSeg = Ui.Place(p, new UiSegmented("Left", "Middle", "Right"), 0, 172, 214, 38);
            Ui.Text(p, "Click type", 226, 144, 210, 26, 13.5f, Theme.White, true);
            typeSeg = Ui.Place(p, new UiSegmented("Single", "Double", "Triple"), 226, 172, 214, 38);

            Ui.Text(p, "Repeat", 0, 218, 210, 26, 13.5f, Theme.White, true);
            repeatSeg = Ui.Place(p, new UiSegmented("Until stopped", "Count"), 0, 246, 214, 38);
            repeatBox = Ui.Place(p, new UiNumber(1, 9999999, 100, "clicks"), 226, 246, 214, 38);
            repeatSeg.Changed += (s, e) => UpdateAll();

            Ui.Text(p, "Click at", 0, 292, 210, 26, 13.5f, Theme.White, true);
            positionSeg = Ui.Place(p, new UiSegmented("Cursor", "Fixed spot"), 0, 320, 214, 38);
            xBox = Ui.Place(p, new UiNumber(-32000, 32000, 0, "x"), 226, 320, 74, 38);
            yBox = Ui.Place(p, new UiNumber(-32000, 32000, 0, "y"), 306, 320, 74, 38);
            pickBtn = Ui.Place(p, new UiButton("Pick", ButtonKind.Ghost), 386, 320, 54, 38);
            positionSeg.Changed += (s, e) => UpdateAll();
            pickBtn.Click += (s, e) => StartPick();

            clickBtn = Ui.Place(p, new UiButton("Start clicking", ButtonKind.Primary) { Glyph = Glyph.Play, Font = Theme.Ui(16f, true) }, 0, 372, 440, 64);
            clickBtn.Click += (s, e) => ToggleClicker();
            clickInfo = Ui.Text(p, "", 0, 442, 440, 24, 13f);
            clickInfo.TextAlign = ContentAlignment.MiddleCenter;
            return p;
        }

        void StartPick()
        {
            pickBtn.Text = "...";
            Notify("Click anywhere to pick");
            hook.PickNextClick((x, y) => Post(() =>
            {
                xBox.IntValue = x;
                yBox.IntValue = y;
                pickBtn.Text = "Pick";
                positionSeg.Selected = 1;
                Notify("Picked " + x + ", " + y);
            }));
        }

        void ToggleClicker()
        {
            if (clicker.IsRunning) { clicker.Stop(); return; }
            if (hook.IsRecording || player.IsRunning) return;
            long interval = hours.IntValue * 3600000L + minutes.IntValue * 60000L + seconds.IntValue * 1000L + millis.IntValue;
            if (interval < 1)
            {
                clickInfo.Text = "Set an interval of at least 1 ms.";
                return;
            }
            clicker.Start(new ClickSettings
            {
                IntervalMs = interval,
                RandomMs = randomMs.IntValue,
                Button = buttonSeg.Selected,
                ClickCount = typeSeg.Selected + 1,
                Repeat = repeatSeg.Selected == 1 ? repeatBox.IntValue : 0,
                Fixed = positionSeg.Selected == 1,
                X = xBox.IntValue,
                Y = yBox.IntValue
            });
            hook.StopKeysActive = true;
            wasClicking = true;
            UpdateAll();
        }

        // ---- Scripts page --------------------------------------------------------------------------------------------

        Panel BuildScriptsPage()
        {
            var p = NewPage();
            string[] names = { "New", "Open", "Save" };
            EventHandler[] actions = { (s, e) => NewScript(), (s, e) => OpenScript(), (s, e) => SaveScript(false) };
            for (int i = 0; i < names.Length; i++)
            {
                var b = Ui.Place(p, new UiButton(names[i], ButtonKind.Ghost), i * 68, 0, 62, 38);
                b.Click += actions[i];
            }
            versionSeg = Ui.Place(p, new UiSegmented("Auto", "v1", "v2", "Python"), 204, 0, 236, 38);
            versionSeg.Changed += (s, e) => { UpdateDetectLabel(); SavePreferences(); };

            var frame = Ui.Place(p, new UiCard(), 0, 46, 440, 246);
            editor = new TextBox
            {
                Multiline = true,
                AcceptsTab = true,
                AcceptsReturn = true,
                WordWrap = false,
                ScrollBars = ScrollBars.Both,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Card,
                ForeColor = Theme.White,
                Font = Theme.Mono(14f),
                MaxLength = 0,
                AllowDrop = true
            };
            Ui.Place(frame, editor, 10, 8, 420, 230);
            editor.TextChanged += (s, e) =>
            {
                if (!loadingScript) scriptDirty = true;
                UpdateScriptTitle();
                detectDelay.Stop();
                detectDelay.Start();
            };
            editor.DragEnter += OnDragEnter;
            editor.DragDrop += OnDragDrop;
            editor.HandleCreated += (s, e) => Native.SetWindowTheme(editor.Handle, "DarkMode_Explorer", null);

            detectLabel = Ui.Text(p, "", 0, 296, 440, 26, 13f);

            runBtn = Ui.Place(p, new UiButton("Run script", ButtonKind.Primary) { Glyph = Glyph.Play, Font = Theme.Ui(15f, true) }, 0, 326, 440, 52);
            runBtn.Click += (s, e) => ToggleScript();

            var outFrame = Ui.Place(p, new UiCard(), 0, 386, 440, 92);
            output = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Card,
                ForeColor = Theme.Muted,
                Font = Theme.Mono(12.5f),
                TabStop = false
            };
            Ui.Place(outFrame, output, 10, 8, 420, 76);
            output.HandleCreated += (s, e) => Native.SetWindowTheme(output.Handle, "DarkMode_Explorer", null);
            return p;
        }

        void SetEditor(string text, string path, Encoding encoding)
        {
            loadingScript = true;
            editor.Text = text;
            loadingScript = false;
            scriptPath = path;
            scriptEncoding = encoding;
            scriptDirty = path == null && text.Length > 0;
            UpdateScriptTitle();
            StartDetection();
        }

        void NewScript()
        {
            if (!ConfirmDiscard()) return;
            SetEditor("", null, new UTF8Encoding(true));
            versionSeg.Selected = 0;
        }

        bool ConfirmDiscard()
        {
            if (!scriptDirty || editor.TextLength == 0) return true;
            int a = UiDialog.Ask(this, BaseTitle, "Discard the changes to this script?", "Discard", "Keep editing");
            return a == 0;
        }

        void OpenScript()
        {
            if (!ConfirmDiscard()) return;
            using (var d = new OpenFileDialog { Filter = "Scripts (*.ahk;*.ahk1;*.ahk2;*.py;*.pyw)|*.ahk;*.ahk1;*.ahk2;*.py;*.pyw|AutoHotkey scripts (*.ahk;*.ahk1;*.ahk2)|*.ahk;*.ahk1;*.ahk2|Python scripts (*.py;*.pyw)|*.py;*.pyw|All files (*.*)|*.*", Title = "Open a script" })
                if (d.ShowDialog(this) == DialogResult.OK) LoadScript(d.FileName);
        }

        static string ReadScript(string path, out Encoding encoding)
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                encoding = new UTF8Encoding(true);
                return encoding.GetString(bytes, 3, bytes.Length - 3);
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                encoding = new UnicodeEncoding(false, true);
                return encoding.GetString(bytes, 2, bytes.Length - 2);
            }
            try
            {
                encoding = new UTF8Encoding(false, true);
                return encoding.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                encoding = Encoding.Default; // Older v1 scripts are often saved as ANSI.
                return encoding.GetString(bytes);
            }
        }

        void LoadScript(string path)
        {
            try
            {
                Encoding enc;
                string text = ReadScript(path, out enc);
                SetEditor(text, path, enc);
                tabs.Selected = 2;
            }
            catch (IOException ex) { UiDialog.Ask(this, BaseTitle, "Couldn't open the script. " + ex.Message, "OK"); }
            catch (UnauthorizedAccessException ex) { UiDialog.Ask(this, BaseTitle, "Couldn't open the script. " + ex.Message, "OK"); }
        }

        bool SaveScript(bool silent)
        {
            string path = scriptPath;
            if (path == null)
            {
                if (silent) return false;
                bool py = IsPythonScript();
                using (var d = new SaveFileDialog
                {
                    Filter = py ? "Python scripts (*.py)|*.py|AutoHotkey scripts (*.ahk)|*.ahk" : "AutoHotkey scripts (*.ahk)|*.ahk|Python scripts (*.py)|*.py",
                    DefaultExt = py ? "py" : "ahk",
                    FileName = "script",
                    Title = "Save script"
                })
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return false;
                    path = d.FileName;
                }
            }
            try
            {
                File.WriteAllText(path, editor.Text, scriptEncoding);
                scriptPath = path;
                scriptDirty = false;
                UpdateScriptTitle();
                if (IsPythonScript() && PythonInstall.PlaceModuleNextTo(path, editor.Text))
                    Log("Copied autotask.py next to the script so it also runs on its own.");
                return true;
            }
            catch (IOException ex) { UiDialog.Ask(this, BaseTitle, "Couldn't save the script. " + ex.Message, "OK"); }
            catch (UnauthorizedAccessException ex) { UiDialog.Ask(this, BaseTitle, "Couldn't save the script. " + ex.Message, "OK"); }
            return false;
        }

        void UpdateScriptTitle()
        {
            UpdateDetectLabel();
        }

        void StartDetection()
        {
            int token = ++detectToken;
            string code = editor.Text;
            if (code.Trim().Length == 0)
            {
                lastDetection = null;
                UpdateDetectLabel();
                return;
            }
            var install = ahk;
            string path = scriptPath;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var d = DetectLanguage(install, code, path);
                Post(() =>
                {
                    if (token != detectToken) return;
                    lastDetection = d;
                    UpdateDetectLabel();
                });
            });
        }

        static Detection DetectLanguage(AhkInstall install, string code, string path)
        {
            if (PythonInstall.LooksLikePython(code, path))
                return new Detection { Major = PythonInstall.Major, Reason = path != null && path.EndsWith(".py", StringComparison.OrdinalIgnoreCase) ? "file type" : "syntax" };
            return install.Detect(code);
        }

        bool IsPythonScript()
        {
            if (versionSeg.Selected == PythonInstall.Major) return true;
            if (versionSeg.Selected != 0) return false;
            if (scriptPath != null)
            {
                string ext = Path.GetExtension(scriptPath).ToLowerInvariant();
                if (ext == ".py" || ext == ".pyw") return true;
                if (ext.StartsWith(".ahk")) return false;
            }
            return lastDetection != null && lastDetection.Major == PythonInstall.Major;
        }

        string PythonStatus()
        {
            if (python != null) return "Runs with Python " + python.Version;
            return pythonSearched ? "Python isn't installed. Install it, or locate it in Settings." : "Looking for Python";
        }

        void UpdateDetectLabel()
        {
            if (detectLabel == null) return;
            string prefix = scriptPath != null ? Path.GetFileName(scriptPath) + (scriptDirty ? "*" : "") + "  ·  " : "";
            string text;
            if (editor.TextLength == 0 && scriptPath == null)
                text = "Paste or open a script. AutoHotkey v1, v2 and Python all work.";
            else if (versionSeg.Selected == PythonInstall.Major)
                text = PythonStatus();
            else if (versionSeg.Selected != 0)
            {
                int m = versionSeg.Selected;
                text = ahk.ForMajor(m) != null ? "Runs with AutoHotkey v" + ahk.ForMajor(m).Version : "AutoHotkey v" + m + " isn't installed. Locate it in Settings.";
            }
            else if (lastDetection == null)
                text = "Checking the version";
            else if (lastDetection.Major == 0)
                text = "Version unclear. AutoTask will ask when you run it.";
            else if (lastDetection.Major == PythonInstall.Major)
                text = "Detected Python from " + lastDetection.Reason + (python != null ? ", " + python.Version : pythonSearched ? ", not installed" : "");
            else
                text = "Detected AutoHotkey v" + lastDetection.Major + " from " + lastDetection.Reason;
            detectLabel.Text = prefix + text;
        }

        void ToggleScript()
        {
            if (script.IsRunning)
            {
                script.Stop();
                Log("Stopped.");
                UpdateAll();
                return;
            }
            if (runPending) return;
            string code = editor.Text;
            if (code.Trim().Length == 0)
            {
                Log("There is no script to run yet.");
                return;
            }
            string path;
            try
            {
                if (scriptPath != null)
                {
                    if (scriptDirty && !SaveScript(true)) return;
                    path = scriptPath;
                }
                else
                {
                    string dir = Path.Combine(Path.GetTempPath(), "AutoTask");
                    Directory.CreateDirectory(dir);
                    path = Path.Combine(dir, "untitled.ahk");
                    File.WriteAllText(path, code, new UTF8Encoding(true));
                }
            }
            catch (IOException ex) { Log("Couldn't prepare the script: " + ex.Message); return; }

            int mode = versionSeg.Selected;
            if (mode != 0)
            {
                Launch(mode, false, path);
                return;
            }
            runPending = true;
            var install = ahk;
            string known = scriptPath;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var d = DetectLanguage(install, code, known);
                Post(() =>
                {
                    runPending = false;
                    lastDetection = d;
                    UpdateDetectLabel();
                    int major = d.Major;
                    if (major == 0) major = AskVersion(d);
                    if (major != 0) Launch(major, d.Want32, path);
                });
            });
        }

        int AskVersion(Detection d)
        {
            string hint = d.Likely != 0 ? " It looks closest to AutoHotkey v" + d.Likely + "." : "";
            string[] order = d.Likely == 1 ? new[] { "AHK v1", "AHK v2", "Python" } : new[] { "AHK v2", "AHK v1", "Python" };
            int a = UiDialog.Ask(this, "Which language?", "AutoTask couldn't tell which language this script is written in." + hint, order);
            if (a < 0) return 0;
            return order[a] == "Python" ? PythonInstall.Major : order[a] == "AHK v1" ? 1 : 2;
        }

        void Launch(int major, bool want32, string path)
        {
            if (major == PythonInstall.Major)
            {
                LaunchPython(path);
                return;
            }
            var exe = ahk.ForMajor(major);
            if (exe == null)
            {
                Log("AutoHotkey v" + major + " isn't installed. Install it, or locate it in Settings.");
                return;
            }
            try
            {
                output.Clear();
                Log("Running with AutoHotkey v" + exe.Version);
                script.Start(exe.Best(want32), exe.Version, path);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                Log("Couldn't start AutoHotkey: " + ex.Message);
            }
            UpdateAll();
        }

        void LaunchPython(string path)
        {
            if (python == null)
            {
                Log(pythonSearched ? "Python 3 isn't installed. Install it from python.org, or locate python.exe in Settings." : "Still looking for Python. Try again in a moment.");
                return;
            }
            try
            {
                // Untitled scripts were written as untitled.ahk; give Python a .py file instead.
                if (scriptPath == null)
                {
                    string py = Path.ChangeExtension(path, ".py");
                    File.WriteAllText(py, editor.Text, new UTF8Encoding(false));
                    path = py;
                }
                string moduleDir = PythonInstall.PrepareModuleDir();
                output.Clear();
                Log("Running with Python " + python.Version);
                script.StartPython(python, path, moduleDir);
            }
            catch (IOException ex) { Log("Couldn't prepare the script: " + ex.Message); }
            catch (System.ComponentModel.Win32Exception ex) { Log("Couldn't start Python: " + ex.Message); }
            UpdateAll();
        }

        void OnScriptExited(int code)
        {
            Log(code == 0 ? "Finished." : "Exited with code " + code + ".");
            UpdateAll();
        }

        void Log(string line)
        {
            if (output.TextLength > 20000) output.Text = output.Text.Substring(output.TextLength - 10000);
            output.AppendText(line + "\r\n");
        }

        // ---- Settings page -------------------------------------------------------------------------------------------

        Panel BuildSettingsPage()
        {
            var p = NewPage();
            var card = Ui.Place(p, new UiCard(), 0, 0, 440, 208);
            Ui.Text(card, "Hotkeys", 16, 10, 300, 26, 14f, Theme.White, true);
            hotkeyButtons = new UiButton[4];
            for (int i = 0; i < 4; i++)
            {
                int index = i;
                int y = 40 + i * 40;
                Ui.Text(card, HotkeyLabels[i], 16, y, 200, 36, 13.5f, Theme.White);
                hotkeyButtons[i] = Ui.Place(card, new UiButton(KeyNames.Of(hotkeys[i]), ButtonKind.Ghost) { Font = Theme.Mono(13f) }, 244, y, 180, 36);
                hotkeyButtons[i].Click += (s, e) => BeginRebind(index);
            }

            var note = Ui.Text(p, "Click a hotkey, then press the new key. Pause and Scroll Lock always stop playback and clicking.", 0, 214, 440, 42, 13f);
            note.TextAlign = ContentAlignment.TopLeft;

            topmostToggle = Ui.Place(p, new UiToggle("Keep AutoTask on top of other windows"), 0, 262, 440, 36);
            topmostToggle.Changed += (s, e) => TopMost = topmostToggle.On;

            var ahkCard = Ui.Place(p, new UiCard(), 0, 306, 440, 172);
            Ui.Text(ahkCard, "Script engines", 16, 8, 300, 26, 14f, Theme.White, true);
            v1Label = Ui.Text(ahkCard, "", 16, 38, 310, 36, 13.5f, Theme.White);
            v2Label = Ui.Text(ahkCard, "", 16, 80, 310, 36, 13.5f, Theme.White);
            pyLabel = Ui.Text(ahkCard, "", 16, 122, 310, 36, 13.5f, Theme.White);
            var locate1 = Ui.Place(ahkCard, new UiButton("Locate", ButtonKind.Ghost), 336, 38, 88, 36);
            var locate2 = Ui.Place(ahkCard, new UiButton("Locate", ButtonKind.Ghost), 336, 80, 88, 36);
            var locate3 = Ui.Place(ahkCard, new UiButton("Locate", ButtonKind.Ghost), 336, 122, 88, 36);
            locate1.Click += (s, e) => LocateAhk(1);
            locate2.Click += (s, e) => LocateAhk(2);
            locate3.Click += (s, e) => LocatePython();
            return p;
        }

        void UpdateAhkLabels()
        {
            v1Label.Text = ahk.V1 != null ? "AutoHotkey v1  ·  " + ahk.V1.Version : "AutoHotkey v1  ·  not found";
            v2Label.Text = ahk.V2 != null ? "AutoHotkey v2  ·  " + ahk.V2.Version : "AutoHotkey v2  ·  not found";
            pyLabel.Text = python != null ? "Python  ·  " + python.Version : pythonSearched ? "Python  ·  not found" : "Python  ·  searching";
        }

        void LocatePython()
        {
            using (var d = new OpenFileDialog { Filter = "Python (python.exe;py.exe)|python.exe;py.exe|Programs (*.exe)|*.exe", Title = "Locate Python 3" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                cfg.Set("pyExe", d.FileName);
                cfg.Save();
                pythonSearched = false;
                python = null;
                UpdateAhkLabels();
                FindPython();
            }
        }

        void LocateAhk(int major)
        {
            using (var d = new OpenFileDialog { Filter = "AutoHotkey (*.exe)|*.exe", Title = "Locate AutoHotkey v" + major })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                cfg.Set(major == 1 ? "v1Exe" : "v2Exe", d.FileName);
                cfg.Save();
                ahk = AhkInstall.Locate(cfg.Get("v1Exe"), cfg.Get("v2Exe"));
                UpdateAhkLabels();
                UpdateDetectLabel();
            }
        }

        void BeginRebind(int index)
        {
            hotkeyButtons[index].Text = "Press a key";
            hook.CaptureNextKey((vk, mods) => Post(() => FinishRebind(index, vk, mods)));
        }

        void FinishRebind(int index, int vk, int mods)
        {
            hotkeyButtons[index].Text = KeyNames.Of(hotkeys[index]);
            if (vk == 0x1B) return; // Esc cancels.
            if (vk == 0x13 || vk == 0x91)
            {
                UiDialog.Ask(this, BaseTitle, "Pause and Scroll Lock are reserved for stopping. Choose another key.", "OK");
                return;
            }
            var candidate = new Hotkey(vk, mods);
            for (int i = 0; i < hotkeys.Length; i++)
            {
                if (i != index && hotkeys[i].Vk == vk && hotkeys[i].Mods == mods)
                {
                    UiDialog.Ask(this, "Hotkey conflict", KeyNames.Of(candidate) + " is already used for " + HotkeyLabels[i] + ".", "OK");
                    return;
                }
            }
            hotkeys[index] = candidate;
            hook.Bindings = (Hotkey[])hotkeys.Clone();
            hotkeyButtons[index].Text = KeyNames.Of(candidate);
            SavePreferences();
            UpdateAll();
        }

        void OnHotkey(int index)
        {
            switch (index)
            {
                case HkRecord: ToggleRecord(); break;
                case HkPlay: TogglePlay(); break;
                case HkClick: ToggleClicker(); break;
                case HkScript: ToggleScript(); break;
            }
        }

        // ---- Preferences ---------------------------------------------------------------------------------------------

        void LoadHotkeys()
        {
            // F8 and F12 match the TinyTask setup on this PC. F6 is OP Auto Clicker's usual key.
            int[] defaults = { 0x77, 0x7B, 0x75, 0x79 };
            for (int i = 0; i < 4; i++)
                hotkeys[i] = new Hotkey((int)cfg.Num("hk" + i, defaults[i]), (int)cfg.Num("hkm" + i, 0));
        }

        void LoadPreferences()
        {
            speedSeg.Selected = (int)cfg.Num("speedIdx", 1);
            speedBox.Value = cfg.Num("speedCustom", 4);
            loopSeg.Selected = (int)cfg.Num("loopMode", 0);
            loopBox.Value = cfg.Num("loops", 3);
            hours.Value = cfg.Num("hours", 0);
            minutes.Value = cfg.Num("minutes", 0);
            seconds.Value = cfg.Num("seconds", 0);
            millis.Value = cfg.Num("millis", 100);
            randomMs.Value = cfg.Num("randomMs", 0);
            buttonSeg.Selected = (int)cfg.Num("button", 0);
            typeSeg.Selected = (int)cfg.Num("clickType", 0);
            repeatSeg.Selected = (int)cfg.Num("repeatMode", 0);
            repeatBox.Value = cfg.Num("repeat", 100);
            positionSeg.Selected = (int)cfg.Num("posMode", 0);
            xBox.Value = cfg.Num("x", 0);
            yBox.Value = cfg.Num("y", 0);
            versionSeg.Selected = (int)cfg.Num("scriptMode", 0);
            topmostToggle.On = cfg.Num("topmost", 1) != 0;
            TopMost = topmostToggle.On;
            UpdateAhkLabels();
            UpdateDetectLabel();
        }

        void SavePreferences()
        {
            if (topmostToggle == null || versionSeg == null) return;
            for (int i = 0; i < 4; i++) { cfg.Set("hk" + i, hotkeys[i].Vk); cfg.Set("hkm" + i, hotkeys[i].Mods); }
            cfg.Set("speedIdx", speedSeg.Selected);
            cfg.Set("speedCustom", speedBox.Value);
            cfg.Set("loopMode", loopSeg.Selected);
            cfg.Set("loops", loopBox.Value);
            cfg.Set("hours", hours.Value);
            cfg.Set("minutes", minutes.Value);
            cfg.Set("seconds", seconds.Value);
            cfg.Set("millis", millis.Value);
            cfg.Set("randomMs", randomMs.Value);
            cfg.Set("button", buttonSeg.Selected);
            cfg.Set("clickType", typeSeg.Selected);
            cfg.Set("repeatMode", repeatSeg.Selected);
            cfg.Set("repeat", repeatBox.Value);
            cfg.Set("posMode", positionSeg.Selected);
            cfg.Set("x", xBox.Value);
            cfg.Set("y", yBox.Value);
            cfg.Set("scriptMode", versionSeg.Selected);
            cfg.Set("topmost", topmostToggle.On ? 1 : 0);
            cfg.Save();
        }

        // ---- Drag and drop -------------------------------------------------------------------------------------------

        void OnDragEnter(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy;
        }

        void OnDragDrop(object sender, DragEventArgs e)
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null && files.Length > 0) OpenFile(files[0]);
        }

        void OpenFile(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".ahk" || ext == ".ahk1" || ext == ".ahk2" || ext == ".py" || ext == ".pyw")
            {
                if (ConfirmDiscard()) LoadScript(path);
            }
            else LoadMacro(path);
        }

        // ---- Live status ---------------------------------------------------------------------------------------------

        void Notify(string text)
        {
            notice = text;
            noticeUntil = DateTime.UtcNow.AddSeconds(2.5);
            UpdateAll();
        }

        static string FormatTime(long ms)
        {
            if (ms < 0) ms = 0;
            long minutes = ms / 60000;
            return minutes.ToString("00") + ":" + ((ms % 60000) / 1000).ToString("00") + "." + ((ms % 1000) / 100);
        }

        void OnTick()
        {
            pulse = (pulse + 1) % 10;
            if (wasPlaying && !player.IsRunning)
            {
                wasPlaying = false;
                hook.StopKeysActive = clicker.IsRunning;
            }
            if (wasClicking && !clicker.IsRunning)
            {
                wasClicking = false;
                hook.StopKeysActive = player.IsRunning;
            }
            UpdateAll();
        }

        void SetPill(string text, bool active)
        {
            bool changed = text != pillText || active != pillActive;
            pillText = text;
            pillActive = active;
            if (changed || active) header.Invalidate();
        }

        void UpdateAll()
        {
            bool recording = hook.IsRecording;
            bool playing = player.IsRunning;
            bool clicking = clicker.IsRunning;
            bool scripting = script.IsRunning;

            string pill = "Ready";
            bool active = true;
            string windowTitle = BaseTitle;
            if (recording)
            {
                string t = FormatTime(hook.RecordingElapsedMs).Substring(0, 5);
                pill = "Recording " + t;
                windowTitle = "REC " + t + " - " + BaseTitle;
            }
            else if (playing)
            {
                string loops = player.LoopCount == 0 ? player.Loop.ToString() : player.Loop + "/" + player.LoopCount;
                pill = "Playing " + loops;
                windowTitle = "Playing " + loops + " - " + BaseTitle;
            }
            else if (clicking)
            {
                pill = "Clicking " + clicker.Clicks.ToString("N0");
                windowTitle = pill + " - " + BaseTitle;
            }
            else if (scripting)
            {
                pill = "Script running";
            }
            else
            {
                active = false;
                if (notice != null && DateTime.UtcNow < noticeUntil) pill = notice;
                else notice = null;
            }
            SetPill(pill, active);
            if (Text != windowTitle) Text = windowTitle;

            // Macro page
            recordBtn.Text = recording ? "Stop" : "Record";
            recordBtn.Glyph = recording ? Glyph.Stop : Glyph.Record;
            recordBtn.Chip = KeyNames.Of(hotkeys[HkRecord]);
            recordBtn.Enabled = !playing && !clicking;
            playBtn.Text = playing ? "Stop" : "Play";
            playBtn.Glyph = playing ? Glyph.Stop : Glyph.Play;
            playBtn.Chip = KeyNames.Of(hotkeys[HkPlay]);
            playBtn.Enabled = !recording && !clicking;
            speedBox.Visible = speedSeg.Selected == SpeedPresets.Length;
            loopBox.Visible = loopSeg.Selected == 1;

            if (recording)
            {
                SetLabel(timeLabel, FormatTime(hook.RecordingElapsedMs));
                SetLabel(macroInfo, hook.CapturedCount.ToString("N0") + " events captured");
            }
            else if (playing)
            {
                SetLabel(timeLabel, FormatTime(player.PositionMs));
                SetLabel(macroInfo, "Event " + player.Index.ToString("N0") + " of " + player.Total.ToString("N0"));
            }
            else
            {
                SetLabel(timeLabel, FormatTime(rec.DurationMs));
                SetLabel(macroInfo, rec.IsEmpty ? "Press Record, do your task, then press Stop" : (rec.Name != null ? rec.Name + "  ·  " : "") + rec.Events.Count.ToString("N0") + " events");
            }

            // Clicker page
            clickBtn.Text = clicking ? "Stop clicking" : "Start clicking";
            clickBtn.Glyph = clicking ? Glyph.Stop : Glyph.Play;
            clickBtn.Chip = KeyNames.Of(hotkeys[HkClick]);
            clickBtn.Enabled = !recording && !playing;
            repeatBox.Visible = repeatSeg.Selected == 1;
            bool isFixed = positionSeg.Selected == 1;
            xBox.Enabled = yBox.Enabled = isFixed;
            if (clicking) SetLabel(clickInfo, clicker.Clicks.ToString("N0") + " clicks. Never clicks on AutoTask itself.");
            else if (clickInfo.Text.Length == 0 || clickInfo.Text.EndsWith("itself.")) SetLabel(clickInfo, "AutoTask never clicks on its own window.");

            // Scripts page
            runBtn.Text = scripting ? "Stop script" : "Run script";
            runBtn.Glyph = scripting ? Glyph.Stop : Glyph.Play;
            runBtn.Chip = KeyNames.Of(hotkeys[HkScript]);
        }

        static void SetLabel(Label l, string text)
        {
            if (l.Text != text) l.Text = text;
        }
    }
}
