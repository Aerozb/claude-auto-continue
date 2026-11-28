using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace AutoContinueApp
{
    // Pure screen fixtures plus pre-attachment helper validation. These tests never
    // attach to a Claude console and never submit input to a live process.
    public static class ConsoleBridgeTests
    {
        private static readonly List<string> Results = new List<string>();
        private static int failures;
        private static readonly string Rule = new string('─', 70);

        private static void Check(string name, bool passes)
        {
            Results.Add((passes ? "PASS " : "FAIL ") + name);
            if (!passes) ++failures;
        }

        private static ConsoleScreenSnapshot Screen(string[] lines, int row, int column, bool attributes)
        {
            int width = 80;
            foreach (string line in lines) width = Math.Max(width, line.Length);
            ConsoleScreenSnapshot screen = new ConsoleScreenSnapshot {
                Rows = new string[lines.Length], Width = width, CursorRow = row, CursorColumn = column, DefaultAttributes = 7
            };
            if (attributes) screen.Attributes = new ushort[lines.Length][];
            for (int y = 0; y < lines.Length; ++y)
            {
                screen.Rows[y] = lines[y].PadRight(width);
                if (attributes)
                {
                    screen.Attributes[y] = new ushort[width];
                    for (int x = 0; x < width; ++x) screen.Attributes[y][x] = 7;
                }
            }
            return screen;
        }

        private static ConsoleScreenSnapshot Modern(string input)
        {
            return Screen(new string[] { "Claude Code", Rule, "❯ " + input, Rule, "  ? for shortcuts" }, 2, 2 + input.Length, true);
        }

        // Anonymized geometry/cells from an actual 120x36 Claude 2.1.240 native
        // console with fullscreen, Vim, and light-daltonized settings preserved.
        private static ConsoleScreenSnapshot FullscreenVim(string input, string mode)
        {
            string[] rows = new string[36];
            for (int y = 0; y < rows.Length; ++y) rows[y] = String.Empty;
            rows[1] = "Claude Code v2.1.240";
            rows[8] = "> Reply exactly FIXTURE_READY.";
            rows[10] = "●●FIXTURE_READY";
            rows[12] = "✻ Baked for 2s";
            rows[32] = new string('─', 106) + " Claude Code ─";
            rows[33] = ">\u00A0" + input;
            rows[34] = new string('─', 120);
            rows[35] = "  -- " + mode + " -- ⏸ manual mode on ··←←for agents";
            ConsoleScreenSnapshot screen = Screen(rows, 33, 2 + input.Length, true);
            screen.Attributes[10][0] = 0x0107; screen.Attributes[10][1] = 0x0207;
            int dot = screen.Rows[35].IndexOf('·');
            int arrow = screen.Rows[35].IndexOf('←');
            screen.Attributes[35][dot] = 0x0107; screen.Attributes[35][dot + 1] = 0x0207;
            screen.Attributes[35][arrow] = 0x0107; screen.Attributes[35][arrow + 1] = 0x0207;
            if (input.Length == 0) screen.Attributes[33][2] = 0x4007;
            return screen;
        }

        // Anonymized 211x46 layout observed in the current fullscreen Claude
        // build. The native cursor is on the upper rule; the prompt cell carries
        // the reverse-video caret, and the footer is wrapped by horizontal
        // decoration instead of using the older manual-mode footer.
        private static ConsoleScreenSnapshot CursorAboveFullscreen(string input, string mode, bool visualCaret,
            int cursorRow, int cursorColumn)
        {
            const int width = 211;
            const int height = 46;
            string[] rows = new string[height];
            for (int y = 0; y < height; ++y) rows[y] = String.Empty;
            rows[43] = new string('─', width);
            rows[44] = ">\u00A0" + input;
            rows[45] = "──-- " + mode + " --─⏵⏵ bypass permissions on (shift+tab to cycle) · ← for agents";
            ConsoleScreenSnapshot screen = Screen(rows, cursorRow, cursorColumn, true);
            screen.Width = width;
            screen.Rows[43] = rows[43].PadRight(width);
            screen.Rows[44] = rows[44].PadRight(width);
            screen.Rows[45] = rows[45].PadRight(width);
            for (int x = 0; x < width; ++x) screen.Attributes[43][x] = 8;
            if (visualCaret) screen.Attributes[44][2] = 0x4007;
            return screen;
        }

        private static HelperResponse Parse(ConsoleScreenSnapshot screen)
        {
            return ConsoleBridge.ParseScreen(screen, "✳ Claude Code", "继续", true);
        }

        private const string PermissionStatusFooter = "  ⏵⏵ bypass permissions on · install gh for PR status · 1 shell · ← for agents · ↓ to manage";

        // 2026-09-22 实机的 120×30 布局；只保留几何和状态栏，不保存会话正文。
        private static ConsoleScreenSnapshot PermissionStatus(string input, string footer)
        {
            string[] rows = new string[30];
            for (int y = 0; y < rows.Length; ++y) rows[y] = String.Empty;
            rows[24] = "✻ Baked for 18m 44s · done 18:32 · 1 shell still running";
            rows[26] = new string('─', 120);
            rows[27] = ">\u00A0" + input;
            rows[28] = new string('─', 120);
            rows[29] = footer;
            ConsoleScreenSnapshot screen = Screen(rows, 27, 2 + input.Length, true);
            for (int x = 0; x < screen.Width; ++x)
                screen.Attributes[26][x] = screen.Attributes[28][x] = 8;
            return screen;
        }

        private static void PermissionStatusCases()
        {
            ConsoleScreenSnapshot screen = PermissionStatus(String.Empty, PermissionStatusFooter);
            Reason("real permission footer with PR, shell and manage status", screen, "ready");
            HelperResponse actual = Parse(screen);
            Check("permission status recognition is read-only and retains native geometry",
                actual.InputRecognized && actual.IsIdle && !actual.Sent && actual.EventsWritten == 0 &&
                screen.Width == 120 && screen.Rows.Length == 30 && screen.CursorRow == 27 && screen.CursorColumn == 2);

            foreach (string footer in new string[] {
                "⏵⏵ bypass permissions on · ← for agents",
                "⏵⏵ bypass permissions on · install gh for PR status · ← for agents",
                "⏵⏵ bypass permissions on · 2 shells · ← for agents · ↓ to manage",
                "⏵⏵ bypass permissions on · 2 shells · install gh for PR status · ← for agents",
                "⏵ bypass permissions on (shift+daboto cycle) · 1 shell · ←for agents · ↓to manage",
                "──-- INSERT -- ⏵⏵ bypass permissions on · 1 shell · ← for agents · ↓ to manage" })
                Reason("complete permission status variant " + footer, PermissionStatus(String.Empty, footer), "ready");

            foreach (string draft in new string[] { "private draft", "继续", "Permission required", "\u00A0" })
                Reason("permission status preserves draft " + draft, PermissionStatus(draft, PermissionStatusFooter), "draft-present");
            screen = PermissionStatus("private draft", PermissionStatusFooter);
            Check("permission status ordinary replacement requires the existing opt-in",
                ConsoleBridge.ParseScreen(screen, "✳ Claude Code", "继续", true, false, true).ReasonCode == "ready");
            screen = PermissionStatus(String.Empty, PermissionStatusFooter); screen.CursorColumn = 3;
            Reason("permission status moved native caret retains draft protection", screen, "draft-present");
            screen = PermissionStatus(String.Empty, PermissionStatusFooter); screen.CursorRow = 26;
            Reason("permission status stale native caret without visual evidence stays unknown", screen, "input-unrecognized");
            screen.Attributes[27][2] = 0x4007;
            Reason("permission status fullscreen visual caret retains support", screen, "ready");

            screen = PermissionStatus(String.Empty, PermissionStatusFooter);
            screen.Rows[24] = "Working... (esc to interrupt)".PadRight(screen.Width);
            Reason("permission status does not override active task interrupt hint", screen, "busy-screen");
            Check("permission status does not override busy title",
                ConsoleBridge.ParseScreen(PermissionStatus(String.Empty, PermissionStatusFooter), "⠋ Claude Code", "继续", true).ReasonCode == "title-busy");
            foreach (string mode in new string[] { "NORMAL", "VISUAL", "VISUAL LINE", "VISUAL BLOCK" })
                Reason("permission status retains Vim " + mode + " gate",
                    PermissionStatus(String.Empty, "-- " + mode + " -- " + PermissionStatusFooter.Trim()), "editor-not-insert");

            foreach (string footer in new string[] {
                "⏵⏵ bypass permissions on · install gh for PR status · 1 shell · ↓ to manage",
                "⏵⏵ bypass permissions on · install gh · ← for agents",
                "⏵⏵ bypass permissions on · many shells · ← for agents",
                "⏵⏵ bypass permissions on · 1000000 shells · ← for agents",
                "⏵⏵ bypass permissions on · 1 shell · 2 shells · ← for agents",
                "⏵⏵ bypass permissions on · install gh for PR status · install gh for PR status · ← for agents",
                "⏵⏵ bypass permissions on · · ← for agents",
                "⏵⏵ bypass permissions on · ← for agents · unexpected tail",
                "⏵⏵ bypass permissions on · ← for agents · ↓ to manage · ↓ to manage",
                "⏵⏵ bypass permissions on · ↓ to manage · ← for agents",
                "bypass permissions on · 1 shell · ← for agents" })
                Reason("incomplete or unrelated permission status stays unknown " + footer,
                    PermissionStatus(String.Empty, footer), "input-unrecognized");

            screen = Screen(new string[] { ">\u00A0", PermissionStatusFooter }, 0, 2, true);
            Reason("permission status does not authenticate a bare shell prompt", screen, "input-unrecognized");
            screen = Screen(new string[] { "Do you want to proceed?", "❯ 1. Yes", "  2. No", "Enter to select", PermissionStatusFooter }, 1, 2, true);
            Reason("current choice menu remains blocked with permission status", screen, "dialog");
            Check("changing shell status is not a new Claude response",
                Parse(PermissionStatus(String.Empty, PermissionStatusFooter)).ActivitySignature ==
                Parse(PermissionStatus(String.Empty, PermissionStatusFooter.Replace("1 shell", "2 shells"))).ActivitySignature);
        }

        private static void Reason(string name, ConsoleScreenSnapshot screen, string code)
        {
            HelperResponse response = Parse(screen);
            Check(name, response.ReasonCode == code && !response.Sent && response.InputText == String.Empty);
        }

        private static void GuardedReason(string name, ConsoleScreenSnapshot screen, string code)
        {
            HelperResponse response = ConsoleBridge.ParseScreen(screen, "✳ Claude Code", "继续", true, true);
            Check(name, response.ReasonCode == code && !response.Sent && response.InputText == String.Empty);
        }

        private static HelperRequest Request()
        {
            return new HelperRequest {
                Operation = "send", TargetPid = 1, TargetStartTimeUtcTicks = DateTime.UtcNow.Ticks,
                Message = "继续", RequireIdleTitle = true, CancelEventName = "Local\\AutoContinue.Cancel." + Guid.NewGuid().ToString("N")
            };
        }

        private static void ParserCases()
        {
            Check("Win32 input record size, alignment and screen structures", ConsoleBridge.HasExpectedNativeLayout());
            Reason("new chevron prompt with dividers and Claude footer", Modern(String.Empty), "ready");
            ConsoleScreenSnapshot screen = Screen(new string[] { Rule, "> ", Rule, "? for shortcuts" }, 1, 2, false);
            Reason("classic greater-than prompt with dividers", screen, "ready");
            screen = Screen(new string[] { "╭────────────────────╮", "│ >                  │", "╰────────────────────╯" }, 1, 4, true);
            Reason("rounded input box without footer", screen, "ready");
            screen = Screen(new string[] { "+--------------------+", "| >                  |", "+--------------------+" }, 1, 4, false);
            Reason("ASCII input box", screen, "ready");
            screen = Screen(new string[] { "❯ ", "  ? for shortcuts" }, 0, 2, false);
            Reason("unboxed Claude prompt requires its footer", screen, "ready");

            Reason("ordinary user draft stays untouched", Modern("user secret draft"), "draft-present");
            Reason("draft equal to configured message stays untouched", Modern("继续"), "draft-present");
            screen = Modern("继续"); screen.CursorColumn = 2;
            Reason("matching draft with caret at beginning stays untouched", screen, "draft-present");
            screen = Modern("继续 ");
            Reason("matching draft plus spaces stays untouched", screen, "draft-present");
            screen = Modern("   ");
            Reason("spaces with moved caret are not an empty input", screen, "draft-present");
            screen = Modern(String.Empty); screen.CursorColumn = 0;
            Reason("caret before prompt is not treated as empty", screen, "draft-present");
            screen = Modern(String.Empty); screen.CursorRow = 4;
            Reason("caret in footer is not an input prompt", screen, "input-unrecognized");
            screen = Modern(String.Empty); screen.CursorRow = -1;
            Reason("caret above visible viewport", screen, "input-unrecognized");
            screen = Modern(String.Empty); screen.CursorRow = 50;
            Reason("caret below visible viewport", screen, "input-unrecognized");
            screen = Modern(String.Empty); screen.CursorColumn = screen.Width;
            Reason("caret outside visible width", screen, "input-unrecognized");
            screen = Modern(String.Empty); screen.ViewportLeft = 5;
            Reason("horizontally scrolled input is ambiguous", screen, "input-unrecognized");
            screen = Screen(new string[] { Rule, "❯ ", "  second draft line", Rule, "? for shortcuts" }, 1, 2, true);
            Reason("multiline draft remains untouched even with empty first line", screen, "draft-present");
            screen = Screen(new string[] { Rule, "❯ first line", "  second line", Rule, "? for shortcuts" }, 2, 8, true);
            Reason("caret on wrapped or multiline continuation", screen, "draft-present");
            screen = Screen(new string[] { Rule, "❯ ", "  ", Rule, "? for shortcuts" }, 2, 2, true);
            Reason("empty continuation line remains protected", screen, "draft-present");
            screen = Screen(new string[] { "╭────────────────────╮", "│ >                  │", "│   protected draft  │", "╰────────────────────╯" }, 1, 4, false);
            Reason("boxed multiline draft", screen, "draft-present");

            screen = Screen(new string[] { "assistant text", "> " }, 1, 2, false);
            Reason("unanchored assistant blockquote is not an input", screen, "input-unrecognized");
            screen = Screen(new string[] { "C:\\work> ", "? for shortcuts" }, 0, 9, false);
            Reason("cmd prompt is not Claude input", screen, "input-unrecognized");
            screen = Screen(new string[] { "PS C:\\work> ", "? for shortcuts" }, 0, 12, false);
            Reason("PowerShell prompt is not Claude input", screen, "input-unrecognized");
            screen = Screen(new string[] { Rule, "  ❯ ", Rule, "? for shortcuts" }, 1, 4, false);
            Reason("indented draft marker is not a new Claude input", screen, "input-unrecognized");
            Reason("missing screen blocks sending", null, "console-unreadable");
            Reason("empty screen blocks sending", new ConsoleScreenSnapshot { Rows = new string[0] }, "console-unreadable");
            Reason("incomplete row blocks sending", new ConsoleScreenSnapshot { Rows = new string[] { null } }, "console-unreadable");

            string[] idle = new string[] { "✳ Claude", "* Claude", "  ✳ task title" };
            foreach (string title in idle) Check("positive idle marker " + title[title.Length - 1], ConsoleBridge.ClassifyTitle(title) == 1);
            string[] busy = new string[] { "◐ task", "◓ task", "◑ task", "◒ task", "⠋ Claude", "⠏ Claude", "⣾ Claude", "✻ task" };
            foreach (string title in busy) Check("busy title " + title[0], ConsoleBridge.ClassifyTitle(title) == -1);
            Check("empty title is unknown", ConsoleBridge.ClassifyTitle(String.Empty) == 0);
            Check("ordinary title is unknown", ConsoleBridge.ClassifyTitle("Claude Code") == 0);
            Check("elevated Chinese busy title retains the spinner gate", ConsoleBridge.ClassifyTitle("管理员: ◑ Claude Code") == -1);
            Check("elevated English idle title retains the idle marker", ConsoleBridge.ClassifyTitle("Administrator: ✳ Claude Code") == 1);
            Check("ordinary caption containing an admin word is not stripped", ConsoleBridge.ClassifyTitle("Project Administrator: ✳ Claude Code") == 0);
            Check("strict unknown title blocks", ConsoleBridge.ParseScreen(Modern(String.Empty), "", "继续", true).ReasonCode == "title-unknown");
            Check("unchecked title gate still needs valid empty input", ConsoleBridge.ParseScreen(Modern(String.Empty), "", "继续", false).ReasonCode == "ready");
            Check("known busy title blocks even with title gate unchecked", ConsoleBridge.ParseScreen(Modern(String.Empty), "⠋ task", "继续", false).ReasonCode == "title-busy");

            string[] dialogs = new string[] { "Do you want to proceed?", "1. Yes", "❯ 2. No", "Do you trust this folder?",
                "Permission required", "Enter to select", "Esc to reject", "请选择一个选项", "是否允许执行命令？", "[y/n]" };
            foreach (string dialog in dialogs)
            {
                screen = Modern(String.Empty); screen.Rows[4] = (dialog + " · ? for shortcuts").PadRight(screen.Width);
                HelperResponse response = Parse(screen);
                Check("dialog fixture " + Array.IndexOf(dialogs, dialog), response.ReasonCode == "dialog" && response.DialogLike && !response.Sent);
            }
            string[] tallDialog = new string[100];
            for (int i = 0; i < tallDialog.Length; ++i) tallDialog[i] = String.Empty;
            tallDialog[0] = "1. Yes"; tallDialog[95] = Rule; tallDialog[96] = "❯ "; tallDialog[97] = Rule; tallDialog[98] = "? for shortcuts";
            Reason("historical numbered answer above current editor is not active dialog", Screen(tallDialog, 96, 2, false), "ready");
            screen = Modern(String.Empty); screen.Rows[0] = "Thinking… (esc to interrupt)".PadRight(screen.Width);
            Reason("busy screen overrides idle-looking title", screen, "busy-screen");
            string[] tallBusy = new string[50];
            for (int i = 0; i < tallBusy.Length; ++i) tallBusy[i] = String.Empty;
            tallBusy[0] = "Working… (esc to interrupt)"; tallBusy[1] = Rule; tallBusy[2] = "❯ "; tallBusy[3] = Rule; tallBusy[4] = "? for shortcuts";
            Reason("busy status is checked before blank viewport padding", Screen(tallBusy, 2, 2, false), "busy-screen");
            // 回归：会话把 thinking/working/正在处理 等词当正文或引文显示（如页面翻译、
            // 代码、聊天记录）时，没有中断提示就不能判忙碌，否则空闲会被误判为“正在工作”而一直暂缓发送。
            foreach (string quoted in new string[] {
                "\"Postbot is thinking…\"", "Working offline", "正在处理的订单列表",
                "the running total below", "processing.md" })
            {
                ConsoleScreenSnapshot idleQuote = Modern(String.Empty);
                idleQuote.Rows[0] = quoted.PadRight(idleQuote.Width);
                Reason("quoted activity word without interrupt hint stays idle: " + quoted, idleQuote, "ready");
            }
            ConsoleScreenSnapshot ctrlBusy = Modern(String.Empty);
            ctrlBusy.Rows[0] = "Compacting… (ctrl+c to interrupt)".PadRight(ctrlBusy.Width);
            Reason("ctrl+c interrupt hint still marks busy", ctrlBusy, "busy-screen");

            string placeholder = "Try \"summarize this project\"";
            screen = Modern(placeholder); screen.CursorColumn = 2;
            Reason("same hint characters typed as a real draft", screen, "draft-present");
            for (int x = 2; x < 2 + placeholder.Length; ++x) screen.Attributes[2][x] = 8;
            Reason("known dim placeholder with caret at input start", screen, "ready");
            screen.CursorColumn = 3;
            Reason("dim text with moved caret is protected", screen, "draft-present");
            screen.CursorColumn = 2; screen.DefaultAttributes = 8;
            Reason("dim-looking text identical to normal text style is protected", screen, "draft-present");
            screen.DefaultAttributes = 7; screen.Attributes[2][7] = 7;
            Reason("mixed placeholder and actual typed text is protected", screen, "draft-present");
            screen.Attributes = null;
            Reason("unknown placeholder attributes are protected", screen, "draft-present");
            screen = Modern("Try \"continue\""); screen.CursorColumn = 2; screen.Attributes[2] = new ushort[2];
            Reason("incomplete placeholder attributes are protected", screen, "draft-present");
            screen = Modern("random gray draft"); screen.CursorColumn = 2;
            for (int x = 2; x < 19; ++x) screen.Attributes[2][x] = 8;
            Reason("arbitrary gray draft is never a placeholder", screen, "draft-present");

            screen = Modern(String.Empty);
            screen.Rows[2] = "❯❯ ".PadRight(screen.Width);
            screen.Attributes[2][0] = 0x0107; screen.Attributes[2][1] = 0x0207;
            screen.CursorColumn = 3;
            Reason("double-cell prompt glyph uses native trailing-cell metadata", screen, "ready");
            screen = Modern(String.Empty);
            string doubled = "是是否否允允许许";
            screen.Rows[4] = (doubled + " ? for shortcuts").PadRight(screen.Width);
            for (int x = 0; x < doubled.Length; ++x) screen.Attributes[4][x] = (ushort)(x % 2 == 0 ? 0x0107 : 0x0207);
            Reason("Chinese permission text ignores DBCS trailing cells", screen, "dialog");
            screen = Modern("继继续续");
            for (int x = 2; x < 6; ++x) screen.Attributes[2][x] = (ushort)(x % 2 == 0 ? 0x0107 : 0x0207);
            Reason("double-width Chinese draft stays protected", screen, "draft-present");

            string[] invalidMessages = new string[] { null, "", " ", "a\nb", "a\rb", "a\tb", "a\0b", "a\u001Bb", "a\u007Fb", "a\u2028b", "a\u2029b", "\uD800", "\uDC00", new string('x', 501) };
            foreach (string invalid in invalidMessages)
                Check("parser rejects invalid single-line message " + Array.IndexOf(invalidMessages, invalid),
                    ConsoleBridge.ParseScreen(Modern(String.Empty), "✳ Claude", invalid, true).ReasonCode == "invalid-request");
            Check("Unicode message with paired surrogate is valid", ConsoleBridge.ParseScreen(Modern(String.Empty), "✳ Claude", "继续 😀", true).ReasonCode == "ready");
        }

        private static void FullscreenVimCases()
        {
            ConsoleScreenSnapshot screen = FullscreenVim(String.Empty, "INSERT");
            Reason("real fullscreen Vim INSERT layout with NBSP, caption and DBCS footer", screen, "ready");
            Check("real fullscreen fixture retains native viewport and caret", screen.Width == 120 && screen.Rows.Length == 36 && screen.CursorRow == 33 && screen.CursorColumn == 2);

            screen = Modern(String.Empty); screen.Rows[2] = ">\u00A0".PadRight(screen.Width);
            Reason("one NBSP prompt separator is accepted", screen, "ready");
            screen = Modern(String.Empty); screen.Rows[2] = ">\t".PadRight(screen.Width);
            Reason("other prompt separator controls remain unrecognized", screen, "input-unrecognized");
            screen = Modern(String.Empty); screen.Rows[2] = "\u00A0> ".PadRight(screen.Width); screen.CursorColumn = 3;
            Reason("NBSP is not generalized into leading prompt indentation", screen, "input-unrecognized");
            screen = FullscreenVim("\u00A0", "INSERT"); screen.CursorColumn = 2;
            Reason("NBSP inside the draft remains protected even at empty caret", screen, "draft-present");
            screen = FullscreenVim("继续", "INSERT");
            Reason("real fullscreen matching draft is preserved", screen, "draft-present");
            screen = FullscreenVim(String.Empty, "INSERT"); screen.CursorColumn = 3;
            Reason("real fullscreen moved caret remains protected", screen, "draft-present");
            screen = FullscreenVim(String.Empty, "INSERT"); screen.Rows[33] = "> ".PadRight(screen.Width);
            Reason("fullscreen geometry also retains ordinary space separator", screen, "ready");

            screen = FullscreenVim(String.Empty, "INSERT");
            Check("caption must match the complete current title", ConsoleBridge.ParseScreen(screen, "✳ Different title", "继续", true).ReasonCode == "input-unrecognized");
            Check("caption requires explicit idle title even if title option is relaxed", ConsoleBridge.ParseScreen(screen, "Claude Code", "继续", false).ReasonCode == "input-unrecognized");
            Check("ASCII idle marker keeps exact caption support", ConsoleBridge.ParseScreen(screen, "* Claude Code", "继续", true).ReasonCode == "ready");
            screen.Rows[35] = "? for shortcuts".PadRight(screen.Width);
            Check("mismatched caption does not fall through a classic bare footer", ConsoleBridge.ParseScreen(screen, "✳ Different title", "继续", true).ReasonCode == "input-unrecognized");
            screen = FullscreenVim(String.Empty, "INSERT"); screen.Rows[32] = (Rule + " Claude Code").PadRight(screen.Width);
            Reason("captioned top rule requires its closing horizontal run", screen, "input-unrecognized");
            screen = FullscreenVim(String.Empty, "INSERT"); screen.Rows[32] = (Rule + " Extra Claude Code ─").PadRight(screen.Width);
            Reason("caption substring alone does not authenticate the top rule", screen, "input-unrecognized");
            screen = FullscreenVim(String.Empty, "INSERT"); screen.Rows[34] = new string(' ', screen.Width);
            Reason("captioned fullscreen prompt requires its bottom divider", screen, "input-unrecognized");
            screen = Screen(new string[] { ">\u00A0", "-- INSERT -- ⏸ manual mode on · ← for agents" }, 0, 2, true);
            Reason("fullscreen Vim footer alone is not a bare input anchor", screen, "input-unrecognized");
            screen = FullscreenVim(String.Empty, "INSERT"); screen.Rows[35] = "-- INSERT --".PadRight(screen.Width);
            Reason("Vim marker without observed Claude chrome is not a footer", screen, "input-unrecognized");
            screen = FullscreenVim(String.Empty, "INSERT"); screen.Rows[35] = "-- INSERT -- ⏸ manual mode on".PadRight(screen.Width);
            Reason("partial fullscreen chrome is not a footer", screen, "input-unrecognized");
            screen = FullscreenVim(String.Empty, "INSERT"); screen.Attributes = null;
            Reason("unresolved duplicate footer cells do not imply readiness", screen, "input-unrecognized");

            foreach (string mode in new string[] { "NORMAL", "VISUAL", "VISUAL LINE", "VISUAL BLOCK" })
            {
                Reason("empty fullscreen Vim " + mode + " blocks normal character injection", FullscreenVim(String.Empty, mode), "editor-not-insert");
                screen = Modern(String.Empty); screen.Rows[4] = ("  -- " + mode + " -- · ? for shortcuts").PadRight(screen.Width);
                Reason("Vim " + mode + " blocks the previously recognized classic footer", screen, "editor-not-insert");
            }
            screen = FullscreenVim("private test draft", "NORMAL");
            Reason("Vim NORMAL with existing draft stays untouched", screen, "editor-not-insert");
            screen = FullscreenVim(String.Empty, "INSERT"); screen.Rows[20] = "-- NORMAL -- quoted in earlier output".PadRight(screen.Width);
            Reason("historical Vim marker does not describe current INSERT footer", screen, "ready");
            screen = Screen(new string[] { "❯ ", "-- NORMAL -- · ? for shortcuts" }, 0, 2, true);
            Reason("borderless legacy footer still blocks Vim NORMAL", screen, "editor-not-insert");

            screen = FullscreenVim(String.Empty, "INSERT");
            string chineseCaption = "測測試試";
            screen.Rows[32] = (Rule + " " + chineseCaption + " ─").PadRight(screen.Width);
            for (int x = Rule.Length + 1; x < Rule.Length + 1 + chineseCaption.Length; ++x)
                screen.Attributes[32][x] = (ushort)((x - Rule.Length - 1) % 2 == 0 ? 0x0107 : 0x0207);
            Check("caption comparison ignores proven DBCS trailing cells", ConsoleBridge.ParseScreen(screen, "✳ 測試", "继续", true).ReasonCode == "ready");

            screen = FullscreenVim(String.Empty, "INSERT");
            GuardedReason("Vim guard accepts actual INSERT marker in footer", screen, "ready");
            screen.Rows[35] = "  -- INSERT -- ⏸ manual mode hn · ← for agents".PadRight(screen.Width);
            screen.Attributes[35] = new ushort[screen.Width];
            GuardedReason("observed stale mode suffix does not hide proven INSERT marker", screen, "ready");
            screen = FullscreenVim(String.Empty, "INSERT");
            screen.Rows[35] = "  ⏸ manual mode on · ? for shrtcuts · ← for agents".PadRight(screen.Width);
            screen.Attributes[35] = new ushort[screen.Width];
            GuardedReason("unlabeled ordinary editor ignores obsolete Vim guard", screen, "ready");
            screen.Rows[35] = "  ⏸ manual mode on · ? for shortcuts · ← for agents".PadRight(screen.Width);
            GuardedReason("ordinary editor with intact shortcuts works without mode marker", screen, "ready");
            screen.Rows[20] = "-- INSERT -- from earlier transcript output".PadRight(screen.Width);
            GuardedReason("historical INSERT marker is irrelevant to ordinary editor", screen, "ready");
            GuardedReason("classic empty input never requires a Vim marker", Modern(String.Empty), "ready");
            Check("legacy four-argument parser remains explicitly unguarded", ConsoleBridge.ParseScreen(Modern(String.Empty), "✳ Claude Code", "继续", true).ReasonCode == "ready");
            screen = Modern(String.Empty); screen.Rows[4] = "  -- INSERT -- · ? for shortcuts".PadRight(screen.Width);
            GuardedReason("classic input with proven INSERT footer passes guard", screen, "ready");
            screen = FullscreenVim("private guarded draft", "INSERT");
            GuardedReason("INSERT evidence does not replace the existing draft protection", screen, "draft-present");
        }

        private static void CursorAboveFullscreenCases()
        {
            ConsoleScreenSnapshot screen = CursorAboveFullscreen(String.Empty, "INSERT", true, 43, 2);
            GuardedReason("current fullscreen prompt with native cursor on upper rule", screen, "ready");

            screen = CursorAboveFullscreen("private draft", "INSERT", true, 43, 2);
            GuardedReason("cursor-above layout still protects a real draft", screen, "draft-present");

            screen = CursorAboveFullscreen(String.Empty, "INSERT", false, 43, 2);
            GuardedReason("cursor-above layout without visual caret remains unknown", screen, "input-unrecognized");

            screen = CursorAboveFullscreen(String.Empty, "INSERT", true, 43, 3);
            GuardedReason("fullscreen visual caret wins over stale native column", screen, "ready");

            screen = CursorAboveFullscreen(String.Empty, "INSERT", true, 42, 2);
            GuardedReason("fullscreen visual caret wins over distant native row", screen, "ready");

            screen = CursorAboveFullscreen(String.Empty, "NORMAL", true, 43, 2);
            GuardedReason("decorated NORMAL footer blocks injection", screen, "editor-not-insert");

            screen = CursorAboveFullscreen(String.Empty, "VISUAL LINE", true, 43, 2);
            GuardedReason("decorated VISUAL footer blocks injection", screen, "editor-not-insert");

            screen = CursorAboveFullscreen(String.Empty, "INSERT", true, 43, 2);
            screen.Rows[43] = new string(' ', screen.Width);
            GuardedReason("cursor-above prompt without upper rule remains unknown", screen, "input-unrecognized");

            screen = CursorAboveFullscreen(String.Empty, "INSERT", true, 43, 2);
            screen.Rows[45] = String.Empty.PadRight(screen.Width);
            GuardedReason("cursor-above prompt without footer remains unknown", screen, "input-unrecognized");
            screen = CursorAboveFullscreen(String.Empty, "INSERT", true, 43, 2);
            screen.Rows[45] = "-- INSERT -- ⏵⏵ bypass permissions on (shift+daboto cycle) · ← for agents".PadRight(screen.Width);
            GuardedReason("real fullscreen stale shortcut label still has complete Claude footer", screen, "ready");
            screen.Rows[45] = "-- INSERT -- ⏵⏵ bypass permissions on (shift+daboto cycle)".PadRight(screen.Width);
            GuardedReason("partial fullscreen permission footer stays unrecognized", screen, "input-unrecognized");
        }

        private static void ReplacementAndActivityCases()
        {
            foreach (string draft in new string[] { "private draft", "继续", "first line", "Do you want to proceed?", "Working... (esc to interrupt)" })
            {
                HelperResponse replace = ConsoleBridge.ParseScreen(Modern(draft), "✳ Claude Code", "继续", true, false, true);
                Check("replace option permits recognized idle draft " + Array.IndexOf(new string[] { "private draft", "继续", "first line", "Do you want to proceed?", "Working... (esc to interrupt)" }, draft),
                    replace.ReasonCode == "ready" && replace.InputText == String.Empty);
            }
            ConsoleScreenSnapshot screen = Screen(new string[] { Rule, "❯ first line", "  second line", Rule, "? for shortcuts" }, 2, 5, true);
            Check("replace option permits complete multiline surface", ConsoleBridge.ParseScreen(screen, "✳ Claude Code", "继续", true, false, true).ReasonCode == "ready");
            screen = Modern("draft"); screen.Rows[4] = "? for shortcuts · Permission required".PadRight(screen.Width);
            Check("replace option retains surrounding permission dialog gate", ConsoleBridge.ParseScreen(screen, "✳ Claude Code", "继续", true, false, true).ReasonCode == "dialog");
            Check("replace option retains known busy title gate", ConsoleBridge.ParseScreen(Modern("draft"), "⠋ Claude", "继续", false, false, true).ReasonCode == "title-busy");
            Check("replace option retains explicit command mode gate", ConsoleBridge.ParseScreen(FullscreenVim("draft", "NORMAL"), "✳ Claude Code", "继续", true, false, true).ReasonCode == "editor-not-insert");
            screen = Modern(String.Empty);
            string signature = Parse(screen).ActivitySignature;
            Check("activity digest is nonempty SHA256 rather than transcript", signature != null && signature.Length == 64 && !signature.Contains("Claude"));
            Check("input draft changes do not count as response activity", signature == Parse(Modern("private draft")).ActivitySignature);
            screen.Rows[0] = "new assistant output".PadRight(screen.Width);
            Check("assistant output changes activity signature", signature != Parse(screen).ActivitySignature);
            screen = Modern(String.Empty); screen.Rows[4] = "? for shortcuts · 31 seconds".PadRight(screen.Width);
            Check("footer timer changes do not change activity signature", signature == Parse(screen).ActivitySignature);
            screen = Screen(new string[] { "Claude Code", "✻ Baked for 2s", Rule, "❯ ", Rule, "? for shortcuts" }, 3, 2, true);
            Check("elapsed timing row is excluded from activity", signature == Parse(screen).ActivitySignature);
            screen = Modern("Do you want to proceed?");
            Reason("dialog-like draft is still a draft rather than live dialog", screen, "draft-present");
            Stopwatch timer = Stopwatch.StartNew();
            string[] padded = new string[46];
            for (int i = 0; i < padded.Length; ++i) padded[i] = new string(' ', 211);
            padded[43] = new string('─', 211); padded[44] = "❯ "; padded[45] = "? for shortcuts";
            screen = Screen(padded, 44, 2, true);
            for (int i = 0; i < 20; ++i) Parse(screen);
            Check("wide padded fullscreen parsing avoids regex backtracking timeout", timer.ElapsedMilliseconds < 1800);
        }

        private static void PreAttachmentCases()
        {
            Check("null helper request is rejected", ConsoleBridge.Execute(null).ReasonCode == "invalid-request");
            HelperRequest request = Request(); request.Operation = "unknown";
            Check("unknown operation is rejected before native work", ConsoleBridge.Execute(request).ReasonCode == "invalid-request");
            request = Request(); request.Message = "continue\nexit";
            Check("helper independently rejects control characters", ConsoleBridge.Execute(request).ReasonCode == "invalid-request");
            request = Request(); request.Message = new string('x', 501);
            Check("helper independently rejects excess length", ConsoleBridge.Execute(request).ReasonCode == "invalid-request");
            request = Request(); request.TargetStartTimeUtcTicks = 0;
            Check("missing process identity is rejected", ConsoleBridge.Execute(request).ReasonCode == "invalid-request");
            request = Request(); request.CancelEventName = String.Empty;
            Check("missing cancel event name blocks send", ConsoleBridge.Execute(request).ReasonCode == "invalid-request");
            request = Request(); request.CancelEventName = "Global\\Unexpected";
            Check("unexpected cancel event name blocks send", ConsoleBridge.Execute(request).ReasonCode == "invalid-request");
            request = Request(); request.ExpectedActivitySignature = "not-a-digest";
            Check("invalid expected activity digest blocks before attachment", ConsoleBridge.Execute(request).ReasonCode == "invalid-request");
            request = Request();
            Check("absent named event blocks send", ConsoleBridge.Execute(request).ReasonCode == "cancel-unavailable");
            using (EventWaitHandle cancellation = new EventWaitHandle(true, EventResetMode.ManualReset, request.CancelEventName))
            {
                HelperResponse canceled = ConsoleBridge.Execute(request);
                Check("signaled cancel event stops before target inspection", canceled.ReasonCode == "canceled" && !canceled.Attached && !canceled.Sent);
            }

            request = Request();
            using (EventWaitHandle cancellation = new EventWaitHandle(false, EventResetMode.ManualReset, request.CancelEventName))
            using (Process process = Process.GetCurrentProcess())
            {
                request.TargetPid = process.Id;
                request.TargetStartTimeUtcTicks = process.StartTime.ToUniversalTime().Ticks;
                // The test runner is AutoContinue-tests.exe, not claude.exe.
                if (!String.Equals(process.ProcessName, "claude", StringComparison.OrdinalIgnoreCase))
                {
                    HelperResponse response = ConsoleBridge.Execute(request);
                    Check("wrong executable name blocks attachment", response.ReasonCode == "target-changed" && !response.Attached);
                }
            }

            string folder = Path.Combine(Path.GetTempPath(), "AutoContinue-BridgeTests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string input = Path.Combine(folder, "request.json");
            string output = Path.Combine(folder, "response.json");
            try
            {
                request = Request(); request.Message = "invalid\nsecret fixture";
                File.WriteAllText(input, new JavaScriptSerializer().Serialize(request), new UTF8Encoding(false));
                string originalRequest = File.ReadAllText(input, Encoding.UTF8);
                Check("same request and response path preserves original request", ConsoleBridge.RunHelper(input, input) == 3 && File.ReadAllText(input, Encoding.UTF8) == originalRequest);
                Check("empty output path is rejected before writing", ConsoleBridge.RunHelper(input, null) == 3);
                int result = ConsoleBridge.RunHelper(input, output);
                string json = File.ReadAllText(output, Encoding.UTF8);
                HelperResponse response = new JavaScriptSerializer().Deserialize<HelperResponse>(json);
                Check("helper publishes structured invalid-request response", result == 0 && response.ReasonCode == "invalid-request");
                Check("response omits invalid message and draft text", !json.Contains("secret fixture") && response.InputText == String.Empty);
                Check("atomic response has no leftover temp file", !File.Exists(output + ".tmp"));
                byte[] outputBytes = File.ReadAllBytes(output);
                Check("response is UTF-8 without BOM", outputBytes.Length > 0 && outputBytes[0] == (byte)'{');
                File.WriteAllText(input, "{", new UTF8Encoding(false));
                result = ConsoleBridge.RunHelper(input, output);
                response = new JavaScriptSerializer().Deserialize<HelperResponse>(File.ReadAllText(output, Encoding.UTF8));
                Check("atomic overwrite replaces prior response", response.ReasonCode == "invalid-request" && result == 0 && !File.Exists(output + ".tmp"));
                File.WriteAllText(input, "{broken json", new UTF8Encoding(false));
                result = ConsoleBridge.RunHelper(input, output);
                response = new JavaScriptSerializer().Deserialize<HelperResponse>(File.ReadAllText(output, Encoding.UTF8));
                Check("malformed JSON has a bounded structured failure", result == 2 && response.ReasonCode == "helper-error" && !response.Sent);
                File.WriteAllText(input, new string('x', 40000), new UTF8Encoding(false));
                result = ConsoleBridge.RunHelper(input, output);
                response = new JavaScriptSerializer().Deserialize<HelperResponse>(File.ReadAllText(output, Encoding.UTF8));
                Check("oversized request is rejected", result == 0 && response.ReasonCode == "invalid-request");
            }
            finally
            {
                // Only the explicitly-created fixture files are removed; no recursive delete.
                if (File.Exists(input)) File.Delete(input);
                if (File.Exists(output)) File.Delete(output);
                if (File.Exists(output + ".tmp")) File.Delete(output + ".tmp");
                if (Directory.GetFileSystemEntries(folder).Length == 0) Directory.Delete(folder);
            }
        }

        private static bool HasEvidenceVersion(string path)
        {
            using (FileStream file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                return file.Length == 2 && file.ReadByte() == (byte)'v' && file.ReadByte() == (byte)'1';
        }

        private static void InputEvidenceCases()
        {
            string folder = Path.Combine(Path.GetTempPath(), "AutoContinue-InputEvidence-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            List<string> files = new List<string>();
            try
            {
                string input = Path.Combine(folder, "request.json");
                string output = Path.Combine(folder, "response.json");
                string marker = output + ".input-attempt";
                files.Add(input); files.Add(output); files.Add(output + ".tmp");
                files.Add(marker); files.Add(marker + ".started");
                HelperRequest request = Request(); request.InputAttemptMarkerPath = marker;
                File.WriteAllText(input, new JavaScriptSerializer().Serialize(request), new UTF8Encoding(false));
                int result = ConsoleBridge.RunHelper(input, output);
                HelperResponse response = new JavaScriptSerializer().Deserialize<HelperResponse>(File.ReadAllText(output, Encoding.UTF8));
                Check("new helper records protocol start before a zero-input failure", result == 0 && response.ReasonCode == "cancel-unavailable" &&
                    File.Exists(marker + ".started") && File.ReadAllText(marker + ".started", Encoding.ASCII) == "v1" && !File.Exists(marker));
                Check("zero-input helper response preserves no input evidence", !response.Sent && response.EventsWritten == 0);
                result = ConsoleBridge.RunHelper(input, output);
                response = new JavaScriptSerializer().Deserialize<HelperResponse>(File.ReadAllText(output, Encoding.UTF8));
                Check("protocol start is create-new and rejects request reuse", result == 2 && response.ReasonCode == "helper-error" && !File.Exists(marker));
                if (File.Exists(marker + ".started")) File.Delete(marker + ".started");

                request = Request(); request.Operation = "probe"; request.InputAttemptMarkerPath = marker;
                using (EventWaitHandle cancellation = new EventWaitHandle(true, EventResetMode.ManualReset, request.CancelEventName))
                {
                    File.WriteAllText(input, new JavaScriptSerializer().Serialize(request), new UTF8Encoding(false));
                    result = ConsoleBridge.RunHelper(input, output);
                    response = new JavaScriptSerializer().Deserialize<HelperResponse>(File.ReadAllText(output, Encoding.UTF8));
                    Check("canceled probe records start but never attempts input", result == 0 && response.ReasonCode == "canceled" &&
                        File.Exists(marker + ".started") && !File.Exists(marker) && response.EventsWritten == 0);
                }
                if (File.Exists(marker + ".started")) File.Delete(marker + ".started");

                request = Request(); request.InputAttemptMarkerPath = marker;
                response = ConsoleBridge.Execute(request);
                Check("direct execution with evidence requires protocol start", response.ReasonCode == "helper-error" && !response.Attached && response.EventsWritten == 0 && !File.Exists(marker));
                File.WriteAllText(marker + ".started", "v0", Encoding.ASCII);
                response = ConsoleBridge.Execute(request);
                Check("unrecognized evidence version blocks before target access", response.ReasonCode == "helper-error" && !response.Attached && !File.Exists(marker));
                File.WriteAllText(marker + ".started", "v1", Encoding.ASCII);
                response = ConsoleBridge.Execute(request);
                Check("valid direct protocol start allows ordinary zero-write validation", response.ReasonCode == "cancel-unavailable" && !File.Exists(marker));
                File.WriteAllText(marker, "v1", Encoding.ASCII);
                response = ConsoleBridge.Execute(request);
                Check("preexisting attempted input blocks reuse before attachment", response.ReasonCode == "helper-error" && !response.Attached && response.EventsWritten == 0);
                File.Delete(marker); File.Delete(marker + ".started");

                // 单独测写前证据门闩；不调用任何 Win32 输入 API。
                Type evidenceType = typeof(ConsoleBridge).GetNestedType("InputAttemptEvidence", System.Reflection.BindingFlags.NonPublic);
                System.Reflection.MethodInfo beforeInput = evidenceType.GetMethod("BeforeInputAttempt");
                File.WriteAllText(marker + ".started", "v1", Encoding.ASCII);
                using (IDisposable evidence = (IDisposable)Activator.CreateInstance(evidenceType, new object[] { marker }))
                {
                    beforeInput.Invoke(evidence, null);
                    Check("first write attempt persists exact evidence version", HasEvidenceVersion(marker));
                    beforeInput.Invoke(evidence, null);
                    Check("subsequent writes reuse the same durable attempt marker", HasEvidenceVersion(marker));
                    bool deleteBlocked = false;
                    try { File.Delete(marker); }
                    catch (IOException) { deleteBlocked = true; }
                    Check("attempt evidence stays locked throughout execution", deleteBlocked && File.Exists(marker));
                }
                Check("completed operation keeps evidence for parent inspection", File.ReadAllText(marker, Encoding.ASCII) == "v1");
                File.Delete(marker);
                using (IDisposable evidence = (IDisposable)Activator.CreateInstance(evidenceType, new object[] { marker }))
                {
                    Directory.CreateDirectory(marker);
                    try
                    {
                        bool creationBlocked = false;
                        try { beforeInput.Invoke(evidence, null); }
                        catch (System.Reflection.TargetInvocationException) { creationBlocked = true; }
                        Check("evidence creation failure stops at the write gate", creationBlocked && !File.Exists(marker));
                    }
                    finally { Directory.Delete(marker); }
                }
                File.Delete(marker + ".started");

                foreach (string invalid in new string[] { "relative.input-attempt", Path.Combine(folder, "other.input-attempt"),
                    Path.Combine(folder, "sub", "response.json.input-attempt"), marker + ".extra" })
                {
                    request = Request(); request.InputAttemptMarkerPath = invalid;
                    File.WriteAllText(input, new JavaScriptSerializer().Serialize(request), new UTF8Encoding(false));
                    result = ConsoleBridge.RunHelper(input, output);
                    response = new JavaScriptSerializer().Deserialize<HelperResponse>(File.ReadAllText(output, Encoding.UTF8));
                    Check("invalid marker path blocks without evidence " + Path.GetFileName(invalid), result == 2 && response.ReasonCode == "helper-error" &&
                        !response.Attached && response.EventsWritten == 0 && !File.Exists(marker + ".started") && !File.Exists(marker));
                }
                request = Request(); request.Message = "invalid\nmessage"; request.InputAttemptMarkerPath = marker;
                File.WriteAllText(input, new JavaScriptSerializer().Serialize(request), new UTF8Encoding(false));
                result = ConsoleBridge.RunHelper(input, output);
                response = new JavaScriptSerializer().Deserialize<HelperResponse>(File.ReadAllText(output, Encoding.UTF8));
                Check("invalid request does not claim evidence protocol start", result == 0 && response.ReasonCode == "invalid-request" && !File.Exists(marker + ".started"));
            }
            finally
            {
                foreach (string file in files) if (File.Exists(file)) File.Delete(file);
                if (Directory.GetFileSystemEntries(folder).Length == 0) Directory.Delete(folder);
            }
        }

        private static void ForceReplacementCases()
        {
            System.Reflection.MethodInfo writeCheck = typeof(ConsoleBridge).GetMethod("InputWriteFailure", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Check("mode key partial down-only write is uncertain", (string)writeCheck.Invoke(null, new object[] { true, 2, 1u }) == "write-partial");
            Check("failed native call with partial mode key remains uncertain", (string)writeCheck.Invoke(null, new object[] { false, 2, 1u }) == "write-partial");
            Check("zero mode key write is failed", (string)writeCheck.Invoke(null, new object[] { false, 2, 0u }) == "write-failed");
            Check("successful zero mode key write is still failed", (string)writeCheck.Invoke(null, new object[] { true, 2, 0u }) == "write-failed");
            Check("all mode key events with failed native status stay uncertain", (string)writeCheck.Invoke(null, new object[] { false, 2, 2u }) == "write-failed");
            Check("full mode key batch is confirmed", writeCheck.Invoke(null, new object[] { true, 2, 2u }) == null);
            foreach (string mode in new string[] { "NORMAL", "VISUAL", "VISUAL LINE", "VISUAL BLOCK", "INSERT" })
                foreach (string draft in new string[] { String.Empty, "fixture private draft" })
                {
                    ConsoleScreenSnapshot screen = FullscreenVim(draft, mode);
                    HelperResponse force = ConsoleBridge.ParseScreen(screen, "✳ Claude Code", "继续", true, false, false, true);
                    Check("force replacement recognizes " + mode + (draft.Length == 0 ? " empty" : " draft"), force.ReasonCode == "ready" && !force.Sent && force.InputText == String.Empty);
                    HelperResponse legacy = ConsoleBridge.ParseScreen(screen, "✳ Claude Code", "继续", true, false, true, false);
                    Check("ordinary replacement retains " + mode + " semantics", legacy.ReasonCode == (mode == "INSERT" ? "ready" : "editor-not-insert"));
                }
            foreach (string draft in new string[] { String.Empty, "fixture private draft" })
                Check("force replacement recognizes ordinary editor " + draft.Length,
                    ConsoleBridge.ParseScreen(Modern(draft), "✳ Claude Code", "继续", true, false, false, true).ReasonCode == "ready");
            ConsoleScreenSnapshot blocked = Modern("draft"); blocked.Rows[4] = "? for shortcuts · Permission required".PadRight(blocked.Width);
            Check("force replacement ignores heuristic dialog gate", ConsoleBridge.ParseScreen(blocked, "✳ Claude Code", "继续", true, false, false, true).ReasonCode == "ready");
            blocked = Screen(new string[] { "unknown current Claude editor", "input surface changed" }, 1, 5, true);
            HelperResponse unknown = ConsoleBridge.ParseScreen(blocked, "Claude Code", "继续", true, false, false, true);
            Check("force recognizes usable console without known prompt or idle title", unknown.ReasonCode == "ready" && !unknown.InputRecognized && !unknown.IsIdle);
            blocked = Modern(String.Empty); blocked.Rows[0] = "Do you want to proceed? historical quote".PadRight(blocked.Width);
            Reason("historical confirmation quote above active editor stays ready", blocked, "ready");
            blocked = Screen(new string[] { "Do you want to proceed?", "❯ 1. Yes", "  2. No", "Enter to select · Esc to cancel" }, 1, 2, true);
            Check("force probe admits active menu for cancellation rather than Enter", ConsoleBridge.ParseScreen(blocked, "✳ Claude Code", "继续", true, false, false, true).ReasonCode == "ready");
            blocked = Screen(new string[] { "❯ 1. Yes", "  2. No", "Enter to select", Rule, "❯ ", Rule, "? for shortcuts" }, 4, 2, true);
            Reason("completed historical selection above new editor stays ready", blocked, "ready");
            blocked = FullscreenVim("draft", "NORMAL"); blocked.Rows[0] = "Working... (esc to interrupt)".PadRight(blocked.Width);
            Check("force replacement retains spinner gate", ConsoleBridge.ParseScreen(blocked, "⠋ Claude Code", "继续", true, false, false, true).ReasonCode == "title-busy");
            blocked = Modern("draft"); blocked.Rows[0] = "Working... (esc to interrupt)".PadRight(blocked.Width);
            Check("force replacement retains interrupt gate", ConsoleBridge.ParseScreen(blocked, "✳ Claude Code", "继续", true, false, false, true).ReasonCode == "busy-screen");
        }

        public static int Run(string resultPath)
        {
            Results.Clear(); failures = 0;
            try { ParserCases(); FullscreenVimCases(); CursorAboveFullscreenCases(); PermissionStatusCases(); PreparedMessageCases(); ReplacementAndActivityCases(); ForceReplacementCases(); PreAttachmentCases(); InputEvidenceCases(); }
            catch (Exception exception) { Check("unexpected exception " + exception.GetType().Name, false); }
            Results.Add("TOTAL " + Results.Count + " | FAILURES " + failures);
            File.WriteAllLines(resultPath, Results.ToArray(), new UTF8Encoding(false));
            return failures;
        }

        private static void PreparedMessageCases()
        {
            System.Reflection.MethodInfo matches = typeof(ConsoleBridge).GetMethod("PreparedMessageMatches", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            string[] messages = { "继续", "one line with spaces", "  leading", "trailing  ", "😀 Unicode", "first part and second part" };
            foreach (string message in messages)
            {
                ConsoleScreenSnapshot screen = Modern(message);
                object[] arguments = { screen, "✳ Claude Code", message, null };
                Check("prepared input exact message " + Array.IndexOf(messages, message), (bool)matches.Invoke(null, arguments) && arguments[3] != null);
            }
            foreach (bool keptSpace in new bool[] { false, true })
            {
                ConsoleScreenSnapshot screen = Screen(new string[] { Rule, "❯ first part", keptSpace ? "   and second" : "  and second", Rule, "? for shortcuts" }, 2, 12, true);
                object[] arguments = { screen, "✳ Claude Code", "first part and second", null };
                Check("prepared soft wrap preserves separator semantics " + keptSpace, (bool)matches.Invoke(null, arguments));
            }
            ConsoleScreenSnapshot changed = Modern("original plus user edit");
            Check("prepared input rejects concurrent user edit", !(bool)matches.Invoke(null, new object[] { changed, "✳ Claude Code", "original", null }));
            changed = Modern("继继续续");
            for (int x = 2; x < 6; ++x) changed.Attributes[2][x] = (ushort)(x % 2 == 0 ? 0x0107 : 0x0207);
            Check("prepared input normalizes only proven wide trailing cells", (bool)matches.Invoke(null, new object[] { changed, "✳ Claude Code", "继续", null }));
            changed = Modern("test"); changed.Rows[4] = "⏸ manual mode on".PadRight(changed.Width);
            Check("prepared exact draft with full box tolerates abbreviated editing footer", (bool)matches.Invoke(null, new object[] { changed, "✳ Claude Code", "test", null }));
            changed.Rows[3] = String.Empty.PadRight(changed.Width);
            Check("prepared abbreviated footer without bottom rule is rejected", !(bool)matches.Invoke(null, new object[] { changed, "✳ Claude Code", "test", null }));
            changed = Screen(new string[] { "Permission required", "❯ 1. Yes", "  2. No", "Enter to select", Rule, "❯ test", Rule, "⏸ manual mode on" }, 5, 6, true);
            Check("prepared abbreviated footer ignores historical choices above exact draft", (bool)matches.Invoke(null, new object[] { changed, "✳ Claude Code", "test", null }));
            changed = Screen(new string[] { Rule, "❯ test", Rule, "❯ 1. Yes", "  2. No", "Enter to select" }, 1, 6, true);
            Check("prepared exact draft rejects current choices below editor", !(bool)matches.Invoke(null, new object[] { changed, "✳ Claude Code", "test", null }));
            changed = Screen(new string[] { Rule, "❯ first part", "下一行从第零列开始", Rule, "? for shortcuts" }, 2, 11, true);
            Check("prepared terminal soft wrap may continue at column zero", (bool)matches.Invoke(null, new object[] { changed, "✳ Claude Code", "first part下一行从第零列开始", null }));
            changed = Screen(new string[] { Rule, "❯ first part", "第二行", Rule, "? for shortcuts" }, 0, 4, true);
            changed.Attributes[2][3] = 0x4007;
            Check("prepared wrapped draft accepts its visible caret while native cursor stays on rule", (bool)matches.Invoke(null, new object[] { changed, "✳ Claude Code", "first part第二行", null }));
            System.Reflection.MethodInfo observed = typeof(ConsoleBridge).GetMethod("SubmissionObserved", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            Check("busy title with the full draft still present is not a submission receipt", !(bool)observed.Invoke(null,
                new object[] { Modern("继续"), "⠋ Claude Code", "继续", new string('a', 64) }));
            Check("busy title after the editor clears confirms prior Enter", (bool)observed.Invoke(null,
                new object[] { Modern(String.Empty), "⠋ Claude Code", "继续", new string('a', 64) }));
            System.Reflection.MethodInfo key = typeof(ConsoleBridge).GetMethod("PreparedInputKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            changed = Modern("继续");
            string before = (string)key.Invoke(null, new object[] { changed, "✳ Claude Code" });
            changed.Rows[0] = "background output redraw".PadRight(changed.Width);
            changed.Attributes[2][4] = 0x4007;
            changed.Rows[4] = "? for shortcuts · background status 3".PadRight(changed.Width);
            Check("submission stability excludes caret blink, title and status redraw", before == (string)key.Invoke(null,
                new object[] { changed, "✳ Updated title" }) && (bool)matches.Invoke(null, new object[] { changed, "✳ Updated title", "继续", null }));
        }
    }
}
