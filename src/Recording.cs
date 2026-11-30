using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace AutoTask
{
    /// <summary>
    /// One 20-byte macro record, the same layout TinyTask writes to .rec files:
    /// message, x or vk|scan&lt;&lt;8, y or scan, time in ms, and a window handle.
    /// AutoTask stores wheel deltas, side buttons and the extended-key flag in that last field, tagged so it can be
    /// told apart from a real handle. TinyTask skips the message types it does not know, so the files stay compatible.
    /// </summary>
    struct MacroEvent
    {
        public const int Tag = 0x41540000;
        public const int Size = 20;
        public int Msg, A, B;
        public uint Time;
        public int Extra;

        public bool IsTagged { get { return (Extra & unchecked((int)0xFFFF0000)) == Tag; } }
        public int Data { get { return (short)(Extra & 0xFFFF); } }
        public int Vk { get { return A & 0xFF; } }
        public int Scan { get { return B & 0xFFFF; } }
        public bool IsMove { get { return Msg == Native.WM_MOUSEMOVE; } }
        public bool IsKey { get { return Msg == Native.WM_KEYDOWN || Msg == Native.WM_KEYUP; } }
    }

    sealed class Recording
    {
        public List<MacroEvent> Events = new List<MacroEvent>();
        public string Name;

        public bool IsEmpty { get { return Events.Count == 0; } }
        public long DurationMs { get { return Events.Count < 2 ? 0 : (long)Events[Events.Count - 1].Time - Events[0].Time; } }

        /// <summary>Removes half-captured key and button pairs (such as hotkey modifiers) and starts time at zero.</summary>
        public static List<MacroEvent> Clean(List<MacroEvent> raw)
        {
            var heldKeys = new Dictionary<int, int>();
            var heldButtons = new Dictionary<int, int>();
            var drop = new HashSet<int>();
            for (int i = 0; i < raw.Count; i++)
            {
                var e = raw[i];
                if (e.Msg == Native.WM_KEYDOWN)
                {
                    if (heldKeys.ContainsKey(e.Vk)) drop.Add(i); else heldKeys[e.Vk] = i; // auto-repeat
                }
                else if (e.Msg == Native.WM_KEYUP)
                {
                    if (heldKeys.ContainsKey(e.Vk)) heldKeys.Remove(e.Vk); else drop.Add(i);
                }
                else
                {
                    int button = ButtonOf(e);
                    if (button < 0) continue;
                    if (IsDown(e.Msg))
                    {
                        if (heldButtons.ContainsKey(button)) drop.Add(i); else heldButtons[button] = i;
                    }
                    else if (heldButtons.ContainsKey(button)) heldButtons.Remove(button);
                    else drop.Add(i);
                }
            }
            foreach (int i in heldKeys.Values) drop.Add(i);
            foreach (int i in heldButtons.Values) drop.Add(i);

            var result = new List<MacroEvent>(raw.Count);
            for (int i = 0; i < raw.Count; i++) if (!drop.Contains(i)) result.Add(raw[i]);
            if (result.Count > 0)
            {
                uint start = result[0].Time;
                for (int i = 0; i < result.Count; i++)
                {
                    var e = result[i];
                    e.Time -= start;
                    result[i] = e;
                }
            }
            return result;
        }

        static bool IsDown(int msg)
        {
            return msg == Native.WM_LBUTTONDOWN || msg == Native.WM_RBUTTONDOWN || msg == Native.WM_MBUTTONDOWN || msg == Native.WM_XBUTTONDOWN;
        }

        static int ButtonOf(MacroEvent e)
        {
            switch (e.Msg)
            {
                case Native.WM_LBUTTONDOWN: case Native.WM_LBUTTONUP: return 0;
                case Native.WM_RBUTTONDOWN: case Native.WM_RBUTTONUP: return 1;
                case Native.WM_MBUTTONDOWN: case Native.WM_MBUTTONUP: return 2;
                case Native.WM_XBUTTONDOWN: case Native.WM_XBUTTONUP: return e.Data == 2 ? 4 : 3;
            }
            return -1;
        }

        static bool IsKnown(int msg)
        {
            switch (msg)
            {
                case Native.WM_KEYDOWN: case Native.WM_KEYUP:
                case Native.WM_MOUSEMOVE:
                case Native.WM_LBUTTONDOWN: case Native.WM_LBUTTONUP:
                case Native.WM_RBUTTONDOWN: case Native.WM_RBUTTONUP:
                case Native.WM_MBUTTONDOWN: case Native.WM_MBUTTONUP:
                case Native.WM_MOUSEWHEEL: case Native.WM_MOUSEHWHEEL:
                case Native.WM_XBUTTONDOWN: case Native.WM_XBUTTONUP:
                    return true;
            }
            return false;
        }

        public static byte[] ToBytes(List<MacroEvent> events)
        {
            using (var ms = new MemoryStream(events.Count * MacroEvent.Size))
            using (var w = new BinaryWriter(ms))
            {
                foreach (var e in events)
                {
                    w.Write(e.Msg); w.Write(e.A); w.Write(e.B); w.Write(e.Time); w.Write(e.Extra);
                }
                w.Flush();
                return ms.ToArray();
            }
        }

        public static List<MacroEvent> FromBytes(byte[] data, int offset, int length)
        {
            var list = new List<MacroEvent>(length / MacroEvent.Size);
            for (int i = 0; i + MacroEvent.Size <= length; i += MacroEvent.Size)
            {
                int p = offset + i;
                var e = new MacroEvent
                {
                    Msg = BitConverter.ToInt32(data, p),
                    A = BitConverter.ToInt32(data, p + 4),
                    B = BitConverter.ToInt32(data, p + 8),
                    Time = BitConverter.ToUInt32(data, p + 12),
                    Extra = BitConverter.ToInt32(data, p + 16)
                };
                if (e.Msg == 0) break;
                list.Add(e);
            }
            return list;
        }

        public void Save(string path)
        {
            File.WriteAllBytes(path, ToBytes(Events));
            Name = Path.GetFileNameWithoutExtension(path);
        }

        /// <summary>Loads an AutoTask or TinyTask .rec file. Returns false if it does not look like a recording.</summary>
        public static bool TryLoad(string path, out Recording rec)
        {
            rec = null;
            byte[] data = File.ReadAllBytes(path);
            if (data.Length < MacroEvent.Size || data.Length % MacroEvent.Size != 0) return false;
            var events = FromBytes(data, 0, data.Length);
            if (events.Count == 0 || events.Any(e => !IsKnown(e.Msg))) return false;
            uint start = events[0].Time;
            for (int i = 0; i < events.Count; i++)
            {
                var e = events[i];
                e.Time = unchecked(e.Time - start);
                events[i] = e;
            }
            rec = new Recording { Events = events, Name = Path.GetFileNameWithoutExtension(path) };
            return true;
        }

        // ---- AutoHotkey export ------------------------------------------------------------------------------------

        public string ToAhk(int major, double speed, int loops)
        {
            bool v2 = major == 2;
            var body = new List<string>();
            long lastEmit = 0;
            long lastMove = long.MinValue;
            for (int i = 0; i < Events.Count; i++)
            {
                var e = Events[i];
                long t = (long)(e.Time / speed);
                bool nextIsOther = i + 1 >= Events.Count || !Events[i + 1].IsMove;
                if (e.IsMove && t - lastMove < 25 && !nextIsOther) continue;
                string line = AhkLine(e, v2);
                if (line == null) continue;
                long wait = t - lastEmit;
                if (wait >= 10)
                {
                    body.Add(v2 ? "Sleep " + wait : "Sleep, " + wait);
                    lastEmit = t;
                }
                if (e.IsMove) lastMove = t;
                body.Add(line);
            }

            var sb = new StringBuilder();
            Action<string> add = s => sb.Append(s).Append("\r\n");
            string note = "; Exported from AutoTask. Press Pause or Scroll Lock to stop.";
            const string dpi = "DllCall(\"SetThreadDpiAwarenessContext\", \"ptr\", -4, \"ptr\")";
            if (v2)
            {
                add("#Requires AutoHotkey v2.0");
                add("#SingleInstance Force");
                add(note);
                add(dpi);
                add("CoordMode \"Mouse\", \"Screen\"");
                add("SendMode \"Event\"");
                add("SetDefaultMouseSpeed 0");
                add("SetMouseDelay 0");
                add("SetKeyDelay 0, 0");
                add("Sleep 150");
            }
            else
            {
                add("#Requires AutoHotkey v1.1");
                add("#NoEnv");
                add("#SingleInstance Force");
                add(note);
                add(dpi);
                add("CoordMode, Mouse, Screen");
                add("SendMode, Event");
                add("SetDefaultMouseSpeed, 0");
                add("SetMouseDelay, 0");
                add("SetKeyDelay, 0, 0");
                add("Sleep, 150");
            }

            bool wrap = loops != 1;
            string indent = wrap ? "    " : "";
            if (wrap)
            {
                string head = loops == 0 ? "Loop" : (v2 ? "Loop " : "Loop, ") + loops.ToString(CultureInfo.InvariantCulture);
                if (v2) add(head + " {");
                else { add(head); add("{"); }
            }
            foreach (string l in body) add(indent + l);
            if (wrap) add("}");
            add("ExitApp");
            add("");
            add("Pause::ExitApp");
            add("ScrollLock::ExitApp");
            return sb.ToString();
        }

        // ---- Python export ----------------------------------------------------------------------------------------

        /// <summary>A Python script that replays the recording with the autotask module that ships inside AutoTask.</summary>
        public string ToPython(double speed, int loops)
        {
            var body = new List<string>();
            long lastEmit = 0;
            long lastMove = long.MinValue;
            for (int i = 0; i < Events.Count; i++)
            {
                var e = Events[i];
                long t = (long)(e.Time / speed);
                bool nextIsOther = i + 1 >= Events.Count || !Events[i + 1].IsMove;
                if (e.IsMove && t - lastMove < 25 && !nextIsOther) continue;
                string line = PyLine(e);
                if (line == null) continue;
                long wait = t - lastEmit;
                if (wait >= 10)
                {
                    body.Add("at.sleep(" + wait + ")");
                    lastEmit = t;
                }
                if (e.IsMove) lastMove = t;
                body.Add(line);
            }

            var sb = new StringBuilder();
            Action<string> add = s => sb.Append(s).Append("\r\n");
            add("# Exported from AutoTask. Press Pause or Scroll Lock to stop.");
            add("# Needs autotask.py, which AutoTask provides when it runs the script");
            add("# and copies next to the script when you save it.");
            add("import autotask as at");
            add("");
            add("");
            add("def play():");
            foreach (string l in body) add("    " + l);
            if (body.Count == 0) add("    pass");
            add("");
            add("");
            add("if __name__ == \"__main__\":");
            add("    at.sleep(150)");
            if (loops == 1) add("    play()");
            else
            {
                add(loops == 0 ? "    while True:" : "    for _ in range(" + loops.ToString(CultureInfo.InvariantCulture) + "):");
                add("        play()");
            }
            return sb.ToString();
        }

        static string PyLine(MacroEvent e)
        {
            switch (e.Msg)
            {
                case Native.WM_MOUSEMOVE: return "at.move(" + e.A + ", " + e.B + ")";
                case Native.WM_LBUTTONDOWN: return "at.down(\"left\", " + e.A + ", " + e.B + ")";
                case Native.WM_LBUTTONUP: return "at.up(\"left\", " + e.A + ", " + e.B + ")";
                case Native.WM_RBUTTONDOWN: return "at.down(\"right\", " + e.A + ", " + e.B + ")";
                case Native.WM_RBUTTONUP: return "at.up(\"right\", " + e.A + ", " + e.B + ")";
                case Native.WM_MBUTTONDOWN: return "at.down(\"middle\", " + e.A + ", " + e.B + ")";
                case Native.WM_MBUTTONUP: return "at.up(\"middle\", " + e.A + ", " + e.B + ")";
                case Native.WM_XBUTTONDOWN: return "at.down(\"" + (e.Data == 2 ? "x2" : "x1") + "\", " + e.A + ", " + e.B + ")";
                case Native.WM_XBUTTONUP: return "at.up(\"" + (e.Data == 2 ? "x2" : "x1") + "\", " + e.A + ", " + e.B + ")";
                case Native.WM_MOUSEWHEEL:
                    return "at.scroll(" + (e.Data / 120.0).ToString("0.###", CultureInfo.InvariantCulture) + ")";
                case Native.WM_MOUSEHWHEEL:
                    return "at.hscroll(" + (e.Data / 120.0).ToString("0.###", CultureInfo.InvariantCulture) + ")";
                case Native.WM_KEYDOWN:
                case Native.WM_KEYUP:
                {
                    if (!e.IsTagged && e.Vk == 0xA0) return null; // TinyTask's duplicate left Shift, skipped like playback does.
                    bool ext = e.IsTagged ? (e.Extra & 1) != 0 : Player.TinyTaskExtended(e.Vk);
                    return (e.Msg == Native.WM_KEYDOWN ? "at.key_down(" : "at.key_up(") + "0x" + e.Vk.ToString("X2") + ", 0x" + e.Scan.ToString("X2") + ", " + (ext ? "True" : "False") + ")";
                }
            }
            return null;
        }

        static string Quote(string s, bool v2) { return v2 ? "\"" + s + "\"" : s; }

        static string ClickLine(string args, bool v2) { return (v2 ? "Click " : "Click, ") + Quote(args, v2); }

        static string AhkLine(MacroEvent e, bool v2)
        {
            switch (e.Msg)
            {
                case Native.WM_MOUSEMOVE:
                    return (v2 ? "MouseMove " : "MouseMove, ") + e.A + ", " + e.B + ", 0";
                case Native.WM_LBUTTONDOWN: return ClickLine("Left Down", v2);
                case Native.WM_LBUTTONUP: return ClickLine("Left Up", v2);
                case Native.WM_RBUTTONDOWN: return ClickLine("Right Down", v2);
                case Native.WM_RBUTTONUP: return ClickLine("Right Up", v2);
                case Native.WM_MBUTTONDOWN: return ClickLine("Middle Down", v2);
                case Native.WM_MBUTTONUP: return ClickLine("Middle Up", v2);
                case Native.WM_XBUTTONDOWN: return ClickLine((e.Data == 2 ? "X2" : "X1") + " Down", v2);
                case Native.WM_XBUTTONUP: return ClickLine((e.Data == 2 ? "X2" : "X1") + " Up", v2);
                case Native.WM_MOUSEWHEEL:
                case Native.WM_MOUSEHWHEEL:
                {
                    int delta = e.Data;
                    int count = Math.Max(1, Math.Abs(delta) / 120);
                    string dir = e.Msg == Native.WM_MOUSEWHEEL ? (delta > 0 ? "WheelUp" : "WheelDown") : (delta > 0 ? "WheelRight" : "WheelLeft");
                    return ClickLine(dir + " " + count, v2);
                }
                case Native.WM_KEYDOWN:
                case Native.WM_KEYUP:
                {
                    bool ext = e.IsTagged ? (e.Extra & 1) != 0 : Player.TinyTaskExtended(e.Vk);
                    int sc = e.Scan | (ext ? 0x100 : 0);
                    string key = "{Blind}{vk" + e.Vk.ToString("X2") + "sc" + sc.ToString("X3") + (e.Msg == Native.WM_KEYDOWN ? " down}" : " up}");
                    return (v2 ? "Send " : "Send, ") + Quote(key, v2);
                }
            }
            return null;
        }
    }

    /// <summary>
    /// "Make EXE": copies this program and appends the macro to the copy, the same idea as TinyTask's compile feature.
    /// On start, a copy that finds the trailer plays its macro and exits.
    /// </summary>
    sealed class EmbeddedMacro
    {
        const string Magic = "ATMACRO1";
        const int FooterSize = 4 + 4 + 8 + 8;

        public List<MacroEvent> Events;
        public double Speed;
        public int Loops;

        public static void Build(string target, Recording rec, double speed, int loops)
        {
            string self = Assembly.GetEntryAssembly().Location;
            byte[] image = StripTrailer(File.ReadAllBytes(self));
            byte[] payload = Recording.ToBytes(rec.Events);
            using (var fs = new FileStream(target, FileMode.Create, FileAccess.Write))
            using (var w = new BinaryWriter(fs))
            {
                w.Write(image);
                w.Write(payload);
                w.Write(rec.Events.Count);
                w.Write(loops);
                w.Write(speed);
                w.Write(Encoding.ASCII.GetBytes(Magic));
            }
        }

        static byte[] StripTrailer(byte[] image)
        {
            int count;
            if (!HasFooter(image, out count)) return image;
            int keep = image.Length - FooterSize - count * MacroEvent.Size;
            var trimmed = new byte[keep];
            Array.Copy(image, trimmed, keep);
            return trimmed;
        }

        static bool HasFooter(byte[] image, out int count)
        {
            count = 0;
            if (image.Length < FooterSize) return false;
            string tail = Encoding.ASCII.GetString(image, image.Length - 8, 8);
            if (tail != Magic) return false;
            count = BitConverter.ToInt32(image, image.Length - FooterSize);
            return count > 0 && image.Length >= FooterSize + (long)count * MacroEvent.Size;
        }

        public static EmbeddedMacro TryReadFrom(string exePath)
        {
            byte[] image = File.ReadAllBytes(exePath);
            int count;
            if (!HasFooter(image, out count)) return null;
            int footerStart = image.Length - FooterSize;
            return new EmbeddedMacro
            {
                Events = Recording.FromBytes(image, footerStart - count * MacroEvent.Size, count * MacroEvent.Size),
                Loops = BitConverter.ToInt32(image, footerStart + 4),
                Speed = BitConverter.ToDouble(image, footerStart + 8)
            };
        }
    }
}
