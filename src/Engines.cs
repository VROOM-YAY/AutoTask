using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace AutoTask
{
    /// <summary>Plays a recording on a background thread using an absolute, drift-free schedule.</summary>
    sealed class Player
    {
        volatile bool stop;
        volatile bool running;
        Thread thread;

        readonly bool[] keys = new bool[256];
        readonly bool[] buttons = new bool[5];

        public bool IsRunning { get { return running; } }
        public volatile int Loop;
        public volatile int Index;
        public int Total { get; private set; }
        public int LoopCount { get; private set; }
        public volatile int PositionMs;

        /// <summary>TinyTask's rule for which virtual keys need the extended flag. Used for its .rec files.</summary>
        public static bool TinyTaskExtended(int vk)
        {
            return (vk >= 0x21 && vk <= 0x2E) || vk == 0x11 || vk == 0x5B || vk == 0x5C || vk == 0x5D;
        }

        public void Start(List<MacroEvent> events, double speed, int loops)
        {
            if (running || events.Count == 0) return;
            stop = false;
            running = true;
            Total = events.Count;
            LoopCount = loops;
            Loop = 1;
            Index = 0;
            PositionMs = 0;
            thread = new Thread(() => Run(events, Math.Max(0.01, speed), loops)) { IsBackground = true, Name = "AutoTask player", Priority = ThreadPriority.Highest };
            thread.Start();
        }

        public void Stop() { stop = true; }

        void Run(List<MacroEvent> events, double speed, int loops)
        {
            Native.timeBeginPeriod(1);
            try
            {
                Thread.Sleep(150); // Same short pause TinyTask takes, so the trigger key is released first.
                for (int loop = 1; (loops == 0 || loop <= loops) && !stop; loop++)
                {
                    Loop = loop;
                    PlayOnce(events, speed);
                    if (stop) break;
                    bool last = loops != 0 && loop >= loops;
                    if (!last && LeftClickAtEnd(events))
                        Wait(Stopwatch.StartNew(), Native.GetDoubleClickTime() / 2.0); // Keeps loops from merging into a double click.
                }
            }
            finally
            {
                ReleaseAll();
                Native.timeEndPeriod(1);
                running = false;
            }
        }

        static bool LeftClickAtEnd(List<MacroEvent> events)
        {
            for (int i = events.Count - 1; i >= 0; i--)
                if (!events[i].IsMove) return events[i].Msg == Native.WM_LBUTTONUP || events[i].Msg == Native.WM_LBUTTONDOWN;
            return false;
        }

        bool Wait(Stopwatch sw, double dueMs)
        {
            while (!stop)
            {
                double remaining = dueMs - sw.Elapsed.TotalMilliseconds;
                if (remaining <= 0) return true;
                if (remaining > 2.5) Thread.Sleep(1);
                else Thread.SpinWait(200);
            }
            return false;
        }

        void PlayOnce(List<MacroEvent> events, double speed)
        {
            var sw = Stopwatch.StartNew();
            uint baseTime = events[0].Time;
            for (int i = 0; i < events.Count; i++)
            {
                var e = events[i];
                double due = unchecked(e.Time - baseTime) / speed;
                if (!Wait(sw, due)) return;
                Index = i;
                PositionMs = (int)unchecked(e.Time - baseTime);
                // When running behind (very high speeds), skip in-between moves unless a button is held for a drag.
                if (e.IsMove && i + 1 < events.Count && events[i + 1].IsMove && !AnyButtonHeld()
                    && sw.Elapsed.TotalMilliseconds > due + 1) continue;
                Send(e);
            }
        }

        bool AnyButtonHeld()
        {
            for (int i = 0; i < buttons.Length; i++) if (buttons[i]) return true;
            return false;
        }

        void Send(MacroEvent e)
        {
            switch (e.Msg)
            {
                case Native.WM_MOUSEMOVE: Inject.Send(Inject.MoveTo(e.A, e.B, 0, 0)); break;
                case Native.WM_LBUTTONDOWN: Button(e, 0, true, Native.MOUSEEVENTF_LEFTDOWN, 0); break;
                case Native.WM_LBUTTONUP: Button(e, 0, false, Native.MOUSEEVENTF_LEFTUP, 0); break;
                case Native.WM_RBUTTONDOWN: Button(e, 1, true, Native.MOUSEEVENTF_RIGHTDOWN, 0); break;
                case Native.WM_RBUTTONUP: Button(e, 1, false, Native.MOUSEEVENTF_RIGHTUP, 0); break;
                case Native.WM_MBUTTONDOWN: Button(e, 2, true, Native.MOUSEEVENTF_MIDDLEDOWN, 0); break;
                case Native.WM_MBUTTONUP: Button(e, 2, false, Native.MOUSEEVENTF_MIDDLEUP, 0); break;
                case Native.WM_XBUTTONDOWN: Button(e, e.Data == 2 ? 4 : 3, true, Native.MOUSEEVENTF_XDOWN, (uint)(e.Data == 2 ? 2 : 1)); break;
                case Native.WM_XBUTTONUP: Button(e, e.Data == 2 ? 4 : 3, false, Native.MOUSEEVENTF_XUP, (uint)(e.Data == 2 ? 2 : 1)); break;
                case Native.WM_MOUSEWHEEL: Inject.Send(Inject.Mouse(Native.MOUSEEVENTF_WHEEL, 0, 0, unchecked((uint)e.Data))); break;
                case Native.WM_MOUSEHWHEEL: Inject.Send(Inject.Mouse(Native.MOUSEEVENTF_HWHEEL, 0, 0, unchecked((uint)e.Data))); break;
                case Native.WM_KEYDOWN:
                case Native.WM_KEYUP:
                    SendKey(e);
                    break;
            }
        }

        void Button(MacroEvent e, int index, bool down, uint flag, uint data)
        {
            buttons[index] = down;
            Inject.Send(Inject.MoveTo(e.A, e.B, flag, data));
        }

        void SendKey(MacroEvent e)
        {
            int vk = e.Vk;
            bool tagged = e.IsTagged;
            if (!tagged && vk == 0xA0) return; // TinyTask records left Shift twice and skips this copy on playback.
            bool down = e.Msg == Native.WM_KEYDOWN;
            bool ext = tagged ? (e.Extra & 1) != 0 : TinyTaskExtended(vk);
            keys[vk] = down;
            Inject.Send(Inject.Key(vk, e.Scan, !down, ext));
        }

        // Never leaves a key or mouse button stuck down if playback is stopped part-way through.
        void ReleaseAll()
        {
            var list = new List<Native.INPUT>();
            for (int vk = 1; vk < 256; vk++)
            {
                if (!keys[vk]) continue;
                keys[vk] = false;
                list.Add(Inject.Key(vk, (int)Native.MapVirtualKey((uint)vk, 0), true, TinyTaskExtended(vk)));
            }
            uint[] ups = { Native.MOUSEEVENTF_LEFTUP, Native.MOUSEEVENTF_RIGHTUP, Native.MOUSEEVENTF_MIDDLEUP, Native.MOUSEEVENTF_XUP, Native.MOUSEEVENTF_XUP };
            for (int b = 0; b < buttons.Length; b++)
            {
                if (!buttons[b]) continue;
                buttons[b] = false;
                list.Add(Inject.Mouse(ups[b], 0, 0, b == 3 ? 1u : b == 4 ? 2u : 0u));
            }
            Inject.Send(list.ToArray());
        }
    }

    sealed class ClickSettings
    {
        public long IntervalMs = 100;
        public int RandomMs;
        public int Button;      // 0 left, 1 middle, 2 right
        public int ClickCount = 1;
        public int Repeat;      // 0 means until stopped
        public bool Fixed;
        public int X, Y;
    }

    sealed class Clicker
    {
        volatile bool stop;
        volatile bool running;
        long clicks;
        Thread thread;

        /// <summary>No click is sent while the target point is inside this rectangle (AutoTask's own window).</summary>
        public volatile ScreenRect Exclude;

        public bool IsRunning { get { return running; } }
        public long Clicks { get { return Interlocked.Read(ref clicks); } }

        public void Start(ClickSettings settings)
        {
            if (running) return;
            stop = false;
            running = true;
            Interlocked.Exchange(ref clicks, 0);
            thread = new Thread(() => Run(settings)) { IsBackground = true, Name = "AutoTask clicker", Priority = ThreadPriority.AboveNormal };
            thread.Start();
        }

        public void Stop() { stop = true; }

        void Run(ClickSettings s)
        {
            Native.timeBeginPeriod(1);
            try
            {
                var sw = Stopwatch.StartNew();
                var rnd = new Random();
                double next = 0;
                long interval = Math.Max(1, s.IntervalMs);
                while (!stop)
                {
                    if (s.Repeat > 0 && Clicks >= s.Repeat) break;
                    while (!stop)
                    {
                        double remaining = next - sw.Elapsed.TotalMilliseconds;
                        if (remaining <= 0) break;
                        if (remaining > 2.5) Thread.Sleep(1); else Thread.SpinWait(200);
                    }
                    if (stop) break;

                    Native.POINT p;
                    if (s.Fixed) { p.X = s.X; p.Y = s.Y; } else Native.GetCursorPos(out p);
                    var own = Exclude;
                    if (own == null || !own.Contains(p.X, p.Y))
                    {
                        Click(s, p);
                        Interlocked.Increment(ref clicks);
                    }

                    next += interval + (s.RandomMs > 0 ? rnd.Next(s.RandomMs + 1) : 0);
                    double now = sw.Elapsed.TotalMilliseconds;
                    if (now - next > interval * 4 + 50) next = now; // Do not burst after a long stall.
                }
            }
            finally
            {
                Native.timeEndPeriod(1);
                running = false;
            }
        }

        static void Click(ClickSettings s, Native.POINT p)
        {
            uint down, up;
            bool swapped = Native.GetSystemMetrics(Native.SM_SWAPBUTTON) != 0;
            int button = s.Button;
            if (swapped && button != 1) button = 2 - button;
            switch (button)
            {
                case 1: down = Native.MOUSEEVENTF_MIDDLEDOWN; up = Native.MOUSEEVENTF_MIDDLEUP; break;
                case 2: down = Native.MOUSEEVENTF_RIGHTDOWN; up = Native.MOUSEEVENTF_RIGHTUP; break;
                default: down = Native.MOUSEEVENTF_LEFTDOWN; up = Native.MOUSEEVENTF_LEFTUP; break;
            }
            var inputs = new List<Native.INPUT>();
            if (s.Fixed) inputs.Add(Inject.MoveTo(p.X, p.Y, 0, 0));
            for (int i = 0; i < Math.Max(1, s.ClickCount); i++)
            {
                inputs.Add(Inject.Mouse(down, 0, 0, 0));
                inputs.Add(Inject.Mouse(up, 0, 0, 0));
            }
            Inject.Send(inputs.ToArray());
        }
    }
}
