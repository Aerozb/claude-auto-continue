using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

internal static class LauncherTests
{
    private static readonly List<Dictionary<string, object>> Results = new List<Dictionary<string, object>>();
    private static readonly List<Process> OwnedProcesses = new List<Process>();
    private static string launcherSource;
    private static string fixtureSource;
    private static string runRoot;
    private static string reportDirectory;
    private static MethodInfo quoteMethod;
    private static MethodInfo buildMethod;
    private static MethodInfo synchronousMethod;
    private static int caseNumber;
    private static int failures;
    private static int fixtureCount;
    private static readonly DateTime StartedUtc = DateTime.UtcNow;

    private static int Main(string[] args)
    {
        if (args.Length != 4) { Console.Error.WriteLine("Expected launcher, fixture, private run root, report directory."); return 2; }
        launcherSource = Path.GetFullPath(args[0]);
        fixtureSource = Path.GetFullPath(args[1]);
        runRoot = Path.GetFullPath(args[2]);
        reportDirectory = Path.GetFullPath(args[3]);
        try
        {
            Directory.CreateDirectory(runRoot);
            Directory.CreateDirectory(reportDirectory);
            Assembly assembly = Assembly.Load(File.ReadAllBytes(launcherSource));
            Type type = assembly.GetType("AutoContinueLauncher.Program", true);
            quoteMethod = type.GetMethod("QuoteArgument", BindingFlags.NonPublic | BindingFlags.Static);
            buildMethod = type.GetMethod("BuildArgumentString", BindingFlags.NonPublic | BindingFlags.Static);
            synchronousMethod = type.GetMethod("IsSynchronousInvocation", BindingFlags.NonPublic | BindingFlags.Static);
            Run("launcher metadata and no companion config", delegate
            {
                Assert(assembly.EntryPoint.DeclaringType.FullName == "AutoContinueLauncher.Program", "entry point");
                Assert(assembly.GetName().Version.ToString() == "2.3.0.0", "version");
                object[] attributes = assembly.GetCustomAttributes(typeof(System.Runtime.Versioning.TargetFrameworkAttribute), false);
                Assert(attributes.Length == 1 && ((System.Runtime.Versioning.TargetFrameworkAttribute)attributes[0]).FrameworkName == ".NETFramework,Version=v4.8", "real Framework target");
                Assert(quoteMethod != null && buildMethod != null && synchronousMethod != null, "testable quoting and dispatch helpers");
                Assert(!File.Exists(launcherSource + ".config"), "fixture launcher must run without root config");
                Assert(Array.IndexOf(assembly.GetManifestResourceNames(), "AutoContinue.ico") >= 0, "embedded launcher ICO");
            });
            Run("exact empty and trailing-backslash quoting", delegate
            {
                Assert(Quote("") == "\"\"", "empty argument");
                Assert(Quote("a b") == "\"a b\"", "space argument");
                Assert(Quote("C:\\末尾\\") == "\"C:\\末尾\\\\\"", "trailing slash doubles before closing quote");
                Assert(Quote("\"") == "\"\\\"\"", "literal quote");
                Assert((string)buildMethod.Invoke(null, new object[] { new string[0] }) == "", "empty argv");
            });
            Run("Windows native argv oracle for deterministic edge cases", delegate { CheckQuoting(EdgeCases()); });
            Run("Windows native argv oracle for 256 seeded strings", delegate { CheckQuoting(RandomCases(256)); });
            Run("dispatch exactness and helper position", delegate
            {
                Assert(!IsSynchronous(new string[0]), "ordinary open detaches");
                Assert(!IsSynchronous(new string[] { "--show", "--tray" }), "show/tray detach");
                Assert(!IsSynchronous(new string[] { "prefix", "--helper" }), "helper only in first position");
                Assert(!IsSynchronous(new string[] { "--PAUSE", "--pause-extra" }), "no case or prefix expansion");
                Assert(IsSynchronous(new string[] { "--helper" }), "malformed helper still propagates result");
                foreach (string command in new string[] { "--start", "--pause", "--toggle", "--check", "--exit" })
                    Assert(IsSynchronous(new string[] { "--show", command }), "control waits: " + command);
            });

            Run("shared runtime stages full content and isolates machines", delegate
            {
                MethodInfo stage = type.GetMethod("StageRuntime", BindingFlags.NonPublic | BindingFlags.Static);
                Assert(stage != null, "runtime staging entry");
                string source = Path.Combine(runRoot, "runtime-source");
                Directory.CreateDirectory(source);
                string executable = Path.Combine(source, "AutoContinue.exe");
                File.Copy(fixtureSource, executable);
                File.WriteAllText(executable + ".config", "<configuration/>");
                File.WriteAllText(Path.Combine(source, "THIRD-PARTY-NOTICES.txt"), "测试许可");
                string cacheA = Path.Combine(runRoot, "machine-a");
                string cacheB = Path.Combine(runRoot, "machine-b");
                string a = (string)stage.Invoke(null, new object[] { executable, cacheA });
                string a2 = (string)stage.Invoke(null, new object[] { executable, cacheA });
                string b = (string)stage.Invoke(null, new object[] { executable, cacheB });
                Assert(a == a2 && a != b, "repeat uses same content and another machine gets separate files");
                Assert(File.Exists(a + ".config") && File.Exists(Path.Combine(Path.GetDirectoryName(a), "THIRD-PARTY-NOTICES.txt")), "runtime companions staged");
                Assert(new FileInfo(a).Length == new FileInfo(executable).Length, "complete executable");
                File.WriteAllText(executable + ".config", "<configuration><startup/></configuration>");
                string updated = (string)stage.Invoke(null, new object[] { executable, cacheA });
                Assert(updated != a && File.Exists(a), "content update creates new version without replacing a running old one");
                Assert(Directory.GetDirectories(cacheA, ".staging-*").Length == 0, "atomic staging leaves no scratch");
                File.WriteAllText(updated, "corrupted cache");
                bool detected = false;
                try { stage.Invoke(null, new object[] { executable, cacheA }); }
                catch (TargetInvocationException error) { detected = error.InnerException is IOException; }
                Assert(detected, "modified cache never starts silently");
            });

            RunForward("ordinary launch exits while target is held", new string[0], false, 19);
            RunForward("show exits while target is held", new string[] { "--show" }, false, 19);
            RunForward("tray exits while target is held", new string[] { "--tray" }, false, 19);
            RunForward("show plus tray remains asynchronous", new string[] { "--show", "--tray" }, false, 19);
            RunForward("pause waits and returns zero", new string[] { "--pause" }, true, 0);
            RunForward("exit preserves nonzero child result", new string[] { "--exit" }, true, 23);
            RunForward("check waits and returns zero", new string[] { "--check" }, true, 0);
            RunForward("first start keeps launcher until target ends", new string[] { "--start" }, true, 37);
            RunForward("first toggle keeps launcher until target ends", new string[] { "--toggle" }, true, 41);
            RunForward("mixed show and pause follows control semantics", new string[] { "--show", "--tray", "--pause" }, true, 0);
            RunForward("helper forwards both protocol paths and status", new string[] { "--helper", "C:\\请求 目录\\输入.json", "C:\\响应 目录\\输出.json" }, true, 17);
            RunForward("malformed helper is forwarded without repair", new string[] { "--helper" }, true, 2);
            RunForward("helper preserves signed exit result", new string[] { "--helper", "in", "out" }, true, -17);
            RunForward("helper outside first position is not reinterpreted", new string[] { "prefix", "--helper" }, false, 19);
            RunForward("case-sensitive switch behavior matches application", new string[] { "--PAUSE" }, false, 19);
            RunForward("empty quotes Unicode and metacharacters survive real process hop", Prefix("--pause", EdgeCases()), true, 0);
            RunForward("128 random argv entries survive real process hop", Prefix("--helper", RandomCases(128)), true, 0);

            RunFailure("missing target normal open reports error without test dialog", new string[0], 0, 2);
            RunFailure("missing target control reports nonzero", new string[] { "--pause" }, 0, 2);
            RunFailure("invalid executable reports launch failure", new string[] { "--check" }, 1, 3);
            RunFailure("directory named exe is not treated as executable", new string[] { "--helper" }, 2, 2);
            RunFailure("working directory and PATH decoys are ignored", new string[] { "--pause" }, 3, 2);
        }
        catch (Exception ex) { Record("test harness", false, ex.ToString()); }
        finally
        {
            // Every object is either returned by our own Start or adopted only
            // after matching a private fixture's exact path and creation time.
            foreach (Process process in OwnedProcesses)
            {
                try { if (!process.HasExited) { process.Kill(); process.WaitForExit(5000); } }
                catch (Exception ex) { Record("owned process cleanup", false, ex.Message); }
            }
        }

        int remaining = 0;
        foreach (Process process in OwnedProcesses)
        {
            try { if (!process.HasExited) remaining++; }
            catch (InvalidOperationException) { }
            process.Dispose();
        }
        Record("all owned fixture and launcher processes exited", remaining == 0, "remaining=" + remaining);
        try { WriteReports(remaining); }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        return failures == 0 ? 0 : 1;
    }

    private static void RunForward(string name, string[] arguments, bool synchronous, int targetExit)
    {
        Run(name, delegate
        {
            string root = NewCase();
            string application = Path.Combine(root, "app", "AutoContinue.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(application));
            File.Copy(fixtureSource, application);
            string report = Path.Combine(root, "fixture.json");
            string release = Path.Combine(root, "release.signal");
            Process launcher = null;
            Process fixture = null;
            try
            {
                launcher = Start(root, arguments, report, release, targetExit, null);
                WaitForFile(report + ".ready", launcher, 10000);
                Dictionary<string, object> snapshot = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(report, Encoding.UTF8));
                int pid = Convert.ToInt32(snapshot["Pid"], CultureInfo.InvariantCulture);
                long ticks = Convert.ToInt64(snapshot["StartTimeUtcTicks"], CultureInfo.InvariantCulture);
                Assert((bool)snapshot["PrivateFixture"], "private fixture marker");
                Assert(PathEquals((string)snapshot["Executable"], application), "fixture executed from own app directory");
                fixture = Process.GetProcessById(pid);
                if (!PathEquals(fixture.MainModule.FileName, application) || fixture.StartTime.ToUniversalTime().Ticks != ticks)
                {
                    fixture.Dispose(); fixture = null;
                    throw new InvalidOperationException("Fixture identity mismatch; process not adopted.");
                }
                OwnedProcesses.Add(fixture);
                // GetProcessById normally reopens a process on demand. Pin its
                // native handle while the fixture is held alive so ExitCode is
                // still available after this non-child Process object exits.
                Assert(fixture.Handle != IntPtr.Zero, "fixture process handle");
                fixtureCount++;
                Assert(PathEquals((string)snapshot["WorkingDirectory"], Path.GetDirectoryName(application)), "application working directory ignores caller cwd");
                System.Collections.IList actual = (System.Collections.IList)snapshot["Arguments"];
                Assert(actual.Count == arguments.Length, "argument count");
                for (int i = 0; i < arguments.Length; i++)
                    Assert(String.Equals((string)actual[i], arguments[i], StringComparison.Ordinal), "argv[" + i + "] byte/character sequence");
                Assert(!File.Exists(Path.Combine(root, "AutoContinue.exe.config")), "no root runtime config");
                if (synchronous)
                    Assert(!launcher.WaitForExit(250), "launcher must remain until held target is released");
                else
                {
                    Assert(launcher.WaitForExit(5000), "ordinary launcher exits before target release");
                    Assert(launcher.ExitCode == 0 && !fixture.HasExited, "detached target stays running");
                }
                File.WriteAllText(release, "release", new UTF8Encoding(false));
                Assert(fixture.WaitForExit(5000), "fixture exits after release");
                Assert(fixture.ExitCode == targetExit, "fixture's chosen exit code");
                Assert(launcher.WaitForExit(5000), "launcher completes");
                Assert(launcher.ExitCode == (synchronous ? targetExit : 0), "launcher preserves invocation semantics");
                Assert(launcher.StandardError.ReadToEnd().Length == 0, "no launcher error on successful transport");
            }
            finally
            {
                File.WriteAllText(release, "release", new UTF8Encoding(false));
                if (fixture != null) fixture.WaitForExit(3000);
                if (launcher != null) launcher.WaitForExit(3000);
            }
        });
    }

    private static void RunFailure(string name, string[] arguments, int kind, int expectedExit)
    {
        Run(name, delegate
        {
            string root = NewCase();
            string application = Path.Combine(root, "app", "AutoContinue.exe");
            if (kind == 1)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(application));
                File.WriteAllText(application, "This is a private invalid executable fixture.", new UTF8Encoding(false));
            }
            else if (kind == 2) Directory.CreateDirectory(application);
            string decoy = null;
            if (kind == 3)
            {
                decoy = Path.Combine(root, "无关 cwd PATH");
                Directory.CreateDirectory(Path.Combine(decoy, "app"));
                File.Copy(fixtureSource, Path.Combine(decoy, "AutoContinue.exe"));
                File.Copy(fixtureSource, Path.Combine(decoy, "app", "AutoContinue.exe"));
            }
            string report = Path.Combine(root, "fixture.json");
            string release = Path.Combine(root, "release.signal");
            Process process = Start(root, arguments, report, release, 0, decoy);
            Assert(process.WaitForExit(10000), "failure must return without a modal test dialog");
            string error = process.StandardError.ReadToEnd();
            Assert(process.ExitCode == expectedExit, "nonzero launcher-specific error status");
            Assert(error.Contains("AutoContinue") && error.Contains("app") && error.Length > 40, "friendly error includes expected target and guidance");
            Assert(!File.Exists(report), "no unrelated cwd/PATH target launched");
        });
    }

    private static Process Start(string root, string[] arguments, string report, string release, int exitCode, string decoy)
    {
        string caller = decoy ?? Path.Combine(root, "无关 当前目录");
        Directory.CreateDirectory(caller);
        ProcessStartInfo start = new ProcessStartInfo();
        start.FileName = Path.Combine(root, "AutoContinue.exe");
        start.Arguments = EncodeArguments(arguments);
        start.WorkingDirectory = caller;
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.ErrorDialog = false;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.StandardErrorEncoding = Encoding.UTF8;
        start.EnvironmentVariables["AC_LAUNCHER_FIXTURE_REPORT"] = report;
        start.EnvironmentVariables["AC_LAUNCHER_FIXTURE_RELEASE"] = release;
        start.EnvironmentVariables["AC_LAUNCHER_FIXTURE_EXIT"] = exitCode.ToString(CultureInfo.InvariantCulture);
        if (decoy != null) start.EnvironmentVariables["PATH"] = decoy;
        Process process = Process.Start(start);
        if (process == null) throw new InvalidOperationException("Test launcher process not created.");
        OwnedProcesses.Add(process);
        return process;
    }

    private static string NewCase()
    {
        string root = Path.Combine(runRoot, (++caseNumber).ToString("D2", CultureInfo.InvariantCulture) + " 中文 空格");
        string full = Path.GetFullPath(root);
        Assert(full.StartsWith(runRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "test directory boundary");
        Directory.CreateDirectory(full);
        File.Copy(launcherSource, Path.Combine(full, "AutoContinue.exe"));
        return full;
    }

    private static void WaitForFile(string path, Process launcher, int milliseconds)
    {
        Stopwatch clock = Stopwatch.StartNew();
        while (!File.Exists(path))
        {
            if (clock.ElapsedMilliseconds > milliseconds) throw new InvalidOperationException("Private fixture readiness timed out.");
            if (launcher.HasExited && launcher.ExitCode != 0) throw new InvalidOperationException("Launcher failed before fixture readiness: " + launcher.ExitCode);
            Thread.Sleep(15);
        }
    }

    private static void CheckQuoting(string[] arguments)
    {
        string commandLine = "oracle.exe " + (string)buildMethod.Invoke(null, new object[] { arguments });
        int count;
        IntPtr vector = CommandLineToArgvW(commandLine, out count);
        if (vector == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        try
        {
            Assert(count == arguments.Length + 1, "native argv count");
            for (int i = 0; i < arguments.Length; i++)
            {
                string value = Marshal.PtrToStringUni(Marshal.ReadIntPtr(vector, (i + 1) * IntPtr.Size));
                Assert(String.Equals(value, arguments[i], StringComparison.Ordinal), "native oracle argument " + i);
            }
        }
        finally { LocalFree(vector); }
    }

    private static string[] EdgeCases()
    {
        return new string[] { "", "plain", "two words", "中文 😀", "\"", "\"\"", "a\"b", "a\\\"b", "a\\\\\"b", "\\", "\\\\", "C:\\资料 目录\\末尾\\", "\\\\server\\share\\folder\\", "\t", "line one\r\nline two", "%TEMP%", "!name!", "& echo NOT_A_COMMAND", "a|b>c<d", "^()=;", "", "尾部空格 ", " 前导空格", "NBSP\u00a0value" };
    }

    private static string[] RandomCases(int count)
    {
        Random random = new Random(915240);
        string[] alphabet = new string[] { "a", "Z", "中", "😀", " ", "\t", "\r", "\n", "\\", "\"", "%", "&", "|", "^", "!", "=" };
        string[] result = new string[count];
        for (int i = 0; i < count; i++)
        {
            StringBuilder value = new StringBuilder();
            int length = random.Next(0, 40);
            for (int j = 0; j < length; j++) value.Append(alphabet[random.Next(alphabet.Length)]);
            result[i] = value.ToString();
        }
        return result;
    }

    private static string[] Prefix(string first, string[] rest)
    {
        string[] result = new string[rest.Length + 1];
        result[0] = first;
        Array.Copy(rest, 0, result, 1, rest.Length);
        return result;
    }

    // Independently expressed harness encoding. The launcher encoding is also
    // checked against Windows' parser above, not merely against this function.
    private static string EncodeArguments(string[] values)
    {
        List<string> encoded = new List<string>();
        foreach (string value in values)
        {
            StringBuilder item = new StringBuilder("\"");
            int index = 0;
            while (index < value.Length)
            {
                int start = index;
                while (index < value.Length && value[index] == '\\') index++;
                int slashes = index - start;
                if (index == value.Length) { item.Append('\\', slashes * 2); break; }
                bool quote = value[index] == '"';
                item.Append('\\', quote ? slashes * 2 + 1 : slashes);
                item.Append(value[index++]);
            }
            item.Append('"');
            encoded.Add(item.ToString());
        }
        return String.Join(" ", encoded.ToArray());
    }

    private static string Quote(string argument) { return (string)quoteMethod.Invoke(null, new object[] { argument }); }
    private static bool IsSynchronous(string[] arguments) { return (bool)synchronousMethod.Invoke(null, new object[] { arguments }); }
    private static bool PathEquals(string left, string right) { return String.Equals(Path.GetFullPath(left).TrimEnd('\\'), Path.GetFullPath(right).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
    private static void Assert(bool condition, string reason) { if (!condition) throw new InvalidOperationException(reason); }
    private static void Run(string name, Action action) { try { action(); Record(name, true, ""); } catch (Exception ex) { Record(name, false, ex.ToString()); } }

    private static void Record(string name, bool passed, string detail)
    {
        if (!passed) failures++;
        Results.Add(new Dictionary<string, object> { { "Name", name }, { "Passed", passed }, { "Detail", detail } });
        Console.WriteLine((passed ? "PASS " : "FAIL ") + name + (detail.Length == 0 ? "" : ": " + detail));
    }

    private static void WriteReports(int remaining)
    {
        Dictionary<string, object> report = new Dictionary<string, object>();
        report["Scope"] = "private launcher quoting, process forwarding, lifecycle and error fixtures; no production GUI or Claude";
        report["StartedUtc"] = StartedUtc.ToString("o", CultureInfo.InvariantCulture);
        report["CompletedUtc"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
        report["Launcher"] = launcherSource;
        report["PrivateRunRoot"] = runRoot;
        report["TotalGroups"] = Results.Count;
        report["Failures"] = failures;
        report["Passed"] = failures == 0;
        report["FixtureProcessesCreated"] = fixtureCount;
        report["RemainingOwnedProcesses"] = remaining;
        report["ProductionGuiStarted"] = false;
        report["RealClaudeInteractions"] = 0;
        report["ProductionSettingsOrStartupChanged"] = false;
        report["FirstStartToggleSemantics"] = "Synchronous; if the application remains alive as the GUI, launcher waits for that application lifetime.";
        report["Groups"] = Results;
        File.WriteAllText(Path.Combine(reportDirectory, "launcher-results.json"), new JavaScriptSerializer().Serialize(report), new UTF8Encoding(false));
        StringBuilder text = new StringBuilder("AutoContinue private launcher tests\r\n");
        foreach (Dictionary<string, object> result in Results)
            text.AppendLine(((bool)result["Passed"] ? "PASS " : "FAIL ") + result["Name"] + (String.IsNullOrEmpty((string)result["Detail"]) ? "" : ": " + result["Detail"]));
        string summary = "TOTAL groups=" + Results.Count + "; failures=" + failures + "; private fixtures=" + fixtureCount + "; remaining owned processes=" + remaining + "; production GUI=0; Claude interactions=0";
        text.AppendLine(summary);
        File.WriteAllText(Path.Combine(reportDirectory, "launcher-results.txt"), text.ToString(), new UTF8Encoding(false));
        Console.WriteLine(summary);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
