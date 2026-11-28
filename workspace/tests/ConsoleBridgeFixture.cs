using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace AutoContinueApp
{
    // A deliberately fake claude.exe, compiled only into a unique local temp directory.
    // It creates its OWN hidden console before drawing anything. It has no Claude
    // dependencies, no shell command execution, and no access to real user sessions.
    internal static class ConsoleBridgeFixture
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private const string PermissionStatusFooter = "⏵⏵ bypass permissions on · install gh for PR status · 1 shell · ← for agents · ↓ to manage";

        private static int Main(string[] args)
        {
            if (args.Length != 4) return 2;
            string mode = args[0];
            string readyPath = args[1];
            string resultPath = args[2];
            string stopName = args[3];
            StringBuilder text = new StringBuilder();
            int events = 0, enters = 0, clears = 0, modeSwitches = 0, selectedActions = 0;
            string submitted = String.Empty;
            bool isolated = false;
            long lastTextAt = -10000;
            bool holdQueuedInput = false;
            int enterAttempts = 0, animatedTick = -1, renderedFooter = 4, renderedCaretRow = 2, renderedCaretColumn = 2;
            string error = String.Empty;
            try
            {
                N.FreeConsole();
                if (!N.AllocConsole()) throw new Exception("fixture AllocConsole error");
                N.ShowWindow(N.GetConsoleWindow(), 0);
                uint[] members = new uint[8];
                uint count = N.GetConsoleProcessList(members, (uint)members.Length);
                isolated = count == 1 && members[0] == (uint)Process.GetCurrentProcess().Id;
                if (!isolated) throw new Exception("fixture console must be private");

                using (SafeFileHandle output = N.CreateFileW("CONOUT$", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
                using (SafeFileHandle input = N.CreateFileW("CONIN$", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
                using (EventWaitHandle stop = EventWaitHandle.OpenExisting(stopName))
                {
                    if (output.IsInvalid || input.IsInvalid) throw new Exception("fixture handle error");
                    N.SetConsoleTextAttribute(output, 7);
                    N.SetConsoleTitleW(mode == "title-busy" ? "⠋ AutoContinue fixture" : mode == "title-unknown" ? "AutoContinue fixture" : "✳ AutoContinue fixture");
                    N.INFO info;
                    if (!N.GetConsoleScreenBufferInfo(output, out info)) throw new Exception("fixture buffer error");
                    int width = info.Window.Right - info.Window.Left + 1;
                    int height = info.Window.Bottom - info.Window.Top + 1;
                    if (width < 40 || height < 6) throw new Exception("fixture console too small");
                    N.CELL[] cells = new N.CELL[width * height];
                    for (int i = 0; i < cells.Length; ++i) { cells[i].Char = ' '; cells[i].Attributes = 7; }
                    Put(cells, width, 0, "AutoContinue isolated fixture", 7);
                    Put(cells, width, 1, new string('─', width - 2), 7);
                    bool vim = mode.StartsWith("vim-", StringComparison.Ordinal);
                    bool menu = mode.StartsWith("menu", StringComparison.Ordinal);
                    bool unknown = mode.StartsWith("unknown-", StringComparison.Ordinal);
                    bool permissionStatus = mode.StartsWith("status-footer", StringComparison.Ordinal);
                    string editorMode = !vim ? String.Empty : mode.StartsWith("vim-visual-block-", StringComparison.Ordinal) ? "VISUAL BLOCK" : mode.StartsWith("vim-visual-line-", StringComparison.Ordinal) ? "VISUAL LINE" : mode.StartsWith("vim-visual-", StringComparison.Ordinal) ? "VISUAL" : mode.StartsWith("vim-insert-", StringComparison.Ordinal) ? "INSERT" : "NORMAL";
                    bool multiline = mode == "multiline" || mode.Contains("multiline");
                    bool draftMode = mode != "same-draft" && (mode == "draft" || multiline || mode.StartsWith("clear-", StringComparison.Ordinal) || mode.Contains("-draft"));
                    string content = draftMode ? "fixture draft" : mode == "same-draft" ? "继续" : mode == "placeholder" ? "Try \"summarize fixture\"" : String.Empty;
                    StringBuilder editor = new StringBuilder(mode == "placeholder" ? String.Empty : content);
                    Put(cells, width, 2, "❯ " + content, 7);
                    if (mode == "placeholder")
                        for (int i = 2; i < 2 + content.Length; ++i) cells[2 * width + i].Attributes = 8;
                    Put(cells, width, 3, new string('─', width - 2), 7);
                    Put(cells, width, 4, "? for shortcuts", 7);
                    if (multiline)
                    {
                        Put(cells, width, 3, "  second draft line".PadRight(width), 7);
                        Put(cells, width, 4, new string('─', width - 2), 7);
                        Put(cells, width, 5, "? for shortcuts", 7);
                        editor.Append("\nsecond draft line");
                    }
                    int footerRow = multiline ? 5 : 4;
                    if (vim) Put(cells, width, footerRow, ("-- " + editorMode + " -- · ? for shortcuts").PadRight(width), 7);
                    if (mode == "stale-footer")
                        Put(cells, width, footerRow, "-- INSERT -- ⏵⏵ bypass permissions on (shift+daboto cycle) · ← for agents".PadRight(width), 7);
                    if (permissionStatus)
                    {
                        if (width < PermissionStatusFooter.Length) throw new Exception("fixture status footer would be truncated");
                        Put(cells, width, 2, (">\u00A0" + content).PadRight(width), 7);
                        Put(cells, width, footerRow, (mode.Contains("partial") ?
                            "⏵⏵ bypass permissions on · install gh for PR status · 1 shell · ↓ to manage" : PermissionStatusFooter).PadRight(width), 7);
                        Put(cells, width, 0, (mode.Contains("busy") ? "Working... (esc to interrupt)" :
                            "✻ Baked for 2s · 1 shell still running").PadRight(width), 7);
                    }
                    if (mode == "fullscreen")
                    {
                        for (int i = 0; i < cells.Length; ++i) { cells[i].Char = ' '; cells[i].Attributes = 7; }
                        Put(cells, width, height - 3, new string('─', width), 7);
                        Put(cells, width, height - 2, ">\u00A0", 7);
                        cells[(height - 2) * width + 2].Attributes = 0x4007;
                        Put(cells, width, height - 1, "⏵⏵ bypass permissions on (shift+tab to cycle) · ← for agents", 7);
                    }
                    if (mode == "dialog") Put(cells, width, 4, "Permission required · ? for shortcuts".PadRight(width), 7);
                    if (mode == "historical-dialog") Put(cells, width, 0, "Do you want to proceed? quoted earlier".PadRight(width), 7);
                    if (menu)
                    {
                        Put(cells, width, 0, "Do you want to proceed?".PadRight(width), 7);
                        Put(cells, width, 1, "❯ 1. Yes".PadRight(width), 7);
                        Put(cells, width, 2, "  2. No".PadRight(width), 7);
                        Put(cells, width, 3, "Enter to select · Esc to cancel".PadRight(width), 7);
                        Put(cells, width, 4, String.Empty.PadRight(width), 7);
                    }
                    if (mode == "busy") Put(cells, width, 0, "Working... (esc to interrupt)", 7);
                    if (unknown) Put(cells, width, 2, "updated editor layout input:".PadRight(width), 7);
                    N.COORD dimensions = new N.COORD { X = (short)width, Y = (short)height };
                    N.RECT region = info.Window;
                    if (!N.WriteConsoleOutputW(output, cells, dimensions, new N.COORD(), ref region)) throw new Exception("fixture draw error");
                    short caret = (short)(mode == "empty-caret-before" ? 0 : draftMode || mode == "same-draft" ? 2 + content.Length : 2);
                    if (!N.SetConsoleCursorPosition(output, new N.COORD { X = (short)(info.Window.Left + (mode == "fullscreen" ? 4 : caret)), Y = (short)(info.Window.Top + (mode == "fullscreen" ? height - 5 : mode == "multiline" ? 3 : 2)) }))
                        throw new Exception("fixture caret error");
                    N.FlushConsoleInputBuffer(input);
                    if (mode.Contains("pending"))
                    {
                        N.INPUT[] queued = new N.INPUT[] { new N.INPUT { Type = 1, Key = new N.KEY { Down = 1, Repeat = 1, VirtualKey = 0x41, Char = 'a' } } };
                        uint queuedCount; N.WriteConsoleInputW(input, queued, 1, out queuedCount);
                    }
                    using (Process self = Process.GetCurrentProcess())
                        Write(readyPath, new { Pid = self.Id, StartTimeUtcTicks = self.StartTime.ToUniversalTime().Ticks, Isolated = isolated,
                            InputCells = CaptureInputCells(output) });

                    Stopwatch timeout = Stopwatch.StartNew();
                    while (timeout.ElapsedMilliseconds < 30000 && !stop.WaitOne(5))
                    {
                        if (mode == "submit-animated" && editor.Length > 0 && enters == 0 && animatedTick != (int)(timeout.ElapsedMilliseconds / 120))
                        {
                            animatedTick = (int)(timeout.ElapsedMilliseconds / 120);
                            cells[renderedCaretRow * width + renderedCaretColumn].Attributes = (ushort)(animatedTick % 2 == 0 ? 0x4007 : 7);
                            Put(cells, width, renderedFooter, ("? for shortcuts · background status " + animatedTick).PadRight(width), 7);
                            N.SetConsoleTitleW("✳ AutoContinue fixture " + animatedTick);
                            region = info.Window;
                            N.WriteConsoleOutputW(output, cells, dimensions, new N.COORD(), ref region);
                        }
                        uint pending;
                        if (!N.GetNumberOfConsoleInputEvents(input, out pending)) throw new Exception("fixture input status error");
                        if (pending == 0 || holdQueuedInput) continue;
                        if (mode.Contains("pending")) continue;
                        N.INPUT[] batch = new N.INPUT[Math.Min(pending, 1024u)];
                        uint read;
                        if (!N.ReadConsoleInputW(input, batch, (uint)batch.Length, out read)) throw new Exception("fixture input read error");
                        bool typed = false;
                        for (int i = 0; i < read; ++i)
                        {
                            if (batch[i].Type != 1) continue;
                            ++events;
                            if (batch[i].Key.Down == 0) continue;
                            bool modeKey = vim && ((editorMode.StartsWith("VISUAL", StringComparison.Ordinal) && batch[i].Key.VirtualKey == 0x1B) ||
                                (editorMode == "NORMAL" && batch[i].Key.Char == 'i'));
                            if (modeKey)
                            {
                                ++modeSwitches;
                                if (mode.Contains("switch-cancel")) File.WriteAllText(resultPath + ".mode", "1", Utf8);
                                if (mode.Contains("switch-timeout") || mode.Contains("switch-cancel")) continue;
                                editorMode = editorMode.StartsWith("VISUAL", StringComparison.Ordinal) ? "NORMAL" : "INSERT";
                                Put(cells, width, footerRow, (mode.Contains("switch-unlabeled") ? "? for shortcuts" : "-- " + editorMode + " -- · ? for shortcuts").PadRight(width), 7);
                                if (mode.Contains("switch-busy")) Put(cells, width, 0, "Working... (esc to interrupt)".PadRight(width), 7);
                                if (mode.Contains("switch-dialog")) Put(cells, width, 0, "Permission required".PadRight(width), 7);
                                region = info.Window;
                                N.WriteConsoleOutputW(output, cells, dimensions, new N.COORD(), ref region);
                            }
                            else if (batch[i].Key.VirtualKey == 0x43 && batch[i].Key.Char == '\u0003' && (batch[i].Key.Control & 8) != 0)
                            {
                                ++clears;
                                if (mode == "menu-stuck") continue;
                                if (mode.Contains("clear-cancel")) File.WriteAllText(resultPath + ".cleared", "1", Utf8);
                                if (mode.Contains("clear-timeout") || mode.Contains("clear-cancel")) continue;
                                 editor.Clear();
                                 // Ctrl+C 可让 Vim 从 INSERT 回到命令/选区模式；
                                 // 验证清空前后两段模式准备累计到同一份回执。
                                 if (mode.Contains("clear-reset-normal") || mode.Contains("clear-reset-visual"))
                                 {
                                     editorMode = mode.Contains("clear-reset-normal") ? "NORMAL" : "VISUAL";
                                     Put(cells, width, footerRow, ("-- " + editorMode + " -- · ? for shortcuts").PadRight(width), 7);
                                 }
                                 if (menu)
                                {
                                    menu = false;
                                    Put(cells, width, 0, "selection canceled".PadRight(width), 7);
                                    Put(cells, width, 1, new string('─', width - 2).PadRight(width), 7);
                                    Put(cells, width, 3, new string('─', width - 2).PadRight(width), 7);
                                    Put(cells, width, 4, "? for shortcuts".PadRight(width), 7);
                                }
                                for (int y = 2; y <= (multiline ? 3 : 2); ++y)
                                    Put(cells, width, y, (y == 2 ? unknown ? "updated editor layout input:" : "❯ " : String.Empty).PadRight(width), 7);
                                if (mode == "dialog") Put(cells, width, 4, "? for shortcuts".PadRight(width), 7);
                                if (mode.Contains("clear-busy"))
                                    Put(cells, width, 0, "Working... (esc to interrupt)".PadRight(width), 7);
                                if (mode.Contains("clear-dialog"))
                                {
                                    menu = true;
                                    Put(cells, width, 0, "Permission required".PadRight(width), 7);
                                    Put(cells, width, 1, "❯ 1. Yes".PadRight(width), 7);
                                    Put(cells, width, 2, "  2. No".PadRight(width), 7);
                                    Put(cells, width, 3, "Enter to select".PadRight(width), 7);
                                }
                                if (mode.Contains("clear-redraw"))
                                    Put(cells, width, 0, "earlier response revealed by input shrink".PadRight(width), 7);
                                region = info.Window;
                                N.WriteConsoleOutputW(output, cells, dimensions, new N.COORD(), ref region);
                                N.SetConsoleCursorPosition(output, new N.COORD { X = (short)(info.Window.Left + 2), Y = (short)(info.Window.Top + 2) });
                            }
                            else if (batch[i].Key.VirtualKey == 13 && batch[i].Key.Char == '\r')
                            {
                                ++enterAttempts;
                                // Claude 将紧随突发文字的回车当成粘贴中的换行。
                                // 仅检查事件数的旧 fixture 看不到这种“入队但未提交”。
                                if (mode.StartsWith("paste-submit", StringComparison.Ordinal) && timeout.ElapsedMilliseconds - lastTextAt < 400)
                                { editor.Append('\n'); continue; }
                                if (mode == "submit-no-ack" || (mode == "submit-ignore-first-enter" && enterAttempts == 1)) continue;
                                if (menu) ++selectedActions;
                                ++enters; submitted = editor.ToString();
                                editor.Clear();
                                for (int cell = 0; cell < cells.Length; ++cell) { cells[cell].Char = ' '; cells[cell].Attributes = 7; }
                                Put(cells, width, 0, "Working... (esc to interrupt)", 7);
                                Put(cells, width, 1, new string('─', width), 7);
                                Put(cells, width, 2, "❯ ", 7);
                                Put(cells, width, 3, new string('─', width), 7);
                                Put(cells, width, 4, "? for shortcuts", 7);
                                region = info.Window;
                                N.WriteConsoleOutputW(output, cells, dimensions, new N.COORD(), ref region);
                                N.SetConsoleCursorPosition(output, new N.COORD { X = (short)(info.Window.Left + 2), Y = (short)(info.Window.Top + 2) });
                                // A second helper must see busy rather than an unchanged
                                // empty fixture and accidentally submit the same turn twice.
                                N.SetConsoleTitleW("⠋ AutoContinue fixture");
                            }
                            else if (batch[i].Key.Char != '\0')
                            {
                                text.Append(batch[i].Key.Char); editor.Append(batch[i].Key.Char);
                                lastTextAt = timeout.ElapsedMilliseconds; typed = true;
                            }
                        }
                        if (typed && enters == 0)
                        {
                            // 真实编辑器会在消费文字后重排输入框；为分阶段提交提供可见证据。
                            for (int cell = 0; cell < cells.Length; ++cell) { cells[cell].Char = ' '; cells[cell].Attributes = 7; }
                            string rendered = editor.ToString() + (mode == "submit-foreign-input" ? " user edit" : String.Empty);
                            Put(cells, width, 0, mode == "submit-busy" ? "Working... (esc to interrupt)" : "AutoContinue isolated fixture", 7);
                            Put(cells, width, 1, new string('─', width), 7);
                            int renderedRow = 2, offset = 0;
                            do
                            {
                                string prefix = renderedRow == 2 ? "❯ " : mode == "submit-softwrap-zero" ? String.Empty : "  ";
                                int length = Math.Min(width - prefix.Length, rendered.Length - offset);
                                Put(cells, width, renderedRow, prefix + rendered.Substring(offset, length), 7);
                                renderedCaretColumn = Math.Min(width - 1, prefix.Length + length);
                                offset += length;
                                if (offset < rendered.Length) ++renderedRow;
                            } while (offset < rendered.Length && renderedRow < height - 3);
                            Put(cells, width, renderedRow + 1, new string('─', width), 7);
                            Put(cells, width, renderedRow + 2, "? for shortcuts", 7);
                            renderedFooter = renderedRow + 2;
                            renderedCaretRow = renderedRow;
                            if (mode == "submit-dialog") Put(cells, width, renderedRow + 2, "Permission required · Enter to select", 7);
                            if (mode == "submit-title-busy") N.SetConsoleTitleW("⠋ AutoContinue fixture");
                            region = info.Window;
                            N.WriteConsoleOutputW(output, cells, dimensions, new N.COORD(), ref region);
                            N.SetConsoleCursorPosition(output, new N.COORD { X = (short)(info.Window.Left + renderedCaretColumn), Y = (short)(info.Window.Top + renderedRow) });
                            if (mode == "submit-cancel") File.WriteAllText(resultPath + ".text", "1", Utf8);
                            if (mode == "submit-queued")
                            {
                                N.INPUT[] queued = new N.INPUT[] { new N.INPUT { Type = 1, Key = new N.KEY { Down = 1, Repeat = 1, VirtualKey = 0x41, Char = 'a' } } };
                                uint queuedCount; N.WriteConsoleInputW(input, queued, 1, out queuedCount); holdQueuedInput = true;
                            }
                        }
                    }
                }
            }
            catch (Exception exception) { error = exception.Message; }
            finally
            {
                Write(resultPath, new { Isolated = isolated, Text = text.ToString(), Submitted = submitted, ClearCount = clears, ModeSwitchCount = modeSwitches, EventCount = events, EnterCount = enters, SelectedActions = selectedActions, Error = error });
                N.FreeConsole();
            }
            return error.Length == 0 ? 0 : 1;
        }

        private static string CaptureInputCells(SafeFileHandle output)
        {
            N.INFO info;
            if (!N.GetConsoleScreenBufferInfo(output, out info)) return "read-info-error";
            int width = info.Window.Right - info.Window.Left + 1;
            int height = info.Window.Bottom - info.Window.Top + 1;
            var cells = new N.CELL[width * height];
            N.RECT region = info.Window;
            if (!N.ReadConsoleOutputW(output, cells, new N.COORD { X = (short)width, Y = (short)height }, new N.COORD(), ref region)) return "read-cells-error";
            var text = new StringBuilder();
            text.Append("cursor=").Append(info.Cursor.X).Append(',').Append(info.Cursor.Y).Append("; row2=");
            for (int x = 0; x < Math.Min(width, 12); ++x)
                text.Append(((int)cells[width * 2 + x].Char).ToString("x4")).Append('/').Append(cells[width * 2 + x].Attributes.ToString("x4")).Append(' ');
            return text.ToString();
        }

        private static void Put(N.CELL[] cells, int width, int row, string text, ushort attributes)
        {
            for (int x = 0; x < Math.Min(text.Length, width); ++x)
            {
                cells[row * width + x].Char = text[x];
                cells[row * width + x].Attributes = attributes;
            }
        }

        private static void Write(string path, object value)
        {
            File.WriteAllText(path + ".tmp", Json.Serialize(value), Utf8);
            File.Move(path + ".tmp", path);
        }

        private static class N
        {
            [StructLayout(LayoutKind.Sequential)] internal struct COORD { public short X, Y; }
            [StructLayout(LayoutKind.Sequential)] internal struct RECT { public short Left, Top, Right, Bottom; }
            [StructLayout(LayoutKind.Sequential)] internal struct INFO { public COORD Size, Cursor; public ushort Attributes; public RECT Window; public COORD Maximum; }
            [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode, Size = 4)] internal struct CELL { [FieldOffset(0)] public char Char; [FieldOffset(2)] public ushort Attributes; }
            [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode, Size = 16)] internal struct KEY {
                [FieldOffset(0)] public int Down; [FieldOffset(4)] public ushort Repeat;
                [FieldOffset(6)] public ushort VirtualKey; [FieldOffset(8)] public ushort ScanCode;
                [FieldOffset(10)] public char Char; [FieldOffset(12)] public uint Control;
            }
            [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode, Size = 20)] internal struct INPUT { [FieldOffset(0)] public ushort Type; [FieldOffset(4)] public KEY Key; }

            [DllImport("kernel32.dll")] internal static extern bool FreeConsole();
            [DllImport("kernel32.dll")] internal static extern bool AllocConsole();
            [DllImport("kernel32.dll")] internal static extern IntPtr GetConsoleWindow();
            [DllImport("user32.dll")] internal static extern bool ShowWindow(IntPtr window, int show);
            [DllImport("kernel32.dll")] internal static extern uint GetConsoleProcessList([Out] uint[] members, uint size);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint create, uint flags, IntPtr template);
            [DllImport("kernel32.dll")] internal static extern bool SetConsoleTextAttribute(SafeFileHandle output, ushort attributes);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern bool SetConsoleTitleW(string title);
            [DllImport("kernel32.dll")] internal static extern bool GetConsoleScreenBufferInfo(SafeFileHandle output, out INFO info);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern bool WriteConsoleOutputW(SafeFileHandle output, [In] CELL[] cells, COORD size, COORD origin, ref RECT region);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern bool ReadConsoleOutputW(SafeFileHandle output, [Out] CELL[] cells, COORD size, COORD origin, ref RECT region);
            [DllImport("kernel32.dll")] internal static extern bool SetConsoleCursorPosition(SafeFileHandle output, COORD caret);
            [DllImport("kernel32.dll")] internal static extern bool FlushConsoleInputBuffer(SafeFileHandle input);
            [DllImport("kernel32.dll")] internal static extern bool GetNumberOfConsoleInputEvents(SafeFileHandle input, out uint count);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern bool ReadConsoleInputW(SafeFileHandle input, [Out] INPUT[] records, uint length, out uint read);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern bool WriteConsoleInputW(SafeFileHandle input, [In] INPUT[] records, uint length, out uint written);
        }
    }
}
