using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace AutoTask
{
    // Exercises the real engines with real Windows input against a small target window.
    sealed class Target : Form
    {
        public int L, R, M, X1, Wheel, KeyA, KeyF8, MouseUps;
        public Target()
        {
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(160, 160, 460, 340);
            TopMost = true;
            Text = "AutoTask engine test: please do not touch the mouse";
            KeyPreview = true;
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) L++;
            else if (e.Button == MouseButtons.Right) R++;
            else if (e.Button == MouseButtons.Middle) M++;
            else if (e.Button == MouseButtons.XButton1) X1++;
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e) { MouseUps++; base.OnMouseUp(e); }
        protected override void OnMouseWheel(MouseEventArgs e) { Wheel += e.Delta; base.OnMouseWheel(e); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.A) KeyA++;
            if (e.KeyCode == Keys.F8) KeyF8++;
            base.OnKeyDown(e);
        }
        public void Reset() { Invoke((Action)(() => { L = R = M = X1 = Wheel = KeyA = KeyF8 = MouseUps = 0; })); }
    }

    static class EngineTest
    {
        static int failures;
        static Target target;
        static readonly StringBuilder log = new StringBuilder();

        static void Out(string s) { Console.WriteLine(s); log.AppendLine(s); }

        static void Check(string name, bool ok, string detail = "")
        {
            if (!ok) failures++;
            Out((ok ? "PASS  " : "FAIL  ") + name + (detail.Length > 0 ? "  [" + detail + "]" : ""));
        }

        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

        static void RawMove(int x, int y)
        {
            var i = Inject.MoveTo(x, y, 0, 0); i.U.mi.dwExtraInfo = IntPtr.Zero; Inject.Send(i);
        }
        static void RawMouse(uint flags, uint data = 0)
        {
            var i = Inject.Mouse(flags, 0, 0, data); i.U.mi.dwExtraInfo = IntPtr.Zero; Inject.Send(i);
        }
        static void RawKey(int vk, bool up)
        {
            var i = Inject.Key(vk, (int)Native.MapVirtualKey((uint)vk, 0), up, false); i.U.ki.dwExtraInfo = IntPtr.Zero; Inject.Send(i);
        }

        static bool WaitFor(Func<bool> f, int ms)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms) { if (f()) return true; Thread.Sleep(5); }
            return f();
        }

        [STAThread]
        static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            target = new Target();
            string resultPath = args.Length > 0 ? args[0] : "engine-test.txt";
            var worker = new Thread(() =>
            {
                Native.POINT home; Native.GetCursorPos(out home);
                try { WaitFor(() => target.IsHandleCreated, 3000); Thread.Sleep(400); Run(); }
                catch (Exception ex) { Check("no unexpected exception", false, ex.ToString()); }
                Inject.Send(Inject.MoveTo(home.X, home.Y, 0, 0));
                Out(failures == 0 ? "ALL PASSED" : failures + " FAILED");
                File.WriteAllText(resultPath, log.ToString());
                target.BeginInvoke((Action)(() => target.Close()));
            }) { IsBackground = true };
            target.Shown += (s, e) => worker.Start();
            Application.Run(target);
            return failures == 0 ? 0 : 1;
        }

        static void Run()
        {
            TestFormat();
            TestDetection();
            TestExactPixels();

            var hook = new InputHook { AcceptInjected = true };
            hook.Start();
            try
            {
                var rec = TestRecordAndPlay(hook);
                TestTiming();
                TestStopReleases(hook);
                TestHotkeysAndStopKeys(hook);
                TestPick(hook);
                TestClicker();
                TestExcludedClicks(hook);
                TestAhkRun(rec);
                TestMakeExe(rec);
            }
            finally { hook.Dispose(); }
        }

        static void TestFormat()
        {
            // Hand-written record in TinyTask's layout: real window handle in the last field, GetTickCount times.
            var ms = new MemoryStream(); var w = new BinaryWriter(ms);
            Action<int, int, int, uint, int> put = (m, a, b, t, h) => { w.Write(m); w.Write(a); w.Write(b); w.Write(t); w.Write(h); };
            put(0x200, 100, 200, 500000, 0x00120ABC);
            put(0x201, 100, 200, 500100, 0x00120ABC);
            put(0x202, 100, 200, 500150, 0x00120ABC);
            put(0x100, 0x41 | (0x1E << 8), 0x1E, 500200, 0x00120ABC);
            put(0x101, 0x41 | (0x1E << 8), 0x1E, 500260, 0x00120ABC);
            string path = Path.Combine(Path.GetTempPath(), "autotask-test-tinytask.rec");
            File.WriteAllBytes(path, ms.ToArray());
            Recording r;
            bool ok = Recording.TryLoad(path, out r);
            Check("loads a TinyTask-format .rec", ok && r.Events.Count == 5);
            Check("TinyTask times rebase to zero", ok && r.Events[0].Time == 0 && r.DurationMs == 260, ok ? "duration " + r.DurationMs : "");
            Check("real window handles are not mistaken for AutoTask tags", ok && !r.Events[3].IsTagged);

            string saved = Path.Combine(Path.GetTempPath(), "autotask-test-roundtrip.rec");
            r.Events.Add(new MacroEvent { Msg = Native.WM_MOUSEWHEEL, A = 5, B = 6, Time = 300, Extra = MacroEvent.Tag | (-120 & 0xFFFF) });
            r.Save(saved);
            Recording back;
            bool ok2 = Recording.TryLoad(saved, out back);
            Check("save and reload keeps events", ok2 && back.Events.Count == 6);
            Check("wheel delta survives (-120)", ok2 && back.Events[5].Data == -120, ok2 ? back.Events[5].Data.ToString() : "");
            Check("saved file is 20 bytes per event", new FileInfo(saved).Length == 6 * 20);

            File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4, 5, 6, 7 });
            Recording bad;
            Check("rejects a file that is not a recording", !Recording.TryLoad(path, out bad));
            File.Delete(path); File.Delete(saved);

            var raw = new List<MacroEvent>
            {
                new MacroEvent { Msg = Native.WM_KEYUP, A = 0x11, Time = 5 },
                new MacroEvent { Msg = Native.WM_MOUSEMOVE, A = 1, B = 1, Time = 10 },
                new MacroEvent { Msg = Native.WM_KEYDOWN, A = 0x41, Time = 20 },
                new MacroEvent { Msg = Native.WM_KEYDOWN, A = 0x41, Time = 30 },
                new MacroEvent { Msg = Native.WM_KEYUP, A = 0x41, Time = 40 },
                new MacroEvent { Msg = Native.WM_KEYDOWN, A = 0x12, Time = 50 }
            };
            var clean = Recording.Clean(raw);
            Check("Clean drops unmatched keys and auto-repeat", clean.Count == 3 && clean[0].IsMove && clean[0].Time == 0, "count " + clean.Count);
        }

        static void TestDetection()
        {
            var ahk = AhkInstall.Locate("", "");
            Check("finds AutoHotkey v1", ahk.V1 != null, ahk.V1 == null ? "" : ahk.V1.Version + " " + ahk.V1.Best(false));
            Check("finds AutoHotkey v2", ahk.V2 != null, ahk.V2 == null ? "" : ahk.V2.Version + " " + ahk.V2.Best(false));
            Check("finds Dash's identify routine", ahk.IdentifyInclude != null, ahk.IdentifyInclude ?? "");

            Action<string, string, int> d = (name, code, want) =>
            {
                var sw = Stopwatch.StartNew();
                var r = ahk.Detect(code);
                Check("detect: " + name, r.Major == want, "got v" + r.Major + " via " + r.Reason + ", " + sw.ElapsedMilliseconds + " ms");
            };
            d("#Requires v2", "#Requires AutoHotkey v2.0\nMsgBox 1", 2);
            d("#Requires v1.1", "; hi\r\n#Requires AutoHotkey v1.1.33+\r\nx := 1", 1);
            d("v1 command syntax", "#NoEnv\nSendMode Input\nMsgBox, Hello\nvar = 5\nreturn", 1);
            d("v2 function syntax", "greet(name) => MsgBox('Hi ' name)\ngreet('x')\n", 2);
            d("v1 hotkey", "^j::\nSend, My First Script\nreturn\n", 1);
            d("ambiguous single call", "Sleep 100\n", 0);
            var w32 = ahk.Detect("#Requires AutoHotkey v2.0 32-bit\nx := 1");
            Check("detect: honours 32-bit request", w32.Major == 2 && w32.Want32);
        }

        static void TestExactPixels()
        {
            int vx = Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN), vy = Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN);
            int vw = Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN), vh = Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN);
            var points = new List<Point> { new Point(vx + 1, vy + 1), new Point(vx + vw - 2, vy + vh - 2) };
            var rnd = new Random(7);
            for (int i = 0; i < 40; i++) points.Add(new Point(target.Left + 20 + rnd.Next(400), target.Top + 40 + rnd.Next(260)));
            int misses = 0;
            string first = "";
            foreach (var p in points)
            {
                Inject.Send(Inject.MoveTo(p.X, p.Y, 0, 0));
                Thread.Sleep(8);
                Native.POINT got; Native.GetCursorPos(out got);
                if (got.X != p.X || got.Y != p.Y) { misses++; if (first == "") first = p + " -> " + got.X + "," + got.Y; }
            }
            Check("playback lands on the exact pixel (" + points.Count + " points)", misses == 0, misses == 0 ? "" : misses + " misses, first " + first);
        }

        static Recording TestRecordAndPlay(InputHook hook)
        {
            int bx = target.Left + 150, by = target.Top + 120;
            target.Reset();
            hook.BeginRecording();
            Check("recording starts", hook.IsRecording);
            RawMove(bx, by); Thread.Sleep(30);
            RawMove(bx + 25, by + 15); Thread.Sleep(30);
            RawMouse(Native.MOUSEEVENTF_LEFTDOWN); Thread.Sleep(15); RawMouse(Native.MOUSEEVENTF_LEFTUP); Thread.Sleep(30);
            RawMouse(Native.MOUSEEVENTF_RIGHTDOWN); Thread.Sleep(15); RawMouse(Native.MOUSEEVENTF_RIGHTUP); Thread.Sleep(30);
            RawMouse(Native.MOUSEEVENTF_MIDDLEDOWN); Thread.Sleep(15); RawMouse(Native.MOUSEEVENTF_MIDDLEUP); Thread.Sleep(30);
            RawMouse(Native.MOUSEEVENTF_XDOWN, 1); Thread.Sleep(15); RawMouse(Native.MOUSEEVENTF_XUP, 1); Thread.Sleep(30);
            RawMouse(Native.MOUSEEVENTF_WHEEL, 120); Thread.Sleep(30);
            RawKey(0x41, false); Thread.Sleep(15); RawKey(0x41, true); Thread.Sleep(30);
            var rec = new Recording { Events = Recording.Clean(hook.EndRecording()) };
            Check("recording stops", !hook.IsRecording);

            Func<int, int> count = m => rec.Events.Count(e => e.Msg == m);
            Check("captured moves", count(Native.WM_MOUSEMOVE) >= 2, count(Native.WM_MOUSEMOVE).ToString());
            Check("captured left click", count(Native.WM_LBUTTONDOWN) == 1 && count(Native.WM_LBUTTONUP) == 1);
            Check("captured right click", count(Native.WM_RBUTTONDOWN) == 1);
            Check("captured middle click (TinyTask cannot)", count(Native.WM_MBUTTONDOWN) == 1);
            Check("captured side button (TinyTask cannot)", count(Native.WM_XBUTTONDOWN) == 1 && rec.Events.First(e => e.Msg == Native.WM_XBUTTONDOWN).Data == 1);
            Check("captured wheel (TinyTask cannot)", count(Native.WM_MOUSEWHEEL) == 1 && rec.Events.First(e => e.Msg == Native.WM_MOUSEWHEEL).Data == 120);
            Check("captured key press", count(Native.WM_KEYDOWN) == 1 && rec.Events.First(e => e.IsKey).Vk == 0x41);
            WaitFor(() => target.KeyA == 1, 500);
            Check("live input reached the target while recording", target.L == 1 && target.KeyA == 1, "L=" + target.L + " A=" + target.KeyA);

            target.Reset();
            var player = new Player();
            player.Start(rec.Events, 1, 2);
            bool done = WaitFor(() => !player.IsRunning, 5000);
            Check("playback finishes", done);
            Thread.Sleep(120);
            Check("two loops: left clicks", target.L == 2, target.L.ToString());
            Check("two loops: right clicks", target.R == 2, target.R.ToString());
            Check("two loops: middle clicks", target.M == 2, target.M.ToString());
            Check("two loops: side button", target.X1 == 2, target.X1.ToString());
            Check("two loops: wheel total 240", target.Wheel == 240, target.Wheel.ToString());
            Check("two loops: key presses", target.KeyA == 2, target.KeyA.ToString());
            return rec;
        }

        static void TestTiming()
        {
            int bx = target.Left + 120, by = target.Top + 100;
            var events = new List<MacroEvent>();
            for (int i = 0; i <= 100; i++)
                events.Add(new MacroEvent { Msg = Native.WM_MOUSEMOVE, A = bx + i, B = by, Time = (uint)(i * 15), Extra = MacroEvent.Tag });
            Action<double, double> run = (speed, expected) =>
            {
                var p = new Player();
                var sw = Stopwatch.StartNew();
                p.Start(events, speed, 1);
                WaitFor(() => !p.IsRunning, 8000);
                double actual = sw.Elapsed.TotalMilliseconds - 150; // start-up pause
                Check("timing at " + speed + "x within 40 ms", Math.Abs(actual - expected) < 40, actual.ToString("0") + " ms, wanted " + expected);
            };
            run(1, 1500);
            run(2, 750);
            run(0.5, 3000);

            var fast = new Player();
            var sw2 = Stopwatch.StartNew();
            fast.Start(events, 100, 1);
            WaitFor(() => !fast.IsRunning, 4000);
            Check("100x finishes quickly", sw2.ElapsedMilliseconds < 400, sw2.ElapsedMilliseconds + " ms");
        }

        static void TestStopReleases(InputHook hook)
        {
            int bx = target.Left + 180, by = target.Top + 140;
            target.Reset();
            var events = new List<MacroEvent>
            {
                new MacroEvent { Msg = Native.WM_MOUSEMOVE, A = bx, B = by, Time = 0, Extra = MacroEvent.Tag },
                new MacroEvent { Msg = Native.WM_LBUTTONDOWN, A = bx, B = by, Time = 20, Extra = MacroEvent.Tag },
                new MacroEvent { Msg = Native.WM_KEYDOWN, A = 0x42, B = 0x30, Time = 30, Extra = MacroEvent.Tag },
                new MacroEvent { Msg = Native.WM_KEYUP, A = 0x42, B = 0x30, Time = 60000, Extra = MacroEvent.Tag },
                new MacroEvent { Msg = Native.WM_LBUTTONUP, A = bx, B = by, Time = 60001, Extra = MacroEvent.Tag }
            };
            var p = new Player();
            p.Start(events, 1, 1);
            Thread.Sleep(450);
            bool heldDuring = (GetAsyncKeyState(0x42) & 0x8000) != 0 && (GetAsyncKeyState(1) & 0x8000) != 0;
            Check("key and button are held mid-macro", heldDuring);
            p.Stop();
            bool stopped = WaitFor(() => !p.IsRunning, 800);
            Check("stops promptly", stopped);
            Thread.Sleep(60);
            Check("stopping releases the key", (GetAsyncKeyState(0x42) & 0x8000) == 0);
            Check("stopping releases the mouse button", (GetAsyncKeyState(1) & 0x8000) == 0);
        }

        static void TestHotkeysAndStopKeys(InputHook hook)
        {
            target.Reset();
            int fired = -1;
            hook.HotkeyPressed = i => fired = i;
            hook.Bindings = new[] { new Hotkey(0x77, 0), new Hotkey(0x7B, 0), new Hotkey(0x75, 1) };
            RawKey(0x77, false); RawKey(0x77, true);
            WaitFor(() => fired == 0, 500);
            Check("F8 hotkey fires", fired == 0, fired.ToString());
            Thread.Sleep(60);
            Check("hotkey does not reach other apps", target.KeyF8 == 0, target.KeyF8.ToString());

            fired = -1;
            RawKey(0x75, false); RawKey(0x75, true);
            Thread.Sleep(80);
            Check("F6 without Ctrl does not match Ctrl+F6", fired == -1);
            RawKey(0x11, false); RawKey(0x75, false); RawKey(0x75, true); RawKey(0x11, true);
            WaitFor(() => fired == 2, 500);
            Check("Ctrl+F6 hotkey fires", fired == 2, fired.ToString());

            hook.BeginRecording();
            RawKey(0x77, false); RawKey(0x77, true);
            Thread.Sleep(40);
            var captured = hook.EndRecording();
            Check("hotkey is left out of recordings", captured.Count == 0, captured.Count.ToString());

            int stops = 0;
            hook.StopPressed = () => stops++;
            hook.StopKeysActive = false;
            RawKey(0x13, false); RawKey(0x13, true);
            Thread.Sleep(50);
            Check("Pause ignored when nothing is running", stops == 0);
            hook.StopKeysActive = true;
            RawKey(0x13, false); RawKey(0x13, true);
            WaitFor(() => stops == 1, 500);
            Check("Pause stops", stops == 1, stops.ToString());
            RawKey(0x91, false); RawKey(0x91, true);
            WaitFor(() => stops == 2, 500);
            Check("Scroll Lock stops", stops == 2, stops.ToString());
            hook.StopKeysActive = false;

            int capVk = 0;
            hook.CaptureNextKey((vk, mods) => capVk = vk);
            RawKey(0x79, false); RawKey(0x79, true);
            WaitFor(() => capVk != 0, 500);
            Check("rebind captures the next key", capVk == 0x79, capVk.ToString("X"));
            hook.Bindings = new Hotkey[0];
        }

        static void TestPick(InputHook hook)
        {
            int bx = target.Left + 90, by = target.Top + 90;
            target.Reset();
            int px = -1, py = -1;
            hook.PickNextClick((x, y) => { px = x; py = y; });
            RawMove(bx, by); Thread.Sleep(30);
            RawMouse(Native.MOUSEEVENTF_LEFTDOWN); RawMouse(Native.MOUSEEVENTF_LEFTUP);
            WaitFor(() => px != -1, 500);
            Check("Pick reads the clicked point", px == bx && py == by, px + "," + py);
            Thread.Sleep(60);
            Check("Pick click does not reach the app below", target.L == 0, target.L.ToString());
        }

        static void TestClicker()
        {
            int bx = target.Left + 200, by = target.Top + 160;
            target.Reset();
            var c = new Clicker();
            var sw = Stopwatch.StartNew();
            c.Start(new ClickSettings { IntervalMs = 40, Repeat = 10, ClickCount = 1, Button = 0, Fixed = true, X = bx, Y = by });
            WaitFor(() => !c.IsRunning, 3000);
            long took = sw.ElapsedMilliseconds;
            Thread.Sleep(80);
            Check("clicker: exactly 10 clicks", c.Clicks == 10 && target.L == 10, "clicks " + c.Clicks + ", target " + target.L);
            Check("clicker: 40 ms interval holds", took >= 340 && took < 460, took + " ms");
            Native.POINT p; Native.GetCursorPos(out p);
            Check("clicker: fixed spot", p.X == bx && p.Y == by, p.X + "," + p.Y);

            target.Reset();
            c.Start(new ClickSettings { IntervalMs = 200, Repeat = 3, ClickCount = 2, Button = 2, Fixed = true, X = bx, Y = by });
            WaitFor(() => !c.IsRunning, 3000);
            Thread.Sleep(80);
            Check("clicker: double right click sends 6 presses", target.R == 6, target.R.ToString());

            target.Reset();
            c.Start(new ClickSettings { IntervalMs = 25, Button = 1, Fixed = true, X = bx, Y = by });
            Thread.Sleep(300);
            c.Stop();
            WaitFor(() => !c.IsRunning, 500);
            long n = c.Clicks;
            Thread.Sleep(120);
            Check("clicker: until-stopped stops", c.Clicks == n && n >= 8 && n <= 14, n + " clicks");
            Check("clicker: middle button", target.M == n, target.M.ToString());

            target.Reset();
            var r = target.Bounds;
            c.Exclude = new ScreenRect(r.Left, r.Top, r.Right, r.Bottom);
            c.Start(new ClickSettings { IntervalMs = 20, Fixed = true, X = bx, Y = by });
            Thread.Sleep(180);
            c.Stop();
            WaitFor(() => !c.IsRunning, 500);
            Thread.Sleep(60);
            Check("clicker: never clicks its own window", c.Clicks == 0 && target.L == 0, c.Clicks + "/" + target.L);
        }

        static void TestExcludedClicks(InputHook hook)
        {
            int bx = target.Left + 120, by = target.Top + 120;
            var r = target.Bounds;
            RawMove(bx, by); Thread.Sleep(30);
            hook.Exclude = new ScreenRect(r.Left, r.Top, r.Right, r.Bottom);
            hook.BeginRecording();
            RawMouse(Native.MOUSEEVENTF_LEFTDOWN); RawMouse(Native.MOUSEEVENTF_LEFTUP);
            Thread.Sleep(40);
            var ev = hook.EndRecording();
            hook.Exclude = null;
            Check("clicks on AutoTask stay out of recordings", ev.Count(e => !e.IsMove) == 0, ev.Count.ToString());
        }

        static void TestAhkRun(Recording rec)
        {
            var ahk = AhkInstall.Locate("", "");
            string dir = Path.Combine(Path.GetTempPath(), "AutoTaskTest");
            Directory.CreateDirectory(dir);

            Action<int, string, string> runScript = (major, code, expected) =>
            {
                string path = Path.Combine(dir, "hello-v" + major + ".ahk");
                File.WriteAllText(path, code, new UTF8Encoding(true));
                var host = new ScriptHost();
                var lines = new List<string>();
                int exit = -999;
                host.OutputLine = s => { lock (lines) lines.Add(s); };
                host.Exited = c => exit = c;
                host.Start(ahk.ForMajor(major).Best(false), ahk.ForMajor(major).Version, path);
                WaitFor(() => exit != -999, 6000);
                Thread.Sleep(100);
                string got; lock (lines) got = string.Join("|", lines);
                Check("runs a v" + major + " script and shows its output", exit == 0 && got.Contains(expected), "exit " + exit + " out [" + got + "]");
            };
            runScript(1, "FileAppend, hello from v1 %A_AhkVersion%`n, *\nExitApp\n", "hello from v1 1.");
            runScript(2, "FileAppend 'hello from v2 ' A_AhkVersion '`n', '*'\nExitApp\n", "hello from v2 2.");

            // A syntax error must reach the log, not a blocking dialog.
            string badPath = Path.Combine(dir, "bad.ahk");
            File.WriteAllText(badPath, "#Requires AutoHotkey v2.0\nif (\n", new UTF8Encoding(true));
            var badHost = new ScriptHost();
            var badLines = new List<string>();
            int badExit = -999;
            badHost.OutputLine = s => { lock (badLines) badLines.Add(s); };
            badHost.Exited = c => badExit = c;
            badHost.Start(ahk.V2.Best(false), ahk.V2.Version, badPath);
            WaitFor(() => badExit != -999, 5000);
            Thread.Sleep(100);
            Check("script errors appear in the log", badExit != -999 && badExit != 0 && badLines.Count > 0, "exit " + badExit + ", " + string.Join(" ", badLines).Length + " chars");
            badHost.Stop();

            // Stop kills a persistent script.
            string persist = Path.Combine(dir, "persist.ahk");
            File.WriteAllText(persist, "#Requires AutoHotkey v2.0\nPersistent\n", new UTF8Encoding(true));
            var host2 = new ScriptHost();
            host2.Start(ahk.V2.Best(false), ahk.V2.Version, persist);
            Thread.Sleep(500);
            bool ran = host2.IsRunning;
            host2.Stop();
            Thread.Sleep(100);
            Check("Stop ends a persistent script", ran && !host2.IsRunning);

            // Exported macros, run for real by both interpreters.
            foreach (int major in new[] { 2, 1 })
            {
                target.Reset();
                string path = Path.Combine(dir, "macro-v" + major + ".ahk");
                File.WriteAllText(path, rec.ToAhk(major, 1, 1), new UTF8Encoding(true));
                var host = new ScriptHost();
                var lines = new List<string>();
                int exit = -999;
                host.OutputLine = s => { lock (lines) lines.Add(s); };
                host.Exited = c => exit = c;
                host.Start(ahk.ForMajor(major).Best(false), ahk.ForMajor(major).Version, path);
                WaitFor(() => exit != -999, 8000);
                Thread.Sleep(150);
                host.Stop();
                string got; lock (lines) got = string.Join("|", lines);
                Check("To AHK v" + major + " script runs clean", exit == 0 && got.Length == 0, "exit " + exit + " [" + got + "]");
                Check("To AHK v" + major + " replays clicks, wheel and keys",
                    target.L == 1 && target.R == 1 && target.M == 1 && target.X1 == 1 && target.Wheel == 120 && target.KeyA == 1,
                    "L" + target.L + " R" + target.R + " M" + target.M + " X" + target.X1 + " W" + target.Wheel + " A" + target.KeyA);
            }
            var d = ahk.Detect(rec.ToAhk(1, 1, 3));
            Check("exported v1 script is detected as v1", d.Major == 1);
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }

        static void TestMakeExe(Recording rec)
        {
            string dir = Path.Combine(Path.GetTempPath(), "AutoTaskTest2");
            Directory.CreateDirectory(dir);
            string out1 = Path.Combine(dir, "macro.exe");
            EmbeddedMacro.Build(out1, rec, 2.5, 7);
            var back = EmbeddedMacro.TryReadFrom(out1);
            Check("Make EXE embeds the macro", back != null && back.Events.Count == rec.Events.Count && back.Loops == 7 && Math.Abs(back.Speed - 2.5) < 0.0001);
            Check("a normal build has no embedded macro", EmbeddedMacro.TryReadFrom(System.Reflection.Assembly.GetEntryAssembly().Location) == null);
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
