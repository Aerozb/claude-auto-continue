using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Security.Principal;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace AutoContinueApp
{
    internal static class AppPaths
    {
        public static readonly string DataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AutoContinue");
        public static readonly string SettingsFile = Path.Combine(DataDirectory, "settings.json");
        public static readonly string LogFile = Path.Combine(DataDirectory, "AutoContinue.log");
        public static string LauncherPath
        {
            get
            {
                string source = Environment.GetEnvironmentVariable("AUTO_CONTINUE_LAUNCHER_PATH");
                try { if (!String.IsNullOrWhiteSpace(source) && Path.IsPathRooted(source) && File.Exists(source)) return Path.GetFullPath(source); }
                catch { }
                return Process.GetCurrentProcess().MainModule.FileName;
            }
        }
    }

    internal static class HelperRuntimeCache
    {
        private static readonly object Gate = new object();
        private static string sourcePath;
        private static string cachedPath;

        public static string GetExecutable(string executable)
        {
            executable = Path.GetFullPath(executable);
            bool remote = new Uri(executable).IsUnc;
            if (!remote)
            {
                try { remote = new DriveInfo(Path.GetPathRoot(executable)).DriveType == DriveType.Network; }
                catch { }
            }
            if (!remote) return executable;
            lock (Gate)
            {
                if (String.Equals(sourcePath, executable, StringComparison.OrdinalIgnoreCase) && File.Exists(cachedPath)) return cachedPath;
                cachedPath = GetExecutable(executable, Path.Combine(AppPaths.DataDirectory, "runtime"));
                sourcePath = executable;
                return cachedPath;
            }
        }

        // Content addressing makes simultaneous sessions/VMs read-only peers.
        // Installation files are never rewritten and request files remain unique.
        internal static string GetExecutable(string executable, string cacheRoot)
        {
            byte[] program = File.ReadAllBytes(executable);
            string configPath = executable + ".config";
            byte[] config = File.Exists(configPath) ? File.ReadAllBytes(configPath) : new byte[0];
            string fingerprint;
            using (SHA256 sha = SHA256.Create())
            {
                byte[] combined = new byte[program.Length + config.Length + 8];
                Buffer.BlockCopy(BitConverter.GetBytes((long)program.Length), 0, combined, 0, 8);
                Buffer.BlockCopy(program, 0, combined, 8, program.Length);
                Buffer.BlockCopy(config, 0, combined, program.Length + 8, config.Length);
                fingerprint = BitConverter.ToString(sha.ComputeHash(combined)).Replace("-", "").ToLowerInvariant();
            }
            string directory = Path.Combine(Path.GetFullPath(cacheRoot), "helper-" + fingerprint);
            Directory.CreateDirectory(directory);
            string target = Path.Combine(directory, "AutoContinue.exe");
            Publish(target, program);
            if (config.Length > 0) Publish(target + ".config", config);
            return target;
        }

        private static void Publish(string path, byte[] bytes)
        {
            if (File.Exists(path))
            {
                byte[] existing = File.ReadAllBytes(path);
                bool equal = existing.Length == bytes.Length;
                for (int i = 0; equal && i < bytes.Length; i++) equal = existing[i] == bytes[i];
                if (equal) return;
                throw new IOException("本机助手缓存校验失败，请清理对应缓存后重试。");
            }
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, bytes);
                try { File.Move(temporary, path); }
                catch (IOException) { if (!File.Exists(path)) throw; Publish(path, bytes); }
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }

    /// <summary>Reads native-console titles in disposable child processes, never in the GUI.</summary>
    public sealed class LiveTargetService : IDisposable
    {
        private readonly object gate = new object();
        private readonly string executablePath;
        private readonly Func<List<TargetProcess>> finder;
        private readonly Func<TargetProcess, CancellationToken, HelperResponse> titleReader;
        private readonly Dictionary<string, string> titles = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly CancellationTokenSource shutdown = new CancellationTokenSource();
        private bool disposed;
        private bool refreshing;

        public LiveTargetService(string executablePath) : this(executablePath, null, null) { }
        internal LiveTargetService(string executablePath, Func<List<TargetProcess>> finder,
            Func<TargetProcess, CancellationToken, HelperResponse> titleReader)
        {
            if (String.IsNullOrWhiteSpace(executablePath)) throw new ArgumentException("请提供程序路径。", "executablePath");
            this.executablePath = Path.GetFullPath(executablePath);
            this.finder = finder ?? ContinueEngine.GetTargets;
            this.titleReader = titleReader ?? ReadTitle;
        }

        public Task<List<TargetProcess>> GetTargetsAsync(CancellationToken cancellation)
        {
            CancellationTokenSource linked;
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException("LiveTargetService");
                if (refreshing) throw new InvalidOperationException("会话标题刷新已在进行。");
                refreshing = true;
                linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, shutdown.Token);
            }
            return Task.Factory.StartNew(delegate
            {
                try { return Refresh(linked.Token); }
                finally
                {
                    linked.Dispose();
                    lock (gate)
                    {
                        refreshing = false;
                        if (disposed) shutdown.Dispose();
                    }
                }
            }, CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
        }

        private List<TargetProcess> Refresh(CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            List<TargetProcess> discovered = finder() ?? new List<TargetProcess>();
            var result = new List<TargetProcess>();
            foreach (TargetProcess target in discovered) if (target != null) result.Add(target.Clone());
            Parallel.ForEach(result, new ParallelOptions { CancellationToken = cancellation, MaxDegreeOfParallelism = 4 }, delegate(TargetProcess target)
            {
                string key = target.Id + ":" + target.StartTimeUtcTicks;
                if (target.Id <= 0 || target.StartTimeUtcTicks <= 0)
                {
                    target.TitleKnown = false; target.TitleRefreshStatus = "identity-unavailable"; return;
                }
                HelperResponse response = null;
                try { response = titleReader(target.Clone(), cancellation); }
                catch (OperationCanceledException) { throw; }
                catch { }
                cancellation.ThrowIfCancellationRequested();
                bool read = response != null && response.ReasonCode == "title-read" && response.Attached &&
                    !response.Sent && response.EventsWritten == 0 && response.ModeSwitchEvents == 0 && !response.ClearedExistingInput && response.Title != null;
                lock (gate)
                {
                    if (read)
                    {
                        target.Title = CleanTitle(response.Title);
                        titles[key] = target.Title;
                        target.TitleKnown = true;
                        target.TitleRefreshStatus = "updated";
                    }
                    else
                    {
                        string previous;
                        if (titles.TryGetValue(key, out previous)) target.Title = previous;
                        target.TitleKnown = false;
                        target.TitleRefreshStatus = response == null ? "unavailable" : response.ReasonCode ?? "unavailable";
                    }
                }
            });
            // Bound the cache to identities present in this round. A recycled
            // PID never inherits another process's old caption.
            var current = new HashSet<string>(StringComparer.Ordinal);
            foreach (TargetProcess target in result) current.Add(target.Id + ":" + target.StartTimeUtcTicks);
            lock (gate)
            {
                var expired = new List<string>();
                foreach (string key in titles.Keys) if (!current.Contains(key)) expired.Add(key);
                foreach (string key in expired) titles.Remove(key);
            }
            return result;
        }

        private HelperResponse ReadTitle(TargetProcess target, CancellationToken cancellation)
        {
            return ReadTarget(target, "title", cancellation);
        }

        internal Task<HelperResponse> ReadWindowAsync(TargetProcess target, CancellationToken cancellation)
        {
            TargetProcess identity = target.Clone();
            return Task.Factory.StartNew(delegate { return ReadTarget(identity, "window", cancellation); },
                cancellation, TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
        }

        private HelperResponse ReadTarget(TargetProcess target, string operation, CancellationToken cancellation)
        {
            string directory = Path.Combine(Path.GetTempPath(), "ClaudeAutoContinue", Guid.NewGuid().ToString("N"));
            string input = Path.Combine(directory, "request.json"), output = Path.Combine(directory, "response.json");
            string eventName = "Local\\AutoContinue.Cancel." + Guid.NewGuid().ToString("N");
            Process helper = null;
            using (var signal = new EventWaitHandle(false, EventResetMode.ManualReset, eventName))
            using (cancellation.Register(delegate { try { signal.Set(); } catch (ObjectDisposedException) { } }))
            {
                try
                {
                    cancellation.ThrowIfCancellationRequested();
                    string executable = HelperRuntimeCache.GetExecutable(executablePath);
                    Directory.CreateDirectory(directory);
                    var request = new HelperRequest { Operation = operation, TargetPid = target.Id,
                        TargetStartTimeUtcTicks = target.StartTimeUtcTicks, Message = "继续", CancelEventName = eventName };
                    File.WriteAllText(input, new JavaScriptSerializer().Serialize(request), new UTF8Encoding(false));
                    helper = new Process { StartInfo = new ProcessStartInfo
                    {
                        FileName = executable, Arguments = "--helper \"" + input + "\" \"" + output + "\"",
                        WorkingDirectory = Path.GetDirectoryName(executable), UseShellExecute = false,
                        CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
                    } };
                    cancellation.ThrowIfCancellationRequested();
                    if (!helper.Start()) return new HelperResponse { ReasonCode = "start-failed" };
                    var watch = Stopwatch.StartNew();
                    while (true)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (File.Exists(output)) return ReadResponse(output);
                        if (helper.WaitForExit(25)) return File.Exists(output) ? ReadResponse(output) : new HelperResponse { ReasonCode = "invalid-response" };
                        if (watch.ElapsedMilliseconds >= 2500)
                        {
                            signal.Set();
                            return new HelperResponse { ReasonCode = "timeout" };
                        }
                    }
                }
                finally
                {
                    signal.Set();
                    if (helper != null)
                    {
                        try { if (!helper.HasExited) { helper.Kill(); helper.WaitForExit(1000); } } catch { }
                        helper.Dispose();
                    }
                    foreach (string path in new string[] { input, output, output + ".tmp" })
                        try { if (File.Exists(path)) File.Delete(path); } catch { }
                    try { if (Directory.Exists(directory)) Directory.Delete(directory, false); } catch { }
                }
            }
        }
        private static HelperResponse ReadResponse(string path)
        {
            long length = new FileInfo(path).Length;
            if (length <= 0 || length > 65536) return new HelperResponse { ReasonCode = "invalid-response" };
            return new JavaScriptSerializer { MaxJsonLength = 65536, RecursionLimit = 16 }.Deserialize<HelperResponse>(File.ReadAllText(path, Encoding.UTF8));
        }
        private static string CleanTitle(string title)
        {
            var clean = new StringBuilder();
            foreach (char character in title) { if (!Char.IsControl(character)) clean.Append(character); if (clean.Length >= 240) break; }
            return clean.ToString();
        }
        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                shutdown.Cancel();
                if (!refreshing) shutdown.Dispose();
            }
        }
    }

    public sealed class SettingsStore
    {
        private readonly string path;
        public SettingsStore(string path) { this.path = path; }

        public AppSettings Load(out string notice)
        {
            notice = null;
            if (!File.Exists(path)) return new AppSettings();
            try
            {
                FileInfo file = new FileInfo(path);
                if (file.Length > 65536) throw new InvalidDataException("配置文件大小异常");
                AppSettings settings = new JavaScriptSerializer().Deserialize<AppSettings>(File.ReadAllText(path, Encoding.UTF8));
                if (settings == null) throw new InvalidDataException("配置为空");
                string error = settings.Validate();
                if (error != null) throw new InvalidDataException(error);
                return settings;
            }
            catch (Exception ex)
            {
                string backup = path + ".invalid-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
                try { File.Copy(path, backup, false); notice = "配置读取异常，已保留原文件副本并加载默认值。"; }
                catch { notice = "配置读取异常，已加载默认值；原文件保留在数据目录。"; }
                notice += " " + ex.Message;
                return new AppSettings();
            }
        }

        public void Save(AppSettings settings)
        {
            string error = settings.Validate();
            if (error != null) throw new ArgumentException(error);
            string directory = Path.GetDirectoryName(Path.GetFullPath(path));
            Directory.CreateDirectory(directory);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                string json = new JavaScriptSerializer().Serialize(settings);
                File.WriteAllText(temporary, json, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }

    internal sealed class AppLogger
    {
        private readonly object sync = new object();
        private readonly string path;
        public AppLogger(string path) { this.path = path; }
        public string Write(string message)
        {
            string line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + message;
            lock (sync)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    if (File.Exists(path) && new FileInfo(path).Length > 2 * 1024 * 1024)
                    {
                        string backup = path + ".1";
                        if (File.Exists(backup)) File.Delete(backup);
                        File.Move(path, backup);
                    }
                    File.AppendAllText(path, line + Environment.NewLine, new UTF8Encoding(false));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return line;
        }
    }

    internal static class StartupRegistration
    {
        private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string Name = "AutoContinueDesktop";
        public static bool IsEnabled()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(Key))
                return key != null && key.GetValue(Name) != null;
        }
        public static void SetEnabled(bool enabled, string executable)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Key))
            {
                if (key == null) throw new IOException("登录启动项写入失败。");
                if (enabled) key.SetValue(Name, "\"" + (String.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AUTO_CONTINUE_LAUNCHER_PATH")) ? executable : AppPaths.LauncherPath) + "\" --tray", RegistryValueKind.String);
                else key.DeleteValue(Name, false);
            }
        }
    }

    internal sealed class InstanceChannel : IDisposable
    {
        private readonly Mutex mutex;
        private readonly bool ownsMutex;
        private readonly string prefix;
        private EventWaitHandle[] signals;
        public bool IsFirst { get { return ownsMutex; } }
        public static readonly string[] Commands = { "show", "start", "pause", "toggle", "exit", "check" };

        public InstanceChannel()
        {
            string user = WindowsIdentity.GetCurrent().User.Value;
            prefix = @"Local\AutoContinue.Desktop." + user;
            bool created;
            mutex = new Mutex(true, prefix + ".instance", out created);
            ownsMutex = created;
            if (ownsMutex)
            {
                signals = new EventWaitHandle[Commands.Length];
                for (int i = 0; i < Commands.Length; i++)
                    signals[i] = new EventWaitHandle(false, EventResetMode.AutoReset, prefix + "." + Commands[i]);
            }
        }

        public bool Send(string command)
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                try
                {
                    using (EventWaitHandle signal = EventWaitHandle.OpenExisting(prefix + "." + command)) signal.Set();
                    return true;
                }
                catch (WaitHandleCannotBeOpenedException) { Thread.Sleep(75); }
            }
            return false;
        }

        public string Read()
        {
            if (signals == null) return null;
            // Emergency pause/exit take priority over a simultaneous start request.
            int[] order = { 4, 2, 3, 1, 5, 0 };
            foreach (int index in order)
                if (signals[index].WaitOne(0))
                {
                    if (index == 2 || index == 4) { signals[1].Reset(); signals[3].Reset(); signals[5].Reset(); }
                    return Commands[index];
                }
            return null;
        }

        public void Dispose()
        {
            if (signals != null) foreach (EventWaitHandle signal in signals) signal.Dispose();
            if (ownsMutex) mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }
}
