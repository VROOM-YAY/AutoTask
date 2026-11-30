using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace AutoTask
{
    struct Hotkey
    {
        public int Vk, Mods; // Mods: 1 Ctrl, 2 Shift, 4 Alt, 8 Win
        public Hotkey(int vk, int mods) { Vk = vk; Mods = mods; }
    }

    sealed class ScreenRect
    {
        public readonly int Left, Top, Right, Bottom;
        public ScreenRect(int l, int t, int r, int b) { Left = l; Top = t; Right = r; Bottom = b; }
        public bool Contains(int x, int y) { return x >= Left && x < Right && y >= Top && y < Bottom; }
    }

    /// <summary>
    /// Global low-level keyboard and mouse hook on its own thread. Handles hotkeys, the stop keys and macro capture.
    /// Unlike TinyTask's 10 ms polling this sees every event in order, including the wheel and side buttons.
    /// </summary>
    sealed class InputHook : IDisposable
    {
        const int VK_PAUSE = 0x13, VK_SCROLL = 0x91;

        readonly Native.HookProc kbProc, mouseProc;
        readonly ManualResetEvent ready = new ManualResetEvent(false);
        Thread thread;
        uint threadId;
        IntPtr kbHook, mouseHook;

        readonly bool[] held = new bool[256];
        readonly bool[] swallowUp = new bool[256];
        readonly bool[] droppedButton = new bool[5];
        bool swallowPickUp;

        readonly object recLock = new object();
        List<MacroEvent> capture;
        readonly Stopwatch recClock = new Stopwatch();
        int lastX = int.MinValue, lastY = int.MinValue;

        /// <summary>Receives the index of the pressed binding, on the hook thread. Must not block.</summary>
        public Action<int> HotkeyPressed;
        /// <summary>Raised when Pause or Scroll Lock is pressed while StopKeysActive is set.</summary>
        public Action StopPressed;
        public volatile Hotkey[] Bindings = new Hotkey[0];
        public volatile bool StopKeysActive;
        /// <summary>Clicks inside this rectangle are left out of recordings.</summary>
        public volatile ScreenRect Exclude;
        /// <summary>Lets tests drive hotkeys with synthetic input. Off in the app.</summary>
        public bool AcceptInjected;

        Action<int, int> captureKey;
        Action<int, int> pickPoint;

        public InputHook()
        {
            kbProc = KeyboardCallback;
            mouseProc = MouseCallback;
        }

        public bool IsRecording { get { lock (recLock) return capture != null; } }

        public int CapturedCount { get { lock (recLock) return capture == null ? 0 : capture.Count; } }

        public long RecordingElapsedMs { get { return recClock.ElapsedMilliseconds; } }

        /// <summary>The next key press is passed to the callback (vk, mods) instead of reaching any app.</summary>
        public void CaptureNextKey(Action<int, int> callback) { Interlocked.Exchange(ref captureKey, callback); }

        /// <summary>The next left click anywhere is passed to the callback (x, y) instead of reaching any app.</summary>
        public void PickNextClick(Action<int, int> callback) { Interlocked.Exchange(ref pickPoint, callback); }

        public void Start()
        {
            thread = new Thread(Loop) { IsBackground = true, Name = "AutoTask input hook", Priority = ThreadPriority.Highest };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.WaitOne();
        }

        void Loop()
        {
            threadId = Native.GetCurrentThreadId();
            IntPtr module = Native.GetModuleHandle(null);
            kbHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, kbProc, module, 0);
            mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, mouseProc, module, 0);
            ready.Set();
            Native.MSG msg;
            while (Native.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0) { }
            if (kbHook != IntPtr.Zero) Native.UnhookWindowsHookEx(kbHook);
            if (mouseHook != IntPtr.Zero) Native.UnhookWindowsHookEx(mouseHook);
        }

        public void BeginRecording()
        {
            lock (recLock)
            {
                capture = new List<MacroEvent>(4096);
                lastX = lastY = int.MinValue;
                Array.Clear(droppedButton, 0, droppedButton.Length);
                recClock.Restart();
            }
        }

        public List<MacroEvent> EndRecording()
        {
            lock (recLock)
            {
                var result = capture ?? new List<MacroEvent>();
                capture = null;
                recClock.Stop();
                return result;
            }
        }

        static int ModifierMask(int vk)
        {
            switch (vk)
            {
                case 0x11: case 0xA2: case 0xA3: return 1;
                case 0x10: case 0xA0: case 0xA1: return 2;
                case 0x12: case 0xA4: case 0xA5: return 4;
                case 0x5B: case 0x5C: return 8;
            }
            return 0;
        }

        int CurrentMods()
        {
            int mods = 0;
            for (int vk = 0; vk < 256; vk++) if (held[vk]) mods |= ModifierMask(vk);
            return mods;
        }

        IntPtr KeyboardCallback(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code < 0) return Native.CallNextHookEx(kbHook, code, wParam, lParam);
            int msg = wParam.ToInt32();
            int vk = Marshal.ReadInt32(lParam, 0) & 0xFF;
            int scan = Marshal.ReadInt32(lParam, 4);
            int flags = Marshal.ReadInt32(lParam, 8);
            IntPtr extra = Marshal.ReadIntPtr(lParam, 16);
            if (extra == Native.InjectMark) return Native.CallNextHookEx(kbHook, code, wParam, lParam);

            bool down = msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN;
            bool physical = (flags & 0x10) == 0 || AcceptInjected;

            if (physical)
            {
                bool wasHeld = held[vk];
                held[vk] = down;

                if (swallowUp[vk])
                {
                    if (!down) swallowUp[vk] = false;
                    return (IntPtr)1;
                }

                if (down && !wasHeld)
                {
                    if (ModifierMask(vk) == 0)
                    {
                        var cap = Interlocked.Exchange(ref captureKey, null);
                        if (cap != null)
                        {
                            cap(vk, CurrentMods());
                            swallowUp[vk] = true;
                            return (IntPtr)1;
                        }
                    }

                    if ((vk == VK_PAUSE || vk == VK_SCROLL) && StopKeysActive)
                    {
                        var stop = StopPressed;
                        if (stop != null) stop();
                        swallowUp[vk] = true;
                        return (IntPtr)1;
                    }

                    var bindings = Bindings;
                    int mods = CurrentMods();
                    for (int i = 0; i < bindings.Length; i++)
                    {
                        if (bindings[i].Vk == vk && bindings[i].Mods == mods)
                        {
                            var hk = HotkeyPressed;
                            if (hk != null) hk(i);
                            swallowUp[vk] = true;
                            return (IntPtr)1;
                        }
                    }
                }
            }

            lock (recLock)
            {
                if (capture != null)
                {
                    int m = down ? Native.WM_KEYDOWN : Native.WM_KEYUP;
                    bool ext = (flags & 0x01) != 0;
                    capture.Add(new MacroEvent
                    {
                        Msg = m,
                        A = vk | (scan << 8),
                        B = scan,
                        Time = (uint)recClock.ElapsedMilliseconds,
                        Extra = MacroEvent.Tag | (ext ? 1 : 0)
                    });
                }
            }
            return Native.CallNextHookEx(kbHook, code, wParam, lParam);
        }

        static int ButtonIndex(int msg, int xButton)
        {
            switch (msg)
            {
                case Native.WM_LBUTTONDOWN: case Native.WM_LBUTTONUP: return 0;
                case Native.WM_RBUTTONDOWN: case Native.WM_RBUTTONUP: return 1;
                case Native.WM_MBUTTONDOWN: case Native.WM_MBUTTONUP: return 2;
                case Native.WM_XBUTTONDOWN: case Native.WM_XBUTTONUP: return xButton == 2 ? 4 : 3;
            }
            return -1;
        }

        static bool IsButtonDown(int msg)
        {
            return msg == Native.WM_LBUTTONDOWN || msg == Native.WM_RBUTTONDOWN || msg == Native.WM_MBUTTONDOWN || msg == Native.WM_XBUTTONDOWN;
        }

        IntPtr MouseCallback(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code < 0) return Native.CallNextHookEx(mouseHook, code, wParam, lParam);
            int extraOffset = IntPtr.Size == 8 ? 24 : 20;
            IntPtr extra = Marshal.ReadIntPtr(lParam, extraOffset);
            if (extra == Native.InjectMark) return Native.CallNextHookEx(mouseHook, code, wParam, lParam);

            int msg = wParam.ToInt32();
            int x = Marshal.ReadInt32(lParam, 0), y = Marshal.ReadInt32(lParam, 4);
            int data = Marshal.ReadInt32(lParam, 8) >> 16;

            if (msg == Native.WM_LBUTTONDOWN)
            {
                var pick = Interlocked.Exchange(ref pickPoint, null);
                if (pick != null)
                {
                    pick(x, y);
                    swallowPickUp = true;
                    return (IntPtr)1;
                }
            }
            else if (msg == Native.WM_LBUTTONUP && swallowPickUp)
            {
                swallowPickUp = false;
                return (IntPtr)1;
            }

            lock (recLock)
            {
                if (capture != null && Allow(msg, x, y, data))
                {
                    int ex = MacroEvent.Tag;
                    if (msg == Native.WM_MOUSEWHEEL || msg == Native.WM_MOUSEHWHEEL || msg == Native.WM_XBUTTONDOWN || msg == Native.WM_XBUTTONUP)
                        ex |= data & 0xFFFF;
                    capture.Add(new MacroEvent { Msg = msg, A = x, B = y, Time = (uint)recClock.ElapsedMilliseconds, Extra = ex });
                }
            }
            return Native.CallNextHookEx(mouseHook, code, wParam, lParam);
        }

        // Drops repeated positions and any click that lands on AutoTask's own window.
        bool Allow(int msg, int x, int y, int data)
        {
            if (msg == Native.WM_MOUSEMOVE)
            {
                if (x == lastX && y == lastY) return false;
                lastX = x; lastY = y;
                return true;
            }
            int b = ButtonIndex(msg, data);
            if (b < 0) return true;
            if (IsButtonDown(msg))
            {
                var ex = Exclude;
                bool own = ex != null && ex.Contains(x, y);
                droppedButton[b] = own;
                return !own;
            }
            if (droppedButton[b]) { droppedButton[b] = false; return false; }
            return true;
        }

        public void Dispose()
        {
            if (threadId != 0) Native.PostThreadMessage(threadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        }
    }
}
