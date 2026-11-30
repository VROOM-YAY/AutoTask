using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace AutoTask
{
    /// <summary>Finds a real Python interpreter (never the Microsoft Store stub) and prepares the autotask helper module.</summary>
    sealed class PythonInstall
    {
        public const int Major = 3; // Detection.Major value used for Python scripts.

        public string Exe;
        public string Version;

        static bool IsStoreStub(string path)
        {
            return path.IndexOf(@"\Microsoft\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static IEnumerable<string> Candidates()
        {
            // Registered installs (PEP 514), newest first.
            var found = new List<KeyValuePair<Version, string>>();
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                {
                    try
                    {
                        using (var b = RegistryKey.OpenBaseKey(hive, view))
                        using (var core = b.OpenSubKey(@"SOFTWARE\Python\PythonCore"))
                        {
                            if (core == null) continue;
                            foreach (string tag in core.GetSubKeyNames())
                            {
                                using (var ip = core.OpenSubKey(tag + @"\InstallPath"))
                                {
                                    if (ip == null) continue;
                                    string exe = ip.GetValue("ExecutablePath") as string;
                                    string dir = ip.GetValue("") as string;
                                    if (string.IsNullOrEmpty(exe) && !string.IsNullOrEmpty(dir)) exe = Path.Combine(dir, "python.exe");
                                    var m = Regex.Match(tag, @"^\d+\.\d+");
                                    Version v;
                                    if (!string.IsNullOrEmpty(exe) && m.Success && System.Version.TryParse(m.Value, out v))
                                        found.Add(new KeyValuePair<Version, string>(v, exe));
                                }
                            }
                        }
                    }
                    catch (Exception) { }
                }
            }
            foreach (var kv in found.OrderByDescending(k => k.Key)) yield return kv.Value;

            // The py launcher picks the newest install itself.
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "py.exe");
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Python\Launcher\py.exe");

            // Anything on PATH.
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                if (dir.Trim().Length == 0) continue;
                string p;
                try { p = Path.Combine(dir.Trim(), "python.exe"); } catch (ArgumentException) { continue; }
                yield return p;
            }
        }

        public static PythonInstall Locate(string overridePath)
        {
            var list = new List<string>();
            if (!string.IsNullOrEmpty(overridePath)) list.Add(overridePath);
            list.AddRange(Candidates());
            foreach (string exe in list.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (!File.Exists(exe) || IsStoreStub(exe)) continue;
                }
                catch (Exception) { continue; }
                string v = QueryVersion(exe);
                if (v != null) return new PythonInstall { Exe = exe, Version = v };
            }
            return null;
        }

        static string QueryVersion(string exe)
        {
            try
            {
                var psi = new ProcessStartInfo(exe, (IsLauncher(exe) ? "-3 " : "") + "--version")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (var p = Process.Start(psi))
                {
                    var outRead = p.StandardOutput.ReadToEndAsync();
                    var errRead = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(5000)) { try { p.Kill(); } catch (Exception) { } return null; }
                    string text = (outRead.Result ?? "") + (errRead.Result ?? "");
                    var m = Regex.Match(text, @"Python\s+(3\.\d+(\.\d+)?)");
                    return m.Success ? m.Groups[1].Value : null;
                }
            }
            catch (Exception) { return null; }
        }

        static bool IsLauncher(string exe)
        {
            return Path.GetFileName(exe).Equals("py.exe", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Command-line arguments that run the script unbuffered, so output streams live into AutoTask.</summary>
        public string Arguments(string scriptPath)
        {
            return (IsLauncher(Exe) ? "-3 " : "") + "-u \"" + scriptPath + "\"";
        }

        // ---- Detection ------------------------------------------------------------------------------------------------

        static readonly Regex[] Signs =
        {
            new Regex(@"^[ \t]*import[ \t]+[A-Za-z_][\w.]*([ \t]+as[ \t]+\w+)?[ \t]*(,[ \t]*[\w.]+)*[ \t]*(#.*)?$", RegexOptions.Multiline),
            new Regex(@"^[ \t]*from[ \t]+[\w.]+[ \t]+import[ \t]+", RegexOptions.Multiline),
            new Regex(@"^[ \t]*(async[ \t]+)?def[ \t]+\w+[ \t]*\(.*\)[ \t]*(->.*)?:[ \t]*(#.*)?$", RegexOptions.Multiline),
            new Regex(@"^[ \t]*if[ \t]+__name__[ \t]*==", RegexOptions.Multiline),
            new Regex(@"^[ \t]*(for|while)[ \t].*:[ \t]*(#.*)?$", RegexOptions.Multiline),
            new Regex(@"^[ \t]*print\(", RegexOptions.Multiline),
        };

        /// <summary>True when a script is clearly Python. AutoHotkey's #Requires always wins.</summary>
        public static bool LooksLikePython(string code, string path)
        {
            code = code.Replace("\r\n", "\n").Replace('\r', '\n'); // Multiline "$" only matches before "\n".
            if (Regex.IsMatch(code, @"^[ \t]*#Requires[ \t]+AutoHotkey", RegexOptions.IgnoreCase | RegexOptions.Multiline)) return false;
            if (path != null)
            {
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if (ext == ".py" || ext == ".pyw") return true;
                if (ext == ".ahk" || ext == ".ahk1" || ext == ".ahk2") return false;
            }
            int strong = 0;
            for (int i = 0; i < 4; i++) if (Signs[i].IsMatch(code)) strong++;
            int weak = 0;
            for (int i = 4; i < Signs.Length; i++) if (Signs[i].IsMatch(code)) weak++;
            // AutoHotkey never has "import x" or "def f():" lines, so one strong sign is enough.
            return strong > 0 || weak >= 2;
        }

        // ---- The autotask helper module -------------------------------------------------------------------------------

        public static string ModuleSource()
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("AutoTask.autotask.py"))
            using (var r = new StreamReader(s, Encoding.UTF8))
                return r.ReadToEnd();
        }

        /// <summary>Writes autotask.py to AutoTask's temp folder and returns that folder, for PYTHONPATH.</summary>
        public static string PrepareModuleDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), @"AutoTask\python");
            Directory.CreateDirectory(dir);
            string target = Path.Combine(dir, "autotask.py");
            string source = ModuleSource();
            if (!File.Exists(target) || File.ReadAllText(target, Encoding.UTF8) != source)
                File.WriteAllText(target, source, new UTF8Encoding(false));
            return dir;
        }

        /// <summary>Copies autotask.py next to a saved script that imports it, so it also runs outside AutoTask.</summary>
        public static bool PlaceModuleNextTo(string scriptPath, string code)
        {
            if (!Regex.IsMatch(code, @"^[ \t]*(import[ \t]+autotask|from[ \t]+autotask[ \t]+import)\b", RegexOptions.Multiline)) return false;
            string target = Path.Combine(Path.GetDirectoryName(scriptPath), "autotask.py");
            if (File.Exists(target)) return false;
            File.WriteAllText(target, ModuleSource(), new UTF8Encoding(false));
            return true;
        }
    }
}
