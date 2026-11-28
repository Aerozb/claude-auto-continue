using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace AutoContinueApp
{
    // Manual real-session test instrument, excluded from the normal build.
    // Only the actual Claude child of our private host, with exact identity,
    // console membership and unique test title, is eligible. Never submits Enter.
    internal static class RealSessionInputFixture
    {
        private sealed class Identity
        {
            public int HostPid { get; set; }
            public long HostStartTimeUtcTicks { get; set; }
            public int ClaudePid { get; set; }
            public long ClaudeStartTimeUtcTicks { get; set; }
            public string ClaudeExe { get; set; }
            public string SessionId { get; set; }
        }

        private static int Main(string[] args)
        {
            if (args.Length != 3) return 2;
            string resultPath = args[2];
            try
            {
                Identity id = new JavaScriptSerializer().Deserialize<Identity>(File.ReadAllText(args[0], Encoding.UTF8));
                using (Process host = Process.GetProcessById(id.HostPid))
                using (Process claude = Process.GetProcessById(id.ClaudePid))
                {
                    if (host.ProcessName != "RealClaudeHost" || host.StartTime.ToUniversalTime().Ticks != id.HostStartTimeUtcTicks ||
                        claude.ProcessName != "claude" || claude.StartTime.ToUniversalTime().Ticks != id.ClaudeStartTimeUtcTicks ||
                        !String.Equals(claude.MainModule.FileName, id.ClaudeExe, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Test process identity changed.");
                    N.FreeConsole();
                    if (!N.AttachConsole((uint)id.ClaudePid)) throw new InvalidOperationException("Test console attach failed.");
                    try
                    {
                        uint[] members = new uint[16];
                        uint count = N.GetConsoleProcessList(members, (uint)members.Length);
                        bool hasHost = false, hasClaude = false;
                        if (count > members.Length) throw new InvalidOperationException("Unexpected console members.");
                        for (int i = 0; i < count; i++) { hasHost |= members[i] == (uint)id.HostPid; hasClaude |= members[i] == (uint)id.ClaudePid; }
                        StringBuilder title = new StringBuilder(1024);
                        N.GetConsoleTitleW(title, (uint)title.Capacity);
                        if (!hasHost || !hasClaude || title.ToString().IndexOf("AutoContinue real test " + id.SessionId.Substring(0, 8), StringComparison.OrdinalIgnoreCase) < 0)
                            throw new InvalidOperationException("Private test console guard failed.");
                        string text;
                        ushort vk = 0;
                        uint modifiers = 0;
                        if (args[1] == "escape") { text = "\u001b"; vk = 27; }
                        else if (args[1] == "insert") { text = "i"; }
                        else if (args[1] == "draft") { text = "AUTOCONTINUE_DRAFT_TEST_ONLY"; }
                        else if (args[1] == "clear-draft") { text = "\u0015"; vk = 0x55; modifiers = 8; }
                        else throw new ArgumentException("Unknown test operation.");
                        using (SafeFileHandle input = N.CreateFileW("CONIN$", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
                        {
                            if (input.IsInvalid) throw new IOException("Test input handle failed.");
                            N.INPUT[] events = new N.INPUT[text.Length * 2];
                            for (int i = 0; i < text.Length; i++)
                            {
                                events[i * 2] = MakeKey(true, vk, text[i], modifiers);
                                events[i * 2 + 1] = MakeKey(false, vk, text[i], modifiers);
                            }
                            uint written;
                            if (!N.WriteConsoleInputW(input, events, (uint)events.Length, out written) || written != events.Length)
                                throw new IOException("Test input write failed.");
                            File.WriteAllText(resultPath, new JavaScriptSerializer().Serialize(new { Operation = args[1], Events = written, EnterSubmitted = false }), new UTF8Encoding(false));
                            return 0;
                        }
                    }
                    finally { N.FreeConsole(); }
                }
            }
            catch (Exception ex)
            {
                File.WriteAllText(resultPath, new JavaScriptSerializer().Serialize(new { Error = ex.Message }), new UTF8Encoding(false));
                return 1;
            }
        }

        private static N.INPUT MakeKey(bool down, ushort vk, char value, uint modifiers)
        {
            N.INPUT item = new N.INPUT();
            item.Type = 1;
            item.Key.Down = down ? 1 : 0;
            item.Key.Repeat = 1;
            item.Key.VirtualKey = vk;
            item.Key.Char = value;
            item.Key.Control = modifiers;
            return item;
        }

        private static class N
        {
            [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode, Size = 16)] internal struct KEY
            {
                [FieldOffset(0)] public int Down;
                [FieldOffset(4)] public ushort Repeat;
                [FieldOffset(6)] public ushort VirtualKey;
                [FieldOffset(8)] public ushort Scan;
                [FieldOffset(10)] public char Char;
                [FieldOffset(12)] public uint Control;
            }
            [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode, Size = 20)] internal struct INPUT
            {
                [FieldOffset(0)] public ushort Type;
                [FieldOffset(4)] public KEY Key;
            }
            [DllImport("kernel32.dll")] internal static extern bool FreeConsole();
            [DllImport("kernel32.dll")] internal static extern bool AttachConsole(uint pid);
            [DllImport("kernel32.dll")] internal static extern uint GetConsoleProcessList([Out] uint[] members, uint length);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern uint GetConsoleTitleW(StringBuilder title, uint size);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint create, uint flags, IntPtr template);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern bool WriteConsoleInputW(SafeFileHandle input, [In] INPUT[] events, uint count, out uint written);
        }
    }
}
