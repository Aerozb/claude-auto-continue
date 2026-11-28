using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

// A private executable named app\AutoContinue.exe by the launcher tests.
// It never references the production app, Claude, user settings or startup keys.
internal static class LauncherFixture
{
    private static int Main(string[] args)
    {
        try
        {
            string executable = Path.GetFullPath(Assembly.GetExecutingAssembly().Location);
            string root = Path.GetDirectoryName(Path.GetDirectoryName(executable));
            string report = PrivatePath(root, Environment.GetEnvironmentVariable("AC_LAUNCHER_FIXTURE_REPORT"));
            string release = PrivatePath(root, Environment.GetEnvironmentVariable("AC_LAUNCHER_FIXTURE_RELEASE"));
            int exitCode = Int32.Parse(Environment.GetEnvironmentVariable("AC_LAUNCHER_FIXTURE_EXIT"), CultureInfo.InvariantCulture);
            Dictionary<string, object> snapshot = new Dictionary<string, object>();
            using (Process self = Process.GetCurrentProcess())
            {
                snapshot["Pid"] = self.Id;
                snapshot["StartTimeUtcTicks"] = self.StartTime.ToUniversalTime().Ticks;
            }
            snapshot["Executable"] = executable;
            snapshot["WorkingDirectory"] = Path.GetFullPath(Environment.CurrentDirectory);
            snapshot["Arguments"] = args;
            snapshot["PrivateFixture"] = true;
            File.WriteAllText(report, new JavaScriptSerializer().Serialize(snapshot), new UTF8Encoding(false));
            File.WriteAllText(report + ".ready", "ready", new UTF8Encoding(false));

            // This gate proves that synchronous launchers really wait and ordinary
            // launches really detach. It is not a timing-only sleep assertion.
            DateTime deadline = DateTime.UtcNow.AddSeconds(30);
            while (!File.Exists(release))
            {
                if (DateTime.UtcNow >= deadline) return 93;
                Thread.Sleep(15);
            }
            return exitCode;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Private launcher fixture failed: " + ex.Message);
            return 91;
        }
    }

    private static string PrivatePath(string root, string value)
    {
        if (String.IsNullOrEmpty(value)) throw new InvalidOperationException("Private fixture path missing.");
        string full = Path.GetFullPath(value);
        string boundary = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(boundary, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Private fixture path lies outside this test case.");
        return full;
    }
}
