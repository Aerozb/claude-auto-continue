using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace AutoContinueApp
{
    // 仅由会话行的显式按钮调用；后台轮询和发送 worker 不使用前台激活。
    internal static class TargetWindowActivation
    {
        internal static string Activate(TargetProcess target, HelperResponse response)
        {
            if (response == null || response.ReasonCode != "window-read" || !response.Attached || response.Sent ||
                response.EventsWritten != 0 || response.ModeSwitchEvents != 0 || response.ClearedExistingInput)
                return "窗口标识暂未读到，请稍后再点一次。";
            if (!ContinueEngine.IsCurrentTarget(target)) return "此会话已退出或重启，请刷新列表。";
            IntPtr console = new IntPtr(response.ConsoleWindowHandle);
            if (console == IntPtr.Zero || !Native.IsWindow(console)) return "此会话暂未关联可显示窗口。";
            IntPtr window = Resolve(console, delegate(IntPtr handle) { return Native.GetWindow(handle, 4); },
                delegate(IntPtr handle) { return Native.GetAncestor(handle, 3); }, Native.IsWindowVisible, IsClassicConsole);
            if (window == IntPtr.Zero || !Native.IsWindow(window)) return "终端窗口映射尚未就绪，请稍后重试。";
            if (!ContinueEngine.IsCurrentTarget(target)) return "此会话已退出或重启，请刷新列表。";
            Native.ShowWindowAsync(window, Native.IsIconic(window) ? 9 : 5);
            Native.BringWindowToTop(window);
            if (Native.SetForegroundWindow(window) || Native.GetForegroundWindow() == window) return "已将目标窗口显示到前面。";

            // Windows 前台锁偶尔在跨线程恢复最小化窗口时仍生效；只在本次按钮操作中临时连接输入线程。
            uint ignored;
            uint current = Native.GetCurrentThreadId();
            uint foreground = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out ignored);
            bool attached = foreground != 0 && foreground != current && Native.AttachThreadInput(current, foreground, true);
            try
            {
                Native.BringWindowToTop(window);
                if (Native.SetForegroundWindow(window) || Native.GetForegroundWindow() == window) return "已将目标窗口显示到前面。";
            }
            finally { if (attached) Native.AttachThreadInput(current, foreground, false); }
            Native.FLASHWINFO flash = new Native.FLASHWINFO { Size = (uint)Marshal.SizeOf(typeof(Native.FLASHWINFO)),
                Window = window, Flags = 3, Count = 3 };
            Native.FlashWindowEx(ref flash);
            return "窗口已恢复；系统保留了当前焦点，目标任务栏按钮已闪烁。";
        }

        // Windows Terminal 的伪控制台窗口通过原生 owner 链关联宿主。
        // 不按标题猜测，也不随便选同一 Terminal 进程的其它窗口。
        internal static IntPtr Resolve(IntPtr console, Func<IntPtr, IntPtr> owner, Func<IntPtr, IntPtr> rootOwner,
            Func<IntPtr, bool> visible, Func<IntPtr, bool> classicConsole)
        {
            var visited = new HashSet<IntPtr>();
            IntPtr current = console;
            for (int i = 0; current != IntPtr.Zero && i < 16 && visited.Add(current); ++i)
            {
                IntPtr root = rootOwner(current);
                if (root != IntPtr.Zero && visible(root)) return root;
                if (visible(current)) return current;
                current = owner(current);
            }
            return console != IntPtr.Zero && classicConsole(console) ? console : IntPtr.Zero;
        }

        private static bool IsClassicConsole(IntPtr window)
        {
            var name = new StringBuilder(128);
            Native.GetClassNameW(window, name, name.Capacity);
            return name.ToString() == "ConsoleWindowClass";
        }

        private static class Native
        {
            [StructLayout(LayoutKind.Sequential)]
            internal struct FLASHWINFO { public uint Size; public IntPtr Window; public uint Flags, Count, Timeout; }
            [DllImport("kernel32.dll")] internal static extern uint GetCurrentThreadId();
            [DllImport("user32.dll")] internal static extern bool IsWindow(IntPtr window);
            [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr window);
            [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr window);
            [DllImport("user32.dll")] internal static extern IntPtr GetWindow(IntPtr window, uint command);
            [DllImport("user32.dll")] internal static extern IntPtr GetAncestor(IntPtr window, uint flags);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetClassNameW(IntPtr window, StringBuilder name, int length);
            [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
            [DllImport("user32.dll")] internal static extern bool ShowWindowAsync(IntPtr window, int command);
            [DllImport("user32.dll")] internal static extern bool BringWindowToTop(IntPtr window);
            [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr window);
            [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
            [DllImport("user32.dll")] internal static extern bool AttachThreadInput(uint from, uint to, bool attach);
            [DllImport("user32.dll")] internal static extern bool FlashWindowEx(ref FLASHWINFO info);
        }
    }
}
