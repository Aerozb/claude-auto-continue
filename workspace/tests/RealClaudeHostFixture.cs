using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace AutoContinueApp
{
    // Standalone integration-test host. This is not a substitute claude.exe.
    // It launches exactly the executable supplied by its one JSON configuration
    // argument, in its own native console. It never sends console input.
    internal static class RealClaudeHostFixture
    {
        private const int ConsoleWidth = 120;
        private const int ConsoleHeight = 36;
        private const int SampleIntervalMs = 700;
        private const int RunTimeoutMs = 900000;
        private const int CaptureFailureTimeoutMs = 10000;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer {
            MaxJsonLength = 32 * 1024 * 1024,
            RecursionLimit = 128
        };
        private static int temporarySequence;

        public sealed class HostConfiguration
        {
            public string ClaudeExe { get; set; }
            public string WorkingDirectory { get; set; }
            public string Arguments { get; set; }
            public string OutputDirectory { get; set; }
            public string SessionId { get; set; }
        }

        // The seven ConsoleScreenSnapshot members retain the same names and
        // coordinate conventions as the production bridge. Extra members are
        // diagnostics; all Rows and Attributes describe the entire viewport.
        public sealed class ScreenRecord
        {
            public string Title { get; set; }
            public int CursorRow { get; set; }
            public int CursorColumn { get; set; }
            public int Width { get; set; }
            public int ViewportLeft { get; set; }
            public ushort DefaultAttributes { get; set; }
            public string[] Rows { get; set; }
            public ushort[][] Attributes { get; set; }
            public int Height { get; set; }
            public int ViewportTop { get; set; }
            public int BufferWidth { get; set; }
            public int BufferHeight { get; set; }
            public uint? PendingInputEvents { get; set; }
            public int PendingInputEventsError { get; set; }
            public string CapturedAtUtc { get; set; }
            public long Sequence { get; set; }
            public int HostPid { get; set; }
            public int ClaudePid { get; set; }
            public string SessionId { get; set; }
        }

        private static int Main(string[] args)
        {
            if (args.Length != 1) return 2;

            HostConfiguration configuration = null;
            Process child = null;
            FileStream directoryLock = null;
            SafeFileHandle input = null;
            SafeFileHandle output = null;
            bool privateConsoleAllocated = false;
            bool lifecycleWritable = false;
            bool ready = false;
            bool forcedTermination = false;
            bool childExited = false;
            bool consoleDetached = false;
            bool virtualTerminalProcessing = false;
            string outputDirectory = null;
            string stage = "Configuration";
            string reason = "Error";
            string error = String.Empty;
            string cleanupError = String.Empty;
            string lastCaptureError = String.Empty;
            int hostPid;
            long hostStartTimeUtcTicks;
            int? childPid = null;
            long? childStartTimeUtcTicks = null;
            int? childExitCode = null;
            long sequence = 0;
            long lastSuccessfulCaptureMs = 0;
            Stopwatch elapsed = Stopwatch.StartNew();
            using (Process self = Process.GetCurrentProcess())
            {
                hostPid = self.Id;
                hostStartTimeUtcTicks = self.StartTime.ToUniversalTime().Ticks;
            }

            try
            {
                string configPath = Path.GetFullPath(args[0]);
                FileInfo configFile = new FileInfo(configPath);
                if (!configFile.Exists || configFile.Length > 1024 * 1024)
                    throw new InvalidDataException("Configuration must be an existing JSON file smaller than 1 MiB.");
                configuration = Json.Deserialize<HostConfiguration>(File.ReadAllText(configPath, Utf8));
                if (configuration == null) throw new InvalidDataException("Configuration is empty.");

                outputDirectory = RequireAbsolutePath(configuration.OutputDirectory, "OutputDirectory");
                if (String.Equals(outputDirectory.TrimEnd(Path.DirectorySeparatorChar),
                    Path.GetPathRoot(outputDirectory).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("OutputDirectory must be a dedicated run directory, not a drive root.");
                configuration.OutputDirectory = outputDirectory;
                Directory.CreateDirectory(outputDirectory);
                directoryLock = new FileStream(Path.Combine(outputDirectory, "host.lock"),
                    FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
                RequireFreshOutputDirectory(outputDirectory);
                lifecycleWritable = true;
                byte[] lockBytes = Utf8.GetBytes(Json.Serialize(new {
                    HostPid = hostPid, HostStartTimeUtcTicks = hostStartTimeUtcTicks,
                    SessionId = configuration.SessionId, StartedAtUtc = UtcNow()
                }));
                directoryLock.SetLength(0);
                directoryLock.Write(lockBytes, 0, lockBytes.Length);
                directoryLock.Flush(true);

                ValidateConfiguration(configuration);
                string stopPath = Path.Combine(outputDirectory, "stop.signal");
                if (File.Exists(stopPath))
                {
                    reason = "StopSignalBeforeStart";
                    return 0;
                }

                stage = "PrivateConsole";
                N.FreeConsole();
                if (!N.AllocConsole()) throw NativeError("AllocConsole");
                privateConsoleAllocated = true;
                IntPtr consoleWindow = N.GetConsoleWindow();
                if (consoleWindow == IntPtr.Zero) throw new InvalidOperationException("Private console has no native window.");
                N.ShowWindow(consoleWindow, 0);
                if (N.IsWindowVisible(consoleWindow))
                    throw new InvalidOperationException("Private console window did not become hidden.");
                uint[] initialMembers = ReadConsoleProcessIds();
                if (initialMembers.Length != 1 || initialMembers[0] != (uint)hostPid)
                    throw new InvalidOperationException("Initial console membership must contain only this host process.");

                input = OpenConsoleHandle("CONIN$", true);
                output = OpenConsoleHandle("CONOUT$", true);
                SetStandardHandle(N.STD_INPUT_HANDLE, input);
                SetStandardHandle(N.STD_OUTPUT_HANDLE, output);
                SetStandardHandle(N.STD_ERROR_HANDLE, output);
                if (!N.SetConsoleCP(65001)) throw NativeError("SetConsoleCP");
                if (!N.SetConsoleOutputCP(65001)) throw NativeError("SetConsoleOutputCP");
                ConfigureConsoleSize(output);
                uint outputMode;
                if (N.GetConsoleMode(output, out outputMode))
                    virtualTerminalProcessing = N.SetConsoleMode(output, outputMode | 0x0001u | 0x0004u);

                // Do not draw any prompt, output text, or artificial title.
                // The child application owns all displayed content and modes.
                if (File.Exists(stopPath))
                {
                    reason = "StopSignalBeforeStart";
                    return 0;
                }

                stage = "Launch";
                child = new Process();
                child.StartInfo = new ProcessStartInfo {
                    FileName = configuration.ClaudeExe,
                    Arguments = configuration.Arguments ?? String.Empty,
                    WorkingDirectory = configuration.WorkingDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = false,
                    RedirectStandardInput = false,
                    RedirectStandardOutput = false,
                    RedirectStandardError = false,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    ErrorDialog = false
                };
                if (!child.Start()) throw new InvalidOperationException("Process.Start did not create the Claude child.");
                childPid = child.Id;
                // Hold the original process object's handle for its whole life;
                // cleanup never discovers or opens an arbitrary external PID.
                IntPtr retainedChildHandle = child.Handle;
                if (retainedChildHandle == IntPtr.Zero) throw new InvalidOperationException("Child process handle is empty.");
                childStartTimeUtcTicks = child.StartTime.ToUniversalTime().Ticks;
                AtomicWrite(outputDirectory, "identity.json", new {
                    HostPid = hostPid,
                    HostStartTimeUtcTicks = hostStartTimeUtcTicks,
                    ClaudePid = childPid.Value,
                    ClaudeStartTimeUtcTicks = childStartTimeUtcTicks.Value,
                    ClaudeExe = configuration.ClaudeExe,
                    WorkingDirectory = configuration.WorkingDirectory,
                    SessionId = configuration.SessionId,
                    InitialConsoleProcessIds = initialMembers,
                    InitialConsoleIsolated = true,
                    CreatedAtUtc = UtcNow()
                }, hostPid);

                stage = "Capture";
                long nextCaptureMs = elapsed.ElapsedMilliseconds;
                lastSuccessfulCaptureMs = elapsed.ElapsedMilliseconds;
                long attachDeadlineMs = elapsed.ElapsedMilliseconds + 5000;
                bool childConsoleVerified = false;
                while (true)
                {
                    if (child.HasExited)
                    {
                        reason = ready ? "ChildExited" : "ChildExitedBeforeReady";
                        if (!ready) error = "Claude exited before its first verified native-console snapshot.";
                        break;
                    }
                    if (File.Exists(stopPath)) { reason = "StopSignal"; break; }
                    if (elapsed.ElapsedMilliseconds >= RunTimeoutMs) { reason = "Timeout"; break; }

                    if (!childConsoleVerified)
                    {
                        uint[] members = ReadConsoleProcessIds();
                        childConsoleVerified = Contains(members, (uint)hostPid) && Contains(members, (uint)childPid.Value);
                        if (!childConsoleVerified)
                        {
                            if (elapsed.ElapsedMilliseconds >= attachDeadlineMs)
                                throw new InvalidOperationException("Claude did not join this host's private console within 5 seconds.");
                            Thread.Sleep(50);
                            continue;
                        }
                    }

                    if (elapsed.ElapsedMilliseconds >= nextCaptureMs)
                    {
                        ScreenRecord snapshot;
                        string captureError;
                        if (TryCapture(input, out snapshot, out captureError))
                        {
                            snapshot.Sequence = ++sequence;
                            snapshot.HostPid = hostPid;
                            snapshot.ClaudePid = childPid.Value;
                            snapshot.SessionId = configuration.SessionId;
                            AtomicWrite(outputDirectory, "screen.json", snapshot, hostPid);
                            lastSuccessfulCaptureMs = elapsed.ElapsedMilliseconds;
                            lastCaptureError = String.Empty;
                            if (!ready && !child.HasExited && !File.Exists(stopPath))
                            {
                                AtomicWrite(outputDirectory, "ready.json", new {
                                    State = "NativeConsoleReady",
                                    HostPid = hostPid,
                                    ClaudePid = childPid.Value,
                                    ClaudeStartTimeUtcTicks = childStartTimeUtcTicks.Value,
                                    SessionId = configuration.SessionId,
                                    Width = snapshot.Width,
                                    Height = snapshot.Height,
                                    InitialConsoleIsolated = true,
                                    ChildConsoleVerified = true,
                                    VirtualTerminalProcessing = virtualTerminalProcessing,
                                    FirstSnapshotSequence = snapshot.Sequence,
                                    ReadyAtUtc = UtcNow()
                                }, hostPid);
                                ready = true;
                            }
                        }
                        else
                        {
                            lastCaptureError = captureError;
                            if (elapsed.ElapsedMilliseconds - lastSuccessfulCaptureMs >= CaptureFailureTimeoutMs)
                                throw new InvalidOperationException("Native console capture failed for 10 seconds: " + captureError);
                        }
                        nextCaptureMs = elapsed.ElapsedMilliseconds + SampleIntervalMs;
                    }
                    long sleepMs = Math.Max(1, Math.Min(100, nextCaptureMs - elapsed.ElapsedMilliseconds));
                    Thread.Sleep((int)sleepMs);
                }
                return error.Length == 0 ? 0 : 1;
            }
            catch (Exception exception)
            {
                reason = "Error";
                error = exception.GetType().FullName + ": " + exception.Message;
                if (lifecycleWritable)
                    TryAtomicWrite(outputDirectory, "error.json", new {
                        State = "Error", Stage = stage, HostPid = hostPid, ClaudePid = childPid,
                        SessionId = configuration == null ? null : configuration.SessionId,
                        Error = error, NativeErrorCode = NativeErrorCode(exception), OccurredAtUtc = UtcNow()
                    }, hostPid);
                return 1;
            }
            finally
            {
                // Keep native handles and console attachment alive until the
                // specific Process object created above has exited. Never use
                // process-name matching, taskkill, or a supplied external PID.
                if (child != null && childPid.HasValue)
                {
                    stage = "Shutdown";
                    try
                    {
                        if (!child.HasExited)
                        {
                            forcedTermination = true;
                            child.Kill();
                        }
                        child.WaitForExit();
                        childExited = true;
                        childExitCode = child.ExitCode;
                    }
                    catch (Exception exception)
                    {
                        cleanupError = exception.GetType().FullName + ": " + exception.Message;
                        // An exceptional OS termination failure is made visible
                        // immediately. Preserve console ownership, retry only
                        // this child, and defer detach until exit is confirmed.
                        if (lifecycleWritable)
                            TryAtomicWrite(outputDirectory, "error.json", new {
                                State = "ShutdownPending", Stage = stage, HostPid = hostPid,
                                ClaudePid = childPid, SessionId = configuration.SessionId,
                                Error = cleanupError, OccurredAtUtc = UtcNow()
                            }, hostPid);
                        WaitForOwnedChildExit(child, ref forcedTermination, ref childExited, ref childExitCode);
                    }
                    if (childExited && input != null && !input.IsInvalid && lifecycleWritable)
                    {
                        try
                        {
                            ScreenRecord finalSnapshot;
                            string captureError;
                            if (TryCapture(input, out finalSnapshot, out captureError))
                            {
                                finalSnapshot.Sequence = ++sequence;
                                finalSnapshot.HostPid = hostPid;
                                finalSnapshot.ClaudePid = childPid.Value;
                                finalSnapshot.SessionId = configuration.SessionId;
                                // Keep screen.json as the most recent live
                                // sample; preserve post-exit display separately.
                                AtomicWrite(outputDirectory, "final-screen.json", finalSnapshot, hostPid);
                            }
                        }
                        catch (Exception exception)
                        {
                            if (cleanupError.Length == 0) cleanupError = "Final capture: " + exception.Message;
                        }
                    }
                }

                if (privateConsoleAllocated)
                {
                    N.SetStdHandle(N.STD_INPUT_HANDLE, IntPtr.Zero);
                    N.SetStdHandle(N.STD_OUTPUT_HANDLE, IntPtr.Zero);
                    N.SetStdHandle(N.STD_ERROR_HANDLE, IntPtr.Zero);
                }
                if (input != null) input.Dispose();
                if (output != null) output.Dispose();
                if (privateConsoleAllocated) consoleDetached = N.FreeConsole();
                if (child != null) child.Dispose();

                if (lifecycleWritable)
                {
                    if (error.Length != 0)
                        TryAtomicWrite(outputDirectory, "error.json", new {
                            State = "Error", Stage = stage, HostPid = hostPid, ClaudePid = childPid,
                            SessionId = configuration.SessionId, Error = error,
                            CleanupError = cleanupError, OccurredAtUtc = UtcNow()
                        }, hostPid);
                    TryAtomicWrite(outputDirectory, "exit.json", new {
                        State = error.Length == 0 && cleanupError.Length == 0 ? "Exited" : "Error",
                        HostPid = hostPid,
                        ClaudePid = childPid,
                        ClaudeStartTimeUtcTicks = childStartTimeUtcTicks,
                        SessionId = configuration.SessionId,
                        Reason = reason,
                        Ready = ready,
                        ChildCreated = childPid.HasValue,
                        ChildExited = childExited,
                        ClaudeExitCode = childExitCode,
                        ForcedTermination = forcedTermination,
                        ConsoleDetached = consoleDetached,
                        SnapshotCount = sequence,
                        LastCaptureError = lastCaptureError,
                        Error = error,
                        CleanupError = cleanupError,
                        ElapsedMilliseconds = elapsed.ElapsedMilliseconds,
                        ExitedAtUtc = UtcNow()
                    }, hostPid);
                }
                if (directoryLock != null) directoryLock.Dispose();
            }
        }

        private static void ValidateConfiguration(HostConfiguration configuration)
        {
            configuration.ClaudeExe = RequireAbsolutePath(configuration.ClaudeExe, "ClaudeExe");
            if (!String.Equals(Path.GetFileName(configuration.ClaudeExe), "claude.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("ClaudeExe must identify the installed claude.exe executable.");
            if (!File.Exists(configuration.ClaudeExe)) throw new FileNotFoundException("ClaudeExe was not found.", configuration.ClaudeExe);
            configuration.WorkingDirectory = RequireAbsolutePath(configuration.WorkingDirectory, "WorkingDirectory");
            if (!Directory.Exists(configuration.WorkingDirectory))
                throw new DirectoryNotFoundException("WorkingDirectory was not found.");
            if (String.IsNullOrWhiteSpace(configuration.SessionId) || configuration.SessionId.Length > 256)
                throw new InvalidDataException("SessionId must contain 1 to 256 characters.");
            if (configuration.SessionId.IndexOfAny(new char[] { '\r', '\n', '\0' }) >= 0)
                throw new InvalidDataException("SessionId contains a control character.");
            if (configuration.Arguments != null && configuration.Arguments.IndexOf('\0') >= 0)
                throw new InvalidDataException("Arguments contains a NUL character.");
        }

        private static string RequireAbsolutePath(string value, string name)
        {
            if (String.IsNullOrWhiteSpace(value) || !Path.IsPathRooted(value))
                throw new InvalidDataException(name + " must be an absolute path.");
            string fullPath = Path.GetFullPath(value);
            // A drive-relative path such as C:folder passes IsPathRooted but is
            // deliberately excluded; configuration does not depend on host CWD.
            if (value.Length >= 2 && value[1] == ':' && (value.Length < 3 || (value[2] != '\\' && value[2] != '/')))
                throw new InvalidDataException(name + " must be fully qualified.");
            if (value[0] == '\\' && (value.Length < 2 || value[1] != '\\'))
                throw new InvalidDataException(name + " must be fully qualified.");
            return fullPath;
        }

        private static void RequireFreshOutputDirectory(string directory)
        {
            string[] names = { "identity.json", "screen.json", "ready.json", "exit.json", "error.json", "final-screen.json" };
            foreach (string name in names)
                if (File.Exists(Path.Combine(directory, name)))
                    throw new InvalidDataException("OutputDirectory already contains host status files; use a fresh run directory.");
        }

        private static void WaitForOwnedChildExit(Process child, ref bool forcedTermination, ref bool exited, ref int? exitCode)
        {
            while (!exited)
            {
                try
                {
                    if (!child.HasExited)
                    {
                        forcedTermination = true;
                        child.Kill();
                    }
                    if (child.WaitForExit(1000))
                    {
                        exited = true;
                        exitCode = child.ExitCode;
                    }
                }
                catch (InvalidOperationException)
                {
                    // The original Process object's handle remains retained.
                    // A racing exit is observed on the next iteration.
                    Thread.Sleep(1000);
                }
                catch (Win32Exception) { Thread.Sleep(1000); }
            }
        }

        private static SafeFileHandle OpenConsoleHandle(string name, bool inherit)
        {
            N.SECURITY_ATTRIBUTES security = new N.SECURITY_ATTRIBUTES();
            security.Length = Marshal.SizeOf(typeof(N.SECURITY_ATTRIBUTES));
            security.InheritHandle = inherit ? 1 : 0;
            SafeFileHandle handle = N.CreateFileW(name, 0xC0000000u, 3u, ref security, 3u, 0u, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int nativeError = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(nativeError, "CreateFileW(" + name + ") failed.");
            }
            return handle;
        }

        private static void SetStandardHandle(int id, SafeFileHandle handle)
        {
            if (!N.SetStdHandle(id, handle.DangerousGetHandle())) throw NativeError("SetStdHandle");
        }

        private static void ConfigureConsoleSize(SafeFileHandle output)
        {
            N.COORD largest = N.GetLargestConsoleWindowSize(output);
            if (largest.X < ConsoleWidth || largest.Y < ConsoleHeight)
            {
                // Font changes apply only to the new private console. Try a
                // smaller cell size before reporting a genuinely small display.
                N.FONT_INFO font = new N.FONT_INFO();
                font.Size = (uint)Marshal.SizeOf(typeof(N.FONT_INFO));
                font.FontSize = new N.COORD { X = 6, Y = 12 };
                font.Family = 54;
                font.Weight = 400;
                font.FaceName = "Consolas";
                if (!N.SetCurrentConsoleFontEx(output, false, ref font)) throw NativeError("SetCurrentConsoleFontEx");
                largest = N.GetLargestConsoleWindowSize(output);
            }
            if (largest.X < ConsoleWidth || largest.Y < ConsoleHeight)
                throw new InvalidOperationException("Private console maximum window is " + largest.X + "x" + largest.Y + "; 120x36 is required.");

            N.INFO current;
            if (!N.GetConsoleScreenBufferInfo(output, out current)) throw NativeError("GetConsoleScreenBufferInfo");
            if (current.Size.X < 1 || current.Size.Y < 1) throw new InvalidOperationException("Console buffer dimensions are invalid.");
            N.RECT intermediate = new N.RECT {
                Left = 0, Top = 0,
                Right = (short)(Math.Min(ConsoleWidth, (int)current.Size.X) - 1),
                Bottom = (short)(Math.Min(ConsoleHeight, (int)current.Size.Y) - 1)
            };
            if (!N.SetConsoleWindowInfo(output, true, ref intermediate)) throw NativeError("SetConsoleWindowInfo(intermediate)");
            if (!N.SetConsoleCursorPosition(output, new N.COORD())) throw NativeError("SetConsoleCursorPosition");
            if (!N.SetConsoleScreenBufferSize(output, new N.COORD { X = ConsoleWidth, Y = ConsoleHeight }))
                throw NativeError("SetConsoleScreenBufferSize");
            N.RECT desired = new N.RECT { Left = 0, Top = 0, Right = ConsoleWidth - 1, Bottom = ConsoleHeight - 1 };
            if (!N.SetConsoleWindowInfo(output, true, ref desired)) throw NativeError("SetConsoleWindowInfo(120x36)");
            if (!N.GetConsoleScreenBufferInfo(output, out current)) throw NativeError("GetConsoleScreenBufferInfo(verify)");
            if (current.Size.X != ConsoleWidth || current.Size.Y != ConsoleHeight ||
                current.Window.Left != 0 || current.Window.Top != 0 ||
                current.Window.Right != ConsoleWidth - 1 || current.Window.Bottom != ConsoleHeight - 1)
                throw new InvalidOperationException("Native console size verification failed.");
        }

        private static bool TryCapture(SafeFileHandle input, out ScreenRecord snapshot, out string error)
        {
            snapshot = null;
            error = String.Empty;
            // Open CONOUT$ anew so an application-created alternate screen
            // buffer is observed, rather than retaining the initial buffer.
            for (int attempt = 0; attempt < 4; ++attempt)
            {
                try
                {
                    using (SafeFileHandle activeOutput = OpenConsoleHandle("CONOUT$", false))
                    {
                        N.INFO before;
                        if (!N.GetConsoleScreenBufferInfo(activeOutput, out before)) throw NativeError("GetConsoleScreenBufferInfo(before)");
                        string title = ReadTitle();
                        int width = before.Window.Right - before.Window.Left + 1;
                        int height = before.Window.Bottom - before.Window.Top + 1;
                        if (width < 1 || height < 1 || width > 4096 || height > 2048 || (long)width * height > 524288 ||
                            before.Window.Left < 0 || before.Window.Top < 0 ||
                            before.Window.Right >= before.Size.X || before.Window.Bottom >= before.Size.Y)
                            throw new InvalidOperationException("Native viewport dimensions are outside validated bounds.");

                        N.CELL[] cells = new N.CELL[width * height];
                        N.COORD size = new N.COORD { X = (short)width, Y = (short)height };
                        N.RECT region = before.Window;
                        if (!N.ReadConsoleOutputW(activeOutput, cells, size, new N.COORD(), ref region))
                            throw NativeError("ReadConsoleOutputW");
                        N.INFO after;
                        if (!N.GetConsoleScreenBufferInfo(activeOutput, out after)) throw NativeError("GetConsoleScreenBufferInfo(after)");
                        if (!SameRegion(region, before.Window) || !SameInfo(before, after) || title != ReadTitle())
                        {
                            error = "Console layout, cursor, attributes, or title changed during capture.";
                        }
                        else
                        {
                            snapshot = new ScreenRecord {
                                Title = title,
                                CursorRow = before.Cursor.Y - before.Window.Top,
                                CursorColumn = before.Cursor.X - before.Window.Left,
                                Width = width,
                                Height = height,
                                ViewportLeft = before.Window.Left,
                                ViewportTop = before.Window.Top,
                                BufferWidth = before.Size.X,
                                BufferHeight = before.Size.Y,
                                DefaultAttributes = before.Attributes,
                                Rows = new string[height],
                                Attributes = new ushort[height][],
                                CapturedAtUtc = UtcNow()
                            };
                            for (int y = 0; y < height; ++y)
                            {
                                char[] row = new char[width];
                                ushort[] attributes = new ushort[width];
                                for (int x = 0; x < width; ++x)
                                {
                                    N.CELL cell = cells[y * width + x];
                                    row[x] = cell.Char == '\0' ? ' ' : cell.Char;
                                    attributes[x] = cell.Attributes;
                                }
                                snapshot.Rows[y] = new string(row);
                                snapshot.Attributes[y] = attributes;
                            }
                            uint pending;
                            if (N.GetNumberOfConsoleInputEvents(input, out pending)) snapshot.PendingInputEvents = pending;
                            else snapshot.PendingInputEventsError = Marshal.GetLastWin32Error();
                            return true;
                        }
                    }
                }
                catch (Win32Exception exception) { error = exception.Message + " (" + exception.NativeErrorCode + ")"; }
                catch (InvalidOperationException exception) { error = exception.Message; }
                if (attempt < 3) Thread.Sleep(25);
            }
            return false;
        }

        private static bool SameRegion(N.RECT left, N.RECT right)
        {
            return left.Left == right.Left && left.Top == right.Top && left.Right == right.Right && left.Bottom == right.Bottom;
        }

        private static bool SameInfo(N.INFO left, N.INFO right)
        {
            return left.Size.X == right.Size.X && left.Size.Y == right.Size.Y &&
                left.Cursor.X == right.Cursor.X && left.Cursor.Y == right.Cursor.Y &&
                left.Attributes == right.Attributes && SameRegion(left.Window, right.Window);
        }

        private static string ReadTitle()
        {
            StringBuilder title = new StringBuilder(32768);
            uint length = N.GetConsoleTitleW(title, (uint)title.Capacity);
            if (length >= title.Capacity - 1) throw new InvalidOperationException("Console title exceeds the capture limit.");
            return title.ToString();
        }

        private static uint[] ReadConsoleProcessIds()
        {
            uint[] members = new uint[16];
            uint count = N.GetConsoleProcessList(members, (uint)members.Length);
            if (count == 0) throw NativeError("GetConsoleProcessList");
            if (count > 1024) throw new InvalidOperationException("Private console membership exceeds the diagnostic limit.");
            if (count > members.Length)
            {
                members = new uint[count];
                count = N.GetConsoleProcessList(members, (uint)members.Length);
                if (count == 0 || count > members.Length) throw new InvalidOperationException("Console membership changed while reading.");
            }
            uint[] result = new uint[count];
            Array.Copy(members, result, (int)count);
            return result;
        }

        private static bool Contains(uint[] values, uint value)
        {
            foreach (uint item in values) if (item == value) return true;
            return false;
        }

        private static string UtcNow() { return DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture); }

        private static Win32Exception NativeError(string operation)
        {
            int code = Marshal.GetLastWin32Error();
            return new Win32Exception(code, operation + " failed: " + new Win32Exception(code).Message);
        }

        private static int? NativeErrorCode(Exception exception)
        {
            Win32Exception native = exception as Win32Exception;
            return native == null ? (int?)null : native.NativeErrorCode;
        }

        private static void AtomicWrite(string directory, string fileName, object value, int hostPid)
        {
            string destination = Path.Combine(directory, fileName);
            string temporary = Path.Combine(directory, fileName + "." + hostPid + "." + (++temporarySequence) + ".tmp");
            byte[] bytes = Utf8.GetBytes(Json.Serialize(value));
            try
            {
                using (FileStream stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                // Readers see a complete previous or complete new JSON file.
                // No delete-then-move gap and no partially-written destination.
                for (int attempt = 0; ; ++attempt)
                {
                    try
                    {
                        if (File.Exists(destination)) File.Replace(temporary, destination, null, true);
                        else File.Move(temporary, destination);
                        break;
                    }
                    catch (IOException)
                    {
                        // A reader that omitted FILE_SHARE_DELETE can briefly
                        // block replacement on Windows; keep the old JSON valid.
                        if (attempt >= 9) throw;
                        Thread.Sleep(20);
                    }
                }
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        private static void TryAtomicWrite(string directory, string fileName, object value, int hostPid)
        {
            try { AtomicWrite(directory, fileName, value, hostPid); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static class N
        {
            internal const int STD_INPUT_HANDLE = -10;
            internal const int STD_OUTPUT_HANDLE = -11;
            internal const int STD_ERROR_HANDLE = -12;

            [StructLayout(LayoutKind.Sequential)] internal struct COORD { public short X, Y; }
            [StructLayout(LayoutKind.Sequential)] internal struct RECT { public short Left, Top, Right, Bottom; }
            [StructLayout(LayoutKind.Sequential)] internal struct INFO { public COORD Size, Cursor; public ushort Attributes; public RECT Window; public COORD Maximum; }
            [StructLayout(LayoutKind.Sequential)] internal struct SECURITY_ATTRIBUTES { public int Length; public IntPtr SecurityDescriptor; public int InheritHandle; }
            [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode, Size = 4)] internal struct CELL {
                [FieldOffset(0)] public char Char;
                [FieldOffset(2)] public ushort Attributes;
            }
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] internal struct FONT_INFO {
                public uint Size;
                public uint Font;
                public COORD FontSize;
                public uint Family;
                public uint Weight;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FaceName;
            }

            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool FreeConsole();
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool AllocConsole();
            [DllImport("kernel32.dll")] internal static extern IntPtr GetConsoleWindow();
            [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool ShowWindow(IntPtr window, int command);
            [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool IsWindowVisible(IntPtr window);
            [DllImport("kernel32.dll", SetLastError = true)] internal static extern uint GetConsoleProcessList([Out] uint[] members, uint length);
            [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)] internal static extern SafeFileHandle CreateFileW(string name, uint access, uint share, ref SECURITY_ATTRIBUTES security, uint creation, uint flags, IntPtr template);
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetStdHandle(int handleId, IntPtr handle);
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetConsoleCP(uint codePage);
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetConsoleOutputCP(uint codePage);
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetConsoleMode(SafeFileHandle handle, out uint mode);
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetConsoleMode(SafeFileHandle handle, uint mode);
            [DllImport("kernel32.dll", SetLastError = true)] internal static extern COORD GetLargestConsoleWindowSize(SafeFileHandle output);
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetConsoleWindowInfo(SafeFileHandle output, [MarshalAs(UnmanagedType.Bool)] bool absolute, ref RECT region);
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetConsoleScreenBufferSize(SafeFileHandle output, COORD size);
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetConsoleCursorPosition(SafeFileHandle output, COORD position);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetCurrentConsoleFontEx(SafeFileHandle output, [MarshalAs(UnmanagedType.Bool)] bool maximumWindow, ref FONT_INFO font);
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetConsoleScreenBufferInfo(SafeFileHandle output, out INFO info);
            [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool ReadConsoleOutputW(SafeFileHandle output, [Out] CELL[] cells, COORD size, COORD origin, ref RECT region);
            [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)] internal static extern uint GetConsoleTitleW([Out] StringBuilder title, uint capacity);
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool GetNumberOfConsoleInputEvents(SafeFileHandle input, out uint count);
        }
    }
}
