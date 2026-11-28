using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AutoContinueApp
{
    public static class TargetWindowTests
    {
        public static int Run(string resultPath)
        {
            var lines = new List<string>();
            int failures = 0;
            Action<string, bool> check = delegate(string name, bool passed) {
                lines.Add((passed ? "PASS " : "FAIL ") + name); if (!passed) ++failures;
            };
            IntPtr a = new IntPtr(11), b = new IntPtr(22), hostA = new IntPtr(111), hostB = new IntPtr(222);
            Func<IntPtr, IntPtr> owner = delegate(IntPtr window) { return window == a ? hostA : window == b ? hostB : IntPtr.Zero; };
            Func<IntPtr, bool> visible = delegate(IntPtr window) { return window == hostA || window == hostB; };
            Func<IntPtr, IntPtr> noRoot = delegate { return IntPtr.Zero; };
            Func<IntPtr, bool> noConsole = delegate { return false; };
            check("pseudo console A resolves only its own Terminal owner", TargetWindowActivation.Resolve(a, owner, noRoot, visible, noConsole) == hostA);
            check("pseudo console B stays distinct within the same Terminal process", TargetWindowActivation.Resolve(b, owner, noRoot, visible, noConsole) == hostB);
            check("root-owner mapping takes precedence over an intermediate window", TargetWindowActivation.Resolve(a, owner, delegate { return hostB; }, visible, noConsole) == hostB);
            check("visible classic console is restored directly", TargetWindowActivation.Resolve(hostA, owner, noRoot, visible, noConsole) == hostA);
            check("hidden classic console remains a restorable target", TargetWindowActivation.Resolve(a, noRoot, noRoot, delegate { return false; }, delegate { return true; }) == a);
            check("unknown mapping never guesses another window", TargetWindowActivation.Resolve(a, noRoot, noRoot, delegate { return false; }, noConsole) == IntPtr.Zero);
            int visits = 0;
            IntPtr cycle = TargetWindowActivation.Resolve(a, delegate(IntPtr window) { ++visits; return window == a ? b : a; }, noRoot, delegate { return false; }, noConsole);
            check("owner cycles terminate without a guessed target", cycle == IntPtr.Zero && visits <= 2);
            check("missing console handle has no target", TargetWindowActivation.Resolve(IntPtr.Zero, owner, noRoot, visible, noConsole) == IntPtr.Zero);
            check("send-shaped window response is rejected before foreground work", TargetWindowActivation.Activate(null,
                new HelperResponse { ReasonCode = "window-read", Attached = true, Sent = true }).Contains("暂未读到"));
            check("stale target identity is rejected before window work", TargetWindowActivation.Activate(null,
                new HelperResponse { ReasonCode = "window-read", Attached = true, ConsoleWindowHandle = 11 }).Contains("退出"));
            lines.Add("TOTAL window checks=10; failures=" + failures + "; foreground interactions=0");
            File.WriteAllLines(resultPath, lines.ToArray(), new UTF8Encoding(false));
            return failures;
        }
    }
}
