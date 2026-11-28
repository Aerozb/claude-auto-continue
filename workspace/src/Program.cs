using System;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyTitle("AutoContinue")]
[assembly: AssemblyDescription("Claude Code 自动续发助手")]
[assembly: AssemblyProduct("AutoContinue for Windows")]
[assembly: AssemblyVersion("2.3.0.0")]
[assembly: AssemblyFileVersion("2.3.0.0")]
// Bare csc builds do not emit this attribute automatically. Declare the real
// target so Framework uses its PNG-icon path instead of the pre-4.6 DIB path.
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace AutoContinueApp
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--helper")
                return args.Length == 3 ? ConsoleBridge.RunHelper(args[1], args[2]) : 2;
            AppLogger logger = new AppLogger(AppPaths.LogFile);
            try
            {
                using (InstanceChannel channel = new InstanceChannel())
                {
                    string command = "show";
                    bool tray = Array.IndexOf(args, "--tray") >= 0;
                    foreach (string candidate in new string[] { "exit", "pause", "toggle", "start", "check", "show" })
                        if (Array.IndexOf(args, "--" + candidate) >= 0) { command = candidate; break; }
                    if (!channel.IsFirst) return channel.Send(command) ? 0 : 3;
                    if (command == "pause" || command == "exit" || command == "check") return 0;
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    using (MainForm form = new MainForm(channel, logger, tray, command == "start" || command == "toggle"))
                    {
                        Application.ThreadException += delegate(object sender, System.Threading.ThreadExceptionEventArgs e)
                        {
                            form.PauseForError();
                            logger.Write("界面异常：" + e.Exception);
                            MessageBox.Show(form, "操作出现异常，自动续发已暂停。详细信息已记录到日志。", "AutoContinue", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        };
                        Application.Run(form);
                    }
                }
                return 0;
            }
            catch (Exception ex)
            {
                logger.Write("启动异常：" + ex);
                MessageBox.Show("启动遇到问题：" + ex.Message + "\n日志：" + AppPaths.LogFile, "AutoContinue", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }
    }
}
