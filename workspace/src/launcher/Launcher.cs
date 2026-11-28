using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("AutoContinue Launcher")]
[assembly: AssemblyDescription("AutoContinue portable application launcher")]
[assembly: AssemblyProduct("AutoContinue for Windows")]
[assembly: AssemblyVersion("2.3.0.0")]
[assembly: AssemblyFileVersion("2.3.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace AutoContinueLauncher
{
    // This executable deliberately has no dependency on the application config,
    // settings, single-instance channel, working directory, PATH or a shell.
    internal static class Program
    {
        private const int MissingApplication = 2;
        private const int StartFailed = 3;
        private const int ForwardingFailed = 4;

        [STAThread]
        private static int Main(string[] args)
        {
            bool waitForExit = IsSynchronousInvocation(args);
            string target = "app\\AutoContinue.exe";
            try
            {
                string ownDirectory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                if (String.IsNullOrEmpty(ownDirectory))
                    throw new InvalidOperationException("启动器目录未识别。请从完整解压的软件目录打开。");

                target = Path.GetFullPath(Path.Combine(ownDirectory, "app", "AutoContinue.exe"));
                if (!File.Exists(target))
                    return ReportFailure(waitForExit, MissingApplication,
                        "找不到 AutoContinue 程序文件：\r\n" + target +
                        "\r\n\r\n请保留启动器与 app 文件夹的相对位置，或重新解压完整便携包。");

                string launcherPath = Assembly.GetExecutingAssembly().Location;
                // 共享安装只读；长时间运行的主程序从当前机器的用户缓存启动。
                // 缓存按内容分版，另一台虚拟机更新共享文件时不占用旧程序。
                if (IsSharedPath(target) && File.Exists(target + ".config"))
                    target = StageRuntime(target, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AutoContinue", "runtime"));
                ProcessStartInfo start = new ProcessStartInfo();
                start.FileName = target;
                start.Arguments = BuildArgumentString(args);
                start.WorkingDirectory = Path.GetDirectoryName(target);
                start.UseShellExecute = false;
                start.CreateNoWindow = true;
                start.ErrorDialog = false;
                start.EnvironmentVariables["AUTO_CONTINUE_LAUNCHER_PATH"] = launcherPath;

                using (Process child = Process.Start(start))
                {
                    if (child == null)
                        return ReportFailure(waitForExit, StartFailed,
                            "AutoContinue 进程未创建。\r\n目标：" + target +
                            "\r\n请检查软件文件完整性和当前账户的访问权限。");

                    // A normal double-click, --show or --tray must not leave an
                    // extra bootstrap process alive for the lifetime of the GUI.
                    // Explicit control commands preserve the application's exact
                    // exit result. On first --start/--toggle, the app may itself
                    // remain alive as the GUI; waiting here is intentional.
                    if (!waitForExit) return 0;
                    child.WaitForExit();
                    return child.ExitCode;
                }
            }
            catch (Win32Exception ex)
            {
                return ReportFailure(waitForExit, StartFailed,
                    "启动 AutoContinue 时出现问题：\r\n" + ex.Message +
                    "\r\n\r\n目标：" + target +
                    "\r\n请检查软件文件完整性和当前账户的访问权限。");
            }
            catch (Exception ex)
            {
                return ReportFailure(waitForExit, ForwardingFailed,
                    "转交 AutoContinue 请求时出现问题：\r\n" + ex.Message +
                    "\r\n\r\n目标：" + target + "\r\n请从完整解压的软件目录重试。");
            }
        }

        internal static bool IsSynchronousInvocation(string[] args)
        {
            if (args == null || args.Length == 0) return false;
            // Match the application's helper dispatch, which only accepts this
            // switch in position zero. Do not consume or rewrite any argument.
            if (String.Equals(args[0], "--helper", StringComparison.Ordinal)) return true;
            foreach (string argument in args)
            {
                if (String.Equals(argument, "--start", StringComparison.Ordinal) ||
                    String.Equals(argument, "--pause", StringComparison.Ordinal) ||
                    String.Equals(argument, "--toggle", StringComparison.Ordinal) ||
                    String.Equals(argument, "--check", StringComparison.Ordinal) ||
                    String.Equals(argument, "--exit", StringComparison.Ordinal)) return true;
            }
            return false;
        }

        internal static bool IsSharedPath(string path)
        {
            string full = Path.GetFullPath(path);
            if (full.StartsWith(@"\\", StringComparison.Ordinal)) return true;
            try { return new DriveInfo(Path.GetPathRoot(full)).DriveType == DriveType.Network; }
            catch (IOException) { return false; }
        }

        internal static string StageRuntime(string executable, string cacheRoot)
        {
            string source = Path.GetDirectoryName(Path.GetFullPath(executable));
            string[] names = { "AutoContinue.exe", "AutoContinue.exe.config", "THIRD-PARTY-NOTICES.txt" };
            byte[][] contents = new byte[names.Length][];
            string digest;
            using (var hashInput = new MemoryStream())
            {
                for (int index = 0; index < names.Length; index++)
                {
                    string path = Path.Combine(source, names[index]);
                    contents[index] = File.Exists(path) ? File.ReadAllBytes(path) : new byte[0];
                    byte[] length = BitConverter.GetBytes(contents[index].Length);
                    hashInput.Write(length, 0, length.Length);
                    hashInput.Write(contents[index], 0, contents[index].Length);
                }
                if (contents[0].Length == 0) throw new IOException("共享程序文件为空，请重新构建。");
                using (var sha = SHA256.Create()) digest = BitConverter.ToString(sha.ComputeHash(hashInput.ToArray())).Replace("-", "").ToLowerInvariant();
            }
            string root = Path.GetFullPath(cacheRoot);
            string destination = Path.Combine(root, digest);
            Directory.CreateDirectory(root);
            bool ownsLock = false;
            using (var mutex = new Mutex(false, @"Local\AutoContinue.Runtime." + digest))
            {
                try
                {
                    try { ownsLock = mutex.WaitOne(30000); }
                    catch (AbandonedMutexException) { ownsLock = true; }
                    if (!ownsLock) throw new IOException("本机运行缓存正在准备，请稍后重试。");
                    if (!Directory.Exists(destination))
                    {
                        string staging = Path.Combine(root, ".staging-" + Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(staging);
                        try
                        {
                            for (int i = 0; i < names.Length; i++)
                                if (contents[i].Length > 0) File.WriteAllBytes(Path.Combine(staging, names[i]), contents[i]);
                            Directory.Move(staging, destination);
                        }
                        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
                    }
                    for (int i = 0; i < names.Length; i++)
                    {
                        if (contents[i].Length == 0) continue;
                        byte[] cached = File.ReadAllBytes(Path.Combine(destination, names[i]));
                        using (var sha = SHA256.Create())
                            if (BitConverter.ToString(sha.ComputeHash(cached)) != BitConverter.ToString(sha.ComputeHash(contents[i])))
                                throw new IOException("本机运行缓存校验异常：" + names[i] + "。请退出助手后清理数据目录中的 runtime 缓存并重试。");
                    }
                }
                finally { if (ownsLock) mutex.ReleaseMutex(); }
            }
            return Path.Combine(destination, names[0]);
        }

        internal static string BuildArgumentString(string[] args)
        {
            if (args == null || args.Length == 0) return String.Empty;
            StringBuilder result = new StringBuilder();
            for (int index = 0; index < args.Length; index++)
            {
                if (index != 0) result.Append(' ');
                result.Append(QuoteArgument(args[index] ?? String.Empty));
            }
            return result.ToString();
        }

        // Windows CLR/CRT argv quoting: a run of backslashes is doubled only
        // before a quote or the final quote. Always quote, including empty args.
        // No cmd.exe metacharacter escaping is applicable because no shell runs.
        internal static string QuoteArgument(string argument)
        {
            if (argument == null) argument = String.Empty;
            StringBuilder result = new StringBuilder(argument.Length + 2);
            result.Append('"');
            int backslashes = 0;
            foreach (char character in argument)
            {
                if (character == '\\')
                {
                    backslashes++;
                    continue;
                }
                if (character == '"')
                {
                    result.Append('\\', backslashes * 2 + 1);
                    result.Append('"');
                }
                else
                {
                    result.Append('\\', backslashes);
                    result.Append(character);
                }
                backslashes = 0;
            }
            result.Append('\\', backslashes * 2);
            result.Append('"');
            return result.ToString();
        }

        private static int ReportFailure(bool synchronous, int exitCode, string message)
        {
            // Pipe/console callers get a useful error and a nonzero status without
            // a blocking dialog. Explorer double-clicks get a visible explanation.
            try
            {
                using (Stream stream = Console.OpenStandardError())
                using (StreamWriter writer = new StreamWriter(stream, new UTF8Encoding(false)))
                    writer.WriteLine("AutoContinue: " + message);
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            if (!synchronous && Environment.UserInteractive && !HasUsableErrorStream())
            {
                try { MessageBox.Show(message, "AutoContinue 启动提示", MessageBoxButtons.OK, MessageBoxIcon.Error); }
                catch (Exception) { }
            }
            return exitCode;
        }

        private static bool HasUsableErrorStream()
        {
            IntPtr handle = GetStdHandle(-12);
            if (handle == IntPtr.Zero || handle == new IntPtr(-1)) return false;
            uint type = GetFileType(handle);
            if (type == 1 || type == 3) return true; // redirected disk file or pipe
            uint mode;
            return type == 2 && GetConsoleMode(handle, out mode);
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetStdHandle(int standardHandle);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetFileType(IntPtr handle);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetConsoleMode(IntPtr handle, out uint mode);
    }
}
