using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AutoTask
{
    sealed class AhkExe
    {
        public string Path64, Path32, Version;
        public string Best(bool want32)
        {
            if (want32) return Path32 ?? Path64;
            return (Environment.Is64BitOperatingSystem ? Path64 : null) ?? Path32 ?? Path64;
        }
    }

    sealed class Detection
    {
        public int Major;       // 1 or 2 for AutoHotkey, 3 for Python, or 0 when undecided
        public int Likely;      // best guess when Major is 0
        public bool Want32;
        public string Reason = "";
    }

    /// <summary>Finds installed AutoHotkey interpreters and works out which one a script needs.</summary>
    sealed class AhkInstall
    {
        public AhkExe V1, V2;
        public string IdentifyInclude;

        static IEnumerable<string> Roots()
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
                {
                    string dir = null;
                    try
                    {
                        using (var b = RegistryKey.OpenBaseKey(hive, view))
                        using (var k = b.OpenSubKey(@"SOFTWARE\AutoHotkey"))
                            if (k != null) dir = k.GetValue("InstallDir") as string;
                    }
                    catch (Exception) { }
                    if (!string.IsNullOrEmpty(dir)) yield return dir;
                }
            }
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AutoHotkey");
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\AutoHotkey");
            yield return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AutoHotkey");
        }

        static string FileVersion(string path)
        {
            try
            {
                var v = FileVersionInfo.GetVersionInfo(path).FileVersion;
                return v == null ? "" : v.Replace(", ", ".").Trim();
            }
            catch (Exception) { return ""; }
        }

        static int MajorOf(string version)
        {
            var m = Regex.Match(version ?? "", @"^\d+");
            return m.Success ? int.Parse(m.Value, CultureInfo.InvariantCulture) : 0;
        }

        static Version Parse(string s)
        {
            var m = Regex.Match(s ?? "", @"\d+(\.\d+){1,3}");
            Version v;
            return m.Success && Version.TryParse(m.Value, out v) ? v : new Version(0, 0);
        }

        static string Existing(string dir, params string[] names)
        {
            foreach (var n in names)
            {
                string p = Path.Combine(dir, n);
                if (File.Exists(p)) return p;
            }
            return null;
        }

        static AhkExe Consider(AhkExe best, string dir, string[] names64, string[] names32, int major)
        {
            string p64 = Existing(dir, names64), p32 = Existing(dir, names32);
            string any = p64 ?? p32;
            if (any == null) return best;
            string v = FileVersion(any);
            if (MajorOf(v) != major) return best;
            if (best != null && Parse(best.Version) >= Parse(v)) return best;
            return new AhkExe { Path64 = p64, Path32 = p32, Version = v };
        }

        public static AhkInstall Locate(string v1Override, string v2Override)
        {
            var result = new AhkInstall();
            string[] v1x64 = { "AutoHotkeyU64.exe" }, v1x32 = { "AutoHotkeyU32.exe", "AutoHotkeyA32.exe", "AutoHotkey.exe" };
            string[] v2x64 = { "AutoHotkey64.exe" }, v2x32 = { "AutoHotkey32.exe", "AutoHotkey.exe" };
            foreach (string root in Roots().Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(root)) continue;
                var dirs = new List<string> { root };
                try { dirs.AddRange(Directory.GetDirectories(root, "v*")); } catch (Exception) { }
                foreach (string dir in dirs)
                {
                    result.V1 = Consider(result.V1, dir, v1x64, v1x32, 1);
                    result.V2 = Consider(result.V2, dir, v2x64, v2x32, 2);
                }
                string inc = Path.Combine(root, @"UX\inc\identify.ahk");
                if (result.IdentifyInclude == null && File.Exists(inc)) result.IdentifyInclude = inc;
            }
            if (File.Exists(v1Override)) result.V1 = new AhkExe { Path64 = v1Override, Path32 = v1Override, Version = FileVersion(v1Override) };
            if (File.Exists(v2Override)) result.V2 = new AhkExe { Path64 = v2Override, Path32 = v2Override, Version = FileVersion(v2Override) };
            return result;
        }

        public AhkExe ForMajor(int major) { return major == 1 ? V1 : major == 2 ? V2 : null; }

        // ---- Version detection, in the same order as AutoHotkey Dash's launcher ---------------------------------------

        public Detection Detect(string code)
        {
            string text = code.Replace("\r\n", "\n");
            var fromRequires = FromRequires(text);
            if (fromRequires != null) return fromRequires;
            return FromDashIdentify(code) ?? FromHeuristics(text);
        }

        // Port of launcher.ahk's #Requires handling.
        static Detection FromRequires(string text)
        {
            var m = Regex.Match(text, @"^[ \t]*#Requires[ \t]+AutoHotkey[ \t]+([^;\n]*?)[ \t]*(?:;[ \t]*prefer[ \t]+([^;\n.]+))?(?:$|;)",
                RegexOptions.IgnoreCase | RegexOptions.Multiline);
            if (!m.Success) return null;
            var d = new Detection { Reason = "#Requires directive" };
            foreach (string token in Regex.Split(m.Groups[1].Value, @"[\s,]+"))
            {
                if (token.Equals("32-bit", StringComparison.OrdinalIgnoreCase)) { d.Want32 = true; continue; }
                if (token.Equals("64-bit", StringComparison.OrdinalIgnoreCase)) continue;
                var v = Regex.Match(token, @"^(?<op>[<>=]*)v?(?<major>\d+)\b", RegexOptions.IgnoreCase);
                if (v.Success && !v.Groups["op"].Value.StartsWith("<") && d.Major == 0)
                    d.Major = int.Parse(v.Groups["major"].Value, CultureInfo.InvariantCulture);
            }
            return d.Major == 0 ? null : d;
        }

        // Runs Dash's own IdentifyBySyntax from the installed AutoHotkey. Its launcher's /Which switch can't be used:
        // in v2.0.30 it stops with a modal error dialog on any script it cannot classify.
        Detection FromDashIdentify(string code)
        {
            if (IdentifyInclude == null || V2 == null) return null;
            string exe = V2.Best(false);
            if (exe == null) return null;
            try
            {
                string dir = Path.Combine(Path.GetTempPath(), "AutoTask");
                Directory.CreateDirectory(dir);
                string target = Path.Combine(dir, "detect-" + Process.GetCurrentProcess().Id + ".txt");
                File.WriteAllText(target, code, new UTF8Encoding(true));
                string helper = Path.Combine(dir, "detect.ahk");
                File.WriteAllText(helper,
                    "#Requires AutoHotkey v2.0\r\n#NoTrayIcon\r\n#SingleInstance Off\r\n" +
                    "#Include \"" + IdentifyInclude + "\"\r\n" +
                    "try {\r\n    i := IdentifyBySyntax(FileRead(A_Args[1], \"UTF-8\"))\r\n" +
                    "    FileAppend(i.v \"`n\" i.r \"`n\", \"*\", \"UTF-8-RAW\")\r\n" +
                    "} catch as e {\r\n    FileAppend(\"-1`n\" e.Message \"`n\", \"*\", \"UTF-8-RAW\")\r\n}\r\nExitApp 0\r\n",
                    new UTF8Encoding(true));

                var psi = new ProcessStartInfo(exe, "/ErrorStdOut=UTF-8 \"" + helper + "\" \"" + target + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                using (var p = Process.Start(psi))
                {
                    p.ErrorDataReceived += (s, e) => { };
                    p.BeginErrorReadLine();
                    var read = p.StandardOutput.ReadToEndAsync();
                    if (!p.WaitForExit(5000))
                    {
                        try { p.Kill(); } catch (Exception) { }
                        return null;
                    }
                    if (!read.Wait(1000)) return null;
                    string[] lines = read.Result.Split('\n');
                    int v;
                    if (lines.Length < 2 || !int.TryParse(lines[0].Trim(), out v) || v < 0) return null;
                    string why = lines[1].Trim();
                    var d = new Detection { Major = v, Reason = "syntax" };
                    if (v == 0)
                    {
                        if (why.StartsWith("v1 ")) d.Likely = 1;
                        else if (why.StartsWith("v2 ")) d.Likely = 2;
                    }
                    return d;
                }
            }
            catch (Exception) { return null; }
        }

        static readonly Regex[] V2Signs =
        {
            new Regex(@"^\s*#HotIf\b", RegexOptions.IgnoreCase | RegexOptions.Multiline),
            new Regex(@"=>"),
            new Regex(@"^\s*(MsgBox|Send|Sleep|Click|Run|ToolTip)\s*\(", RegexOptions.IgnoreCase | RegexOptions.Multiline),
            new Regex(@"^\s*(MsgBox|Send|ToolTip)\s+""", RegexOptions.IgnoreCase | RegexOptions.Multiline),
            new Regex(@"\bclass\s+\w+\s+extends\b", RegexOptions.IgnoreCase),
        };

        static readonly Regex[] V1Signs =
        {
            new Regex(@"^\s*#(NoEnv|If|IfWinActive|Persistent|MaxThreadsPerHotkey\s*,)\b", RegexOptions.IgnoreCase | RegexOptions.Multiline),
            new Regex(@"^\s*\w+\s*,\s*\S", RegexOptions.Multiline),
            new Regex(@"^\s*(SetBatchLines|StringReplace|IfWinExist|IfWinActive|EnvGet)\b", RegexOptions.IgnoreCase | RegexOptions.Multiline),
            new Regex(@"^\s*\w+\s*=\s*[^=\s]", RegexOptions.Multiline),
            new Regex(@"^\s*(Send|MsgBox)\s+[^""(\s:=]", RegexOptions.IgnoreCase | RegexOptions.Multiline),
        };

        // Fallback for machines without AutoHotkey Dash: only answers when every clue agrees.
        static Detection FromHeuristics(string text)
        {
            string stripped = Regex.Replace(text, @"(^|\s);.*$", "", RegexOptions.Multiline);
            int v1 = V1Signs.Count(r => r.IsMatch(stripped)), v2 = V2Signs.Count(r => r.IsMatch(stripped));
            var d = new Detection { Reason = "syntax" };
            if (v1 > 0 && v2 == 0) d.Major = 1;
            else if (v2 > 0 && v1 == 0) d.Major = 2;
            else if (v1 > v2) d.Likely = 1;
            else if (v2 > v1) d.Likely = 2;
            return d;
        }
    }

    /// <summary>Runs one AutoHotkey script at a time and streams its output.</summary>
    sealed class ScriptHost
    {
        Process proc;

        public Action<string> OutputLine;
        public Action<int> Exited;

        public bool IsRunning
        {
            get
            {
                var p = proc;
                try { return p != null && !p.HasExited; } catch (Exception) { return false; }
            }
        }

        public void Start(string exe, string version, string scriptPath)
        {
            string errFlag = new Version(1, 1, 33) <= ParseVersion(version) ? "/ErrorStdOut=UTF-8" : "/ErrorStdOut";
            StartProcess(exe, errFlag + " \"" + scriptPath + "\"", scriptPath, null);
        }

        /// <summary>Runs a Python script with the autotask module on its path and UTF-8 output.</summary>
        public void StartPython(PythonInstall py, string scriptPath, string moduleDir)
        {
            var env = new Dictionary<string, string>
            {
                { "PYTHONIOENCODING", "utf-8" },
                { "PYTHONUTF8", "1" },
                { "PYTHONUNBUFFERED", "1" }
            };
            string existing = Environment.GetEnvironmentVariable("PYTHONPATH");
            env["PYTHONPATH"] = string.IsNullOrEmpty(existing) ? moduleDir : moduleDir + ";" + existing;
            StartProcess(py.Exe, py.Arguments(scriptPath), scriptPath, env);
        }

        void StartProcess(string exe, string args, string scriptPath, Dictionary<string, string> env)
        {
            Stop();
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(scriptPath),
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            if (env != null) foreach (var kv in env) psi.EnvironmentVariables[kv.Key] = kv.Value;
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            DataReceivedEventHandler onData = (s, e) =>
            {
                var cb = OutputLine;
                if (e.Data != null && cb != null) cb(e.Data);
            };
            p.OutputDataReceived += onData;
            p.ErrorDataReceived += onData;
            p.Exited += (s, e) =>
            {
                int code = 0;
                try { code = p.ExitCode; } catch (Exception) { }
                if (ReferenceEquals(proc, p))
                {
                    proc = null;
                    var cb = Exited;
                    if (cb != null) cb(code);
                }
            };
            p.Start();
            proc = p;
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
        }

        static Version ParseVersion(string s)
        {
            var m = Regex.Match(s ?? "", @"\d+\.\d+(\.\d+)?");
            Version v;
            return m.Success && Version.TryParse(m.Value, out v) ? v : new Version(0, 0);
        }

        public void Stop()
        {
            var p = proc;
            proc = null;
            if (p == null) return;
            try { if (!p.HasExited) { p.Kill(); p.WaitForExit(1000); } } catch (Exception) { }
        }
    }
}
