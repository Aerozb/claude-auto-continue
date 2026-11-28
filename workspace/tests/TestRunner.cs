using System;
using System.IO;
using System.Reflection;
using System.Text;

namespace AutoContinueApp
{
    internal static class TestRunner
    {
        private static int Main(string[] args)
        {
            if (args.Length == 3 && args[0] == "--helper")
                return HelperTransportTests.HandleFixture(args[1], args[2]) ? 0 : ConsoleBridge.RunHelper(args[1], args[2]);
            string result = args.Length > 0 ? Path.GetFullPath(args[0]) : Path.Combine(Path.GetTempPath(), "AutoContinue-tests.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(result));
            StringBuilder report = new StringBuilder("AutoContinue regression tests\r\n" + DateTime.Now.ToString("s") + "\r\n");
            int failures = 0;
            foreach (string name in new string[] { "ReviewTests", "ConsoleBridgeTests", "EngineTests", "HelperTransportTests", "MultiSessionEngineTests", "ModernControlsTests", "MainFormTests", "TargetWindowTests", "AppIconTests" })
            {
                Type type = Assembly.GetExecutingAssembly().GetType("AutoContinueApp." + name) ?? Assembly.GetExecutingAssembly().GetType(name);
                if (type == null) { report.AppendLine("FAIL Missing suite: " + name); failures++; continue; }
                string part = result + "." + name;
                try
                {
                    int code = (int)type.GetMethod("Run", BindingFlags.Public | BindingFlags.Static).Invoke(null, new object[] { part });
                    if (code != 0) failures++;
                    report.AppendLine("\r\n--- " + name + " ---");
                    if (File.Exists(part)) report.AppendLine(File.ReadAllText(part, Encoding.UTF8));
                    else report.AppendLine(code == 0 ? "PASS Suite" : "FAIL Suite");
                }
                catch (Exception ex) { failures++; report.AppendLine("FAIL " + name + ": " + ex); }
                finally { if (File.Exists(part)) File.Delete(part); }
            }
            report.AppendLine("\r\nFailed suites: " + failures);
            File.WriteAllText(result, report.ToString(), new UTF8Encoding(false));
            Console.WriteLine(report.ToString());
            return failures == 0 ? 0 : 1;
        }
    }
}
