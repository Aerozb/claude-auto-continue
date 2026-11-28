using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace AutoContinueApp
{
    // Coordinates and text are console cells, relative to the visible viewport.
    // Attributes are optional for parser tests, but mandatory to recognize a placeholder.
    public sealed class ConsoleScreenSnapshot
    {
        public string[] Rows { get; set; }
        public ushort[][] Attributes { get; set; }
        public int CursorRow { get; set; }
        public int CursorColumn { get; set; }
        public int Width { get; set; }
        public int ViewportLeft { get; set; }
        public ushort DefaultAttributes { get; set; }
    }

    public static class ConsoleBridge
    {
        private const string CancelEventPrefix = "Local\\AutoContinue.Cancel.";
        private const int MaxMessageLength = 500;
        private const int MaxRequestBytes = 32768;
        private const int PasteSettleMilliseconds = 650;
        private const int SubmissionPrepareMilliseconds = 4000;
        private const int SubmissionObserveMilliseconds = 2200;
        private const ushort TrailingCell = 0x0200;
        // Claude's fullscreen editor can render the caret as reverse video in
        // the prompt cell while the native console cursor remains on the rule
        // immediately above it. This is distinct from ordinary text styling.
        private const ushort ReverseVideo = 0x4000;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        private static readonly string[] DialogPhrases = new string[] {
            "do you want to", "would you like to", "are you sure", "do you trust",
            "trust this", "trust the files", "trust folder", "trust workspace",
            "permission required", "permission request", "requires approval", "waiting for approval",
            "allow this", "allow once", "allow always", "always allow", "yes, allow", "yes, proceed",
            "esc to reject", "esc to decline", "enter to confirm", "enter to select", "enter to continue",
            "select an option", "choose an option", "select a permission", "choose a permission",
            "approve this", "deny this", "accept this", "accept changes?", "proceed with",
            "confirm execution", "(y/n)", "[y/n]", "(yes/no)", "[yes/no]",
            "是否允许", "是否信任", "信任此", "信任这个", "确认执行", "请确认", "等待确认",
            "等待批准", "需要批准", "请求权限", "允许一次", "始终允许", "选择一个", "请选择",
            "回车确认", "回车继续", "按回车", "接受此更改", "允许 claude"
        };

        // Claude 真正在跑任务时，状态行必然带一个中断提示（esc / ctrl+c to
        // interrupt|cancel）。这才是可靠的忙碌信号，也覆盖 thinking / working /
        // compacting 等各种活动词——它们运行时都伴随该提示，且措辞会变（如
        // Cogitating…）。反之，"thinking…"、"working…"、"正在处理" 这类光秃动名词
        // 会出现在被会话当作正文/引文显示的内容里（页面翻译、代码、聊天记录等），
        // 单独匹配会把空闲画面误判为忙碌并一直暂缓发送，因此不再单独作为忙碌依据。
        private static readonly string[] BusyInterruptHints = new string[] {
            "esc to interrupt", "esc to cancel", "ctrl+c to interrupt", "ctrl-c to interrupt",
            "ctrl+c to cancel", "ctrl-c to cancel", "press escape to interrupt"
        };

        private static readonly Regex NumberedDecision = new Regex(
            @"^\s*(?:[│┃║|]\s*)?(?:[>❯]\s*)?\d+\s*[.)、]\s*(?:yes\b|no\b|allow\b|always\b|trust\b|approve\b|deny\b|accept\b|reject\b|cancel\b|confirm\b|continue\b|是|否|允许|信任|确认|取消)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // Observed Claude 2.1 fullscreen Vim chrome. This is a footer only when
        // paired with a bordered prompt, not a replacement for a bare shell anchor.
        private static readonly Regex FullscreenVimFooter = new Regex(
            @"^(?:-- (?:INSERT|NORMAL|VISUAL(?: LINE| BLOCK)?) --\s+)?⏸\s+manual mode(?:\s+\S{1,8})?\s+·(?:[^·\r\n]{0,64}·)?\s*←\s*for agents$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex FullscreenPermissionHeader = new Regex(
            @"^(?:-- (?:INSERT|NORMAL|VISUAL(?: LINE| BLOCK)?) --\s*)?⏵{1,2}\s+bypass permissions on\s*(?:\([^\r\n)]{0,64}\))?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex FullscreenShellStatus = new Regex(
            @"^[0-9]{1,6}\s+shells?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex NonInsertEditorMode = new Regex(
            @"^-- (?:NORMAL|VISUAL(?: LINE| BLOCK)?) --(?:\s|$|[─━═╌╍┄┅┈┉—_⏵⏸·←→])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex VisualEditorMode = new Regex(
            @"^-- VISUAL(?: LINE| BLOCK)? --(?:\s|$|[─━═╌╍┄┅┈┉—_⏵⏸·←→])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex NormalEditorMode = new Regex(
            @"^-- NORMAL --(?:\s|$|[─━═╌╍┄┅┈┉—_⏵⏸·←→])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex InsertEditorMode = new Regex(
            @"^-- INSERT --(?:\s|$|[─━═╌╍┄┅┈┉—_⏵⏸·←→])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private sealed class PromptSurface
        {
            public int Row;
            public int Start;
            public int End;
            public int Top;
            public int Bottom;
            public int LeftWall;
            public int RightWall;
            public bool Boxed;
            public bool NativeCursorBeforePrompt;
        }

        // This entry point never shows UI or writes a transcript. Response files contain
        // fixed status messages, not the target screen or an unrelated user's draft.
        public static int RunHelper(string requestPath, string responsePath)
        {
            // Invalid output paths must not create a relative .tmp file or replace the request.
            try
            {
                if (String.IsNullOrWhiteSpace(responsePath)) return 3;
                responsePath = Path.GetFullPath(responsePath);
                if (!String.IsNullOrWhiteSpace(requestPath) &&
                    String.Equals(Path.GetFullPath(requestPath), responsePath, StringComparison.OrdinalIgnoreCase)) return 3;
            }
            catch { return 3; }
            HelperResponse response;
            int exitCode = 0;
            try
            {
                if (String.IsNullOrWhiteSpace(requestPath))
                {
                    response = Failure("invalid-request", "辅助参数无效。", 0);
                }
                else
                {
                    FileInfo info = new FileInfo(requestPath);
                    if (!info.Exists || info.Length < 2 || info.Length > MaxRequestBytes)
                        response = Failure("invalid-request", "辅助请求文件格式有误。", 0);
                    else
                    {
                        byte[] bytes = File.ReadAllBytes(requestPath);
                        if (bytes.Length > MaxRequestBytes) throw new InvalidDataException();
                        string json = Utf8.GetString(bytes);
                        if (json.Length > 0 && json[0] == '\uFEFF') json = json.Substring(1);
                        JavaScriptSerializer serializer = new JavaScriptSerializer();
                        serializer.MaxJsonLength = MaxRequestBytes;
                        serializer.RecursionLimit = 8;
                        HelperRequest request = serializer.Deserialize<HelperRequest>(json);
                        if (ValidRequest(request) && !String.IsNullOrEmpty(request.InputAttemptMarkerPath))
                            StartInputEvidence(requestPath, responsePath, request.InputAttemptMarkerPath);
                        response = Execute(request);
                    }
                }
            }
            catch
            {
                response = Failure("helper-error", "辅助请求读取失败，本轮已跳过。", 0);
                exitCode = 2;
            }

            try { WriteResponseAtomically(responsePath, response); }
            catch { return 3; }
            return exitCode;
        }

        private static void WriteResponseAtomically(string path, HelperResponse response)
        {
            string temporaryPath = path + ".tmp";
            try
            {
                string json = new JavaScriptSerializer().Serialize(response);
                byte[] bytes = Utf8.GetBytes(json);
                using (FileStream file = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    file.Write(bytes, 0, bytes.Length);
                    file.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temporaryPath, path, null);
                else File.Move(temporaryPath, path);
            }
            finally
            {
                try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
                catch { }
            }
        }

        public static HelperResponse Execute(HelperRequest request)
        {
            if (!ValidRequest(request)) return Failure("invalid-request", "辅助参数无效，请检查单行发送内容和会话选择。", 0);
            if (!HasExpectedNativeLayout()) return Failure("helper-error", "本机控制台事件结构校验失败。", 0);

            try
            {
                using (InputAttemptEvidence evidence = new InputAttemptEvidence(request.InputAttemptMarkerPath))
                    return ExecuteWithEvidence(request, evidence);
            }
            catch { return Failure("helper-error", "输入操作记录未就绪，本轮已跳过。", 0); }
        }

        private static HelperResponse ExecuteWithEvidence(HelperRequest request, InputAttemptEvidence evidence)
        {

            EventWaitHandle cancellation;
            try { cancellation = EventWaitHandle.OpenExisting(request.CancelEventName, EventWaitHandleRights.Synchronize); }
            catch { return Failure("cancel-unavailable", "暂停信号未就绪，本轮已跳过。", 0); }

            using (cancellation)
            {
                if (cancellation.WaitOne(0)) return Canceled();
                HelperResponse targetFailure;
                if (!VerifyTarget(request, out targetFailure)) return targetFailure;

                Native.FreeConsole();
                if (!Native.AttachConsole((uint)request.TargetPid))
                    return Failure("attach-failed", "控制台连接失败；请使用相同权限级别的普通控制台。", Marshal.GetLastWin32Error());

                int operationEvents = 0;
                try
                {
                    if (cancellation.WaitOne(0)) return Canceled();
                    if (!ConsoleContainsTarget(request.TargetPid))
                        return Failure("target-changed", "目标控制台已变化，请刷新会话。", 0);
                    if (request.Operation == "title" || request.Operation == "window")
                    {
                        string title = ReadTitle();
                        long window = request.Operation == "window" ? Native.GetConsoleWindow().ToInt64() : 0;
                        if (cancellation.WaitOne(0)) return Canceled();
                        if (!VerifyTarget(request, out targetFailure)) return targetFailure;
                        HelperResponse titleResponse = AttachedFailure(request.Operation == "window" ? "window-read" : "title-read", "已读取目标控制台标识。", 0);
                        titleResponse.Title = title;
                        titleResponse.ConsoleWindowHandle = window;
                        return titleResponse;
                    }

                    using (SafeFileHandle output = OpenConsole("CONOUT$", Native.GenericRead))
                    {
                        if (output.IsInvalid) return AttachedFailure("console-unreadable", "控制台画面读取失败，本轮已跳过。", Marshal.GetLastWin32Error());
                        ConsoleScreenSnapshot firstScreen;
                        string firstTitle;
                        int nativeError;
                        if (!ReadStableScreen(output, out firstScreen, out firstTitle, out nativeError))
                            return AttachedFailure("console-unreadable", "控制台画面未稳定或读取失败，本轮已跳过。", nativeError);
                        if (request.Operation == "recover")
                        {
                            using (SafeFileHandle recoveryInput = OpenConsole("CONIN$", Native.GenericRead | Native.GenericWrite))
                            {
                                if (recoveryInput.IsInvalid) return AttachedFailure("open-input-failed", "控制台输入通道暂未就绪。", Marshal.GetLastWin32Error());
                                return RecoverSubmission(request, output, recoveryInput, cancellation, evidence, firstScreen, firstTitle, ref operationEvents);
                            }
                        }
                        HelperResponse first = ParseScreen(firstScreen, firstTitle, request.Message, request.RequireIdleTitle, false, request.ReplaceExistingInput, request.ForceReplaceInput);
                        if (cancellation.WaitOne(0)) return Canceled();
                        if (first.ReasonCode != "ready" || request.Operation == "probe") return first;

                        using (SafeFileHandle input = OpenConsole("CONIN$", Native.GenericRead | Native.GenericWrite))
                        {
                            if (input.IsInvalid) return AttachedFailure("open-input-failed", "控制台输入通道打开失败。", Marshal.GetLastWin32Error());
                            if (!VerifyTarget(request, out targetFailure)) return targetFailure;
                            if (cancellation.WaitOne(0)) return Canceled();

                            // A probe is advisory only. Re-read the complete screen and all
                            // gates inside the sending process immediately before submission.
                            ConsoleScreenSnapshot finalScreen;
                            string finalTitle;
                            if (!ReadStableScreen(output, out finalScreen, out finalTitle, out nativeError))
                                return AttachedFailure("console-unreadable", "发送前画面读取失败，本轮已跳过。", nativeError);
                            HelperResponse final = ParseScreen(finalScreen, finalTitle, request.Message, request.RequireIdleTitle, false, request.ReplaceExistingInput, request.ForceReplaceInput);
                            if (final.ReasonCode != "ready") return final;
                            if (!String.IsNullOrEmpty(request.ExpectedActivitySignature) &&
                                !String.Equals(request.ExpectedActivitySignature, final.ActivitySignature, StringComparison.Ordinal))
                                return WithReason(final, "console-changed", "会话在上次检查后有新活动，重新等待空闲。");
                            if (!String.Equals(firstTitle, finalTitle, StringComparison.Ordinal) || !SameScreen(firstScreen, finalScreen))
                                return WithReason(final, "console-changed", "控制台画面正在变化，等待下一次检查。");

                            uint pending;
                            if (!Native.GetNumberOfConsoleInputEvents(input, out pending))
                                return AttachedFailure("open-input-failed", "控制台输入状态读取失败。", Marshal.GetLastWin32Error());
                            if (pending != 0) return WithReason(final, "input-pending", "检测到待处理输入，本轮已跳过。");

                            int modeEvents = 0;
                            if (request.ForceReplaceInput && !final.DialogLike && GetEditorMode(finalScreen, finalTitle) > 1)
                            {
                                HelperResponse modeFailure = SwitchToInsert(request, output, input, cancellation, evidence, ref finalScreen, ref finalTitle, ref final, ref operationEvents);
                                if (modeFailure != null) return modeFailure;
                                modeEvents = final.ModeSwitchEvents;
                            }
                            int clearedEvents = 0;
                            HelperResponse ordinaryInput = ParseScreen(finalScreen, finalTitle, request.Message, request.ForceReplaceInput ? false : request.RequireIdleTitle, false);
                            bool forceReset = request.ForceReplaceInput && ordinaryInput.ReasonCode != "ready";
                            if (forceReset || (request.ReplaceExistingInput && ordinaryInput.ReasonCode == "draft-present"))
                            {
                                if (!forceReset && !HasConfirmedDraft(finalScreen, finalTitle))
                                    return WithReason(final, "input-unrecognized", "输入位置尚未稳定，等待明确的编辑区域。");
                                // 普通替换仅清理已确认草稿。强制模式还使用一次
                                // Ctrl+C 复位未知输入/选择界面，不重复发送该快捷键。
                                // Ctrl+A/U 仅作用当前逻辑行，不能代替整段编辑器清空。
                                // https://code.claude.com/docs/en/interactive-mode
                                if (!VerifyTarget(request, out targetFailure)) return operationEvents > 0 ? WithReason(final, "input-mode-pending", "输入模式已调整，目标状态待核对；尚未发送内容。") : targetFailure;
                                ConsoleScreenSnapshot beforeClear;
                                string beforeClearTitle;
                                if (!ReadStableScreen(output, out beforeClear, out beforeClearTitle, out nativeError) ||
                                    !String.Equals(finalTitle, beforeClearTitle, StringComparison.Ordinal) || !SameScreen(finalScreen, beforeClear))
                                    return WithReason(final, operationEvents > 0 ? "input-mode-pending" : "console-changed", "清空前输入画面已变化，尚未发送内容。");
                                if (!Native.GetNumberOfConsoleInputEvents(input, out pending) || pending != 0)
                                    return WithReason(final, operationEvents > 0 ? "input-mode-pending" : "input-pending", "清空前检测到待处理输入，尚未发送内容。");
                                if (cancellation.WaitOne(0)) return operationEvents > 0 ? WithReason(final, "input-mode-pending", "已暂停；输入模式已调整，尚未发送内容。") : Canceled();
                                Native.INPUT_RECORD[] clear = new Native.INPUT_RECORD[] {
                                    MakeControlKey(true, 0x43, '\u0003'), MakeControlKey(false, 0x43, '\u0003')
                                };
                                uint clearWritten;
                                evidence.BeforeInputAttempt();
                                if (cancellation.WaitOne(0)) return operationEvents > 0 ? WithReason(final, "input-mode-pending", "已暂停；输入模式已调整，尚未发送内容。") : Canceled();
                                bool clearOk = Native.WriteConsoleInputW(input, clear, (uint)clear.Length, out clearWritten);
                                clearedEvents = (int)clearWritten;
                                operationEvents += clearedEvents;
                                final.EventsWritten = operationEvents;
                                final.InputStage = "prepare";
                                string clearFailure = InputWriteFailure(clearOk, clear.Length, clearWritten);
                                if (clearFailure != null)
                                    return WithReason(final, clearFailure, "清空输入事件写入未完成，请检查此会话输入框。");

                                Stopwatch clearWait = Stopwatch.StartNew();
                                bool cleared = false;
                                while (clearWait.ElapsedMilliseconds < 1600)
                                {
                                    if (cancellation.WaitOne(35))
                                        return WithReason(final, "input-clear-pending", "已暂停；清空输入结果待核对，尚未发送内容。");
                                    if (!VerifyTarget(request, out targetFailure) || !ConsoleContainsTarget(request.TargetPid))
                                        return WithReason(final, "input-clear-pending", "清空期间目标会话发生变化，尚未发送内容。");
                                    ConsoleScreenSnapshot clearedScreen;
                                    string clearedTitle;
                                    if (!ReadStableScreen(output, out clearedScreen, out clearedTitle, out nativeError)) continue;
                                    HelperResponse check = ParseScreen(clearedScreen, clearedTitle, request.Message, request.RequireIdleTitle, false, false, request.ForceReplaceInput);
                                    if (request.ForceReplaceInput)
                                    {
                                        // 强制路径不依赖某一版提示符，但不向仍存活的
                                        // 真实选项列表直接回车；Ctrl+C 只发一次。
                                        if (HasActiveChoiceSurface(clearedScreen, clearedTitle)) continue;
                                        HelperResponse emptyCheck = ParseScreen(clearedScreen, clearedTitle, request.Message, false, false);
                                        if (emptyCheck.ReasonCode == "draft-present") continue;
                                    }
                                    else if (check.ReasonCode == "draft-present") continue;
                                    // Clearing a multiline draft can reveal older output
                                    // above the editor. That viewport change is not new
                                    // work; use the freshly validated empty editor and
                                    // return its new signature as the send baseline.
                                    if (check.ReasonCode != "ready")
                                        return WithReason(final, "input-clear-pending", "清空后会话状态已变化，尚未发送内容，请检查此会话。");
                                    if (!Native.GetNumberOfConsoleInputEvents(input, out pending) || pending != 0) continue;
                                    ConsoleScreenSnapshot confirmedScreen;
                                    string confirmedTitle;
                                    if (!ReadStableScreen(output, out confirmedScreen, out confirmedTitle, out nativeError)) continue;
                                    if (!String.Equals(clearedTitle, confirmedTitle, StringComparison.Ordinal) || !SameScreen(clearedScreen, confirmedScreen)) continue;
                                    final = check;
                                    final.EventsWritten = operationEvents;
                                    final.ModeSwitchEvents = modeEvents;
                                    final.ClearedExistingInput = true;
                                    finalScreen = clearedScreen;
                                    finalTitle = clearedTitle;
                                    cleared = true;
                                    break;
                                }
                                if (!cleared)
                                    return WithReason(final, "input-clear-pending", "输入框清空结果待核验，稍后自动继续。");
                            }
                            if (request.ForceReplaceInput && GetEditorMode(finalScreen, finalTitle) > 1)
                            {
                                HelperResponse modeFailure = SwitchToInsert(request, output, input, cancellation, evidence, ref finalScreen, ref finalTitle, ref final, ref operationEvents);
                                if (modeFailure != null) return modeFailure;
                            }

                            final.InputStage = "prepare";
                            List<Native.INPUT_RECORD> records = new List<Native.INPUT_RECORD>();
                            foreach (char character in request.Message)
                            {
                                records.Add(MakeKey(true, 0, character));
                                records.Add(MakeKey(false, 0, character));
                            }
                            Native.INPUT_RECORD[] batch = records.ToArray();

                            if (!VerifyTarget(request, out targetFailure))
                                return operationEvents > 0 ? WithReason(final, "input-clear-pending", "输入准备后目标会话已变化，尚未发送内容。") : targetFailure;
                            if (!ConsoleContainsTarget(request.TargetPid))
                                return WithReason(final, "target-changed", "目标控制台已变化，请刷新会话。");
                            if (!String.Equals(finalTitle, ReadTitle(), StringComparison.Ordinal))
                                return WithReason(final, "console-changed", "Claude 状态正在变化，等待下一次检查。");
                            if (!Native.GetNumberOfConsoleInputEvents(input, out pending))
                            {
                                if (operationEvents > 0)
                                    return WithReason(final, "input-clear-pending", "清空后输入状态读取失败，尚未发送内容。");
                                return AttachedFailure("open-input-failed", "控制台输入状态读取失败。", Marshal.GetLastWin32Error());
                            }
                            if (pending != 0) return WithReason(final, "input-pending", "检测到待处理输入，本轮已跳过。");
                            // 文字单独入队；紧随突发文字的回车会被 Claude 当作粘贴中的换行。
                            if (cancellation.WaitOne(0))
                                return operationEvents > 0 ? WithReason(final, "input-clear-pending", "已暂停；输入准备已执行，尚未发送内容。") : Canceled();
                            uint written;
                            evidence.BeforeInputAttempt();
                            if (cancellation.WaitOne(0))
                                return operationEvents > 0 ? WithReason(final, "input-clear-pending", "已暂停；输入准备已执行，尚未发送内容。") : Canceled();
                            bool ok = Native.WriteConsoleInputW(input, batch, (uint)batch.Length, out written);
                            operationEvents += (int)written;
                            int writeError = ok ? 0 : Marshal.GetLastWin32Error();
                            final.EventsWritten = operationEvents;
                            final.NativeError = writeError;
                            final.InputStage = "partial-text";
                            string sendFailure = InputWriteFailure(ok, batch.Length, written);
                            if (sendFailure != null)
                                return WithReason(final, sendFailure, "输入事件写入待核验，稍后自动接续。");
                            final.InputStage = "text";
                            return CompleteSubmission(request, output, input, cancellation, evidence, final, ref operationEvents);
                        }
                    }
                }
                catch
                {
                    HelperResponse failure = Failure(operationEvents > 0 ? "input-clear-pending" : "helper-error",
                        operationEvents > 0 ? "部分输入已入队，后续操作待核验并自动接续。" : "控制台辅助操作异常，本轮已结束。", 0);
                    failure.EventsWritten = operationEvents;
                    failure.InputStage = "unknown";
                    return failure;
                }
                finally { Native.FreeConsole(); }
            }
        }

        private static HelperResponse CompleteSubmission(HelperRequest request, SafeFileHandle output, SafeFileHandle input,
            EventWaitHandle cancellation, InputAttemptEvidence evidence, HelperResponse response, ref int operationEvents)
        {
            const string pendingDetail = "文字已填入，正在核验并自动补提交；本轮保留现有文字。";
            Stopwatch wait = Stopwatch.StartNew();
            string previous = null, prepared = null;
            long stableSince = 0;
            while (wait.ElapsedMilliseconds < SubmissionPrepareMilliseconds)
            {
                if (cancellation.WaitOne(40)) return WithReason(response, "input-submit-pending", pendingDetail);
                HelperResponse targetFailure;
                if (!VerifyTarget(request, out targetFailure) || !ConsoleContainsTarget(request.TargetPid))
                    return WithReason(response, "input-submit-pending", pendingDetail);
                uint queued;
                if (!Native.GetNumberOfConsoleInputEvents(input, out queued)) return WithReason(response, "input-submit-pending", pendingDetail);
                if (queued != 0) { previous = null; continue; }
                ConsoleScreenSnapshot current;
                string title;
                int error;
                if (!ReadStableScreen(output, out current, out title, out error)) { previous = null; continue; }
                if (response.InputStage == "enter" && SubmissionObserved(current, title, request.Message, response.ActivitySignature))
                {
                    response.Sent = true;
                    return WithReason(response, "sent", "已观察到上次回车生效，本轮未追加输入。");
                }
                if (ClassifyTitle(title) == -1)
                    return WithReason(response, "input-submit-pending", pendingDetail);
                string activity;
                if (!PreparedMessageMatches(current, title, request.Message, out activity)) { previous = null; continue; }
                string inputKey = PreparedInputKey(current, title);
                // 只对完整草稿与输入几何计稳定时间；光标闪烁、标题更新和后台状态栏重绘不属于新输入。
                if (previous == null || previous != inputKey) { previous = inputKey; stableSince = wait.ElapsedMilliseconds; continue; }
                if (wait.ElapsedMilliseconds - stableSince < PasteSettleMilliseconds) continue;
                response.ActivitySignature = activity;
                prepared = inputKey;
                break;
            }
            if (prepared == null) return WithReason(response, "input-submit-pending", pendingDetail);

            // 等待期间用户可能编辑或切换界面；回车前再次核对整个已回显草稿，强制模式也不跳过。
            HelperResponse failure;
            ConsoleScreenSnapshot finalScreen;
            string finalTitle, finalActivity;
            int nativeError;
            uint pending;
            if (!VerifyTarget(request, out failure) || !ConsoleContainsTarget(request.TargetPid) ||
                !ReadStableScreen(output, out finalScreen, out finalTitle, out nativeError) ||
                ClassifyTitle(finalTitle) == -1 || prepared != PreparedInputKey(finalScreen, finalTitle) ||
                !PreparedMessageMatches(finalScreen, finalTitle, request.Message, out finalActivity) ||
                !Native.GetNumberOfConsoleInputEvents(input, out pending) || pending != 0 || cancellation.WaitOne(0))
                return WithReason(response, "input-submit-pending", pendingDetail);
            Native.INPUT_RECORD[] enter = new Native.INPUT_RECORD[] { MakeKey(true, 0x0D, '\r'), MakeKey(false, 0x0D, '\r') };
            evidence.BeforeInputAttempt();
            if (cancellation.WaitOne(0)) return WithReason(response, "input-submit-pending", pendingDetail);
            uint written;
            bool ok = Native.WriteConsoleInputW(input, enter, (uint)enter.Length, out written);
            operationEvents += (int)written;
            response.EventsWritten = operationEvents;
            if (written > 0) response.InputStage = "enter";
            response.NativeError = ok ? 0 : Marshal.GetLastWin32Error();
            if (InputWriteFailure(ok, enter.Length, written) != null) return WithReason(response, "input-submit-pending", pendingDetail);

            // 入队不等于接收。观察编辑区退出或明确忙碌；仅回车事件数变化不记成功。
            wait.Restart();
            while (wait.ElapsedMilliseconds < SubmissionObserveMilliseconds)
            {
                if (cancellation.WaitOne(40)) return WithReason(response, "input-submit-pending", pendingDetail);
                if (!VerifyTarget(request, out failure) || !ConsoleContainsTarget(request.TargetPid)) return WithReason(response, "input-submit-pending", pendingDetail);
                if (!Native.GetNumberOfConsoleInputEvents(input, out pending) || pending != 0) continue;
                if (!ReadStableScreen(output, out finalScreen, out finalTitle, out nativeError)) continue;
                if (SubmissionObserved(finalScreen, finalTitle, request.Message, response.ActivitySignature))
                {
                    response.Sent = true;
                    return WithReason(response, "sent", "文字与回车已分阶段提交，已观察到会话状态变化；模型回复仍待确认。");
                }
            }
            return WithReason(response, "input-submit-pending", pendingDetail);
        }

        private static HelperResponse RecoverSubmission(HelperRequest request, SafeFileHandle output, SafeFileHandle input,
            EventWaitHandle cancellation, InputAttemptEvidence evidence, ConsoleScreenSnapshot screen, string title, ref int operationEvents)
        {
            HelperResponse response = new HelperResponse { Attached = true, Readable = true, Title = title,
                InputStage = request.PendingInputStage, ActivitySignature = request.ExpectedActivitySignature };
            uint queued;
            if (cancellation.WaitOne(0)) return WithReason(response, "canceled", "已按手动暂停停止接续输入。");
            HelperResponse failure;
            if (!VerifyTarget(request, out failure) || !ConsoleContainsTarget(request.TargetPid))
                return WithReason(response, "target-changed", "目标身份已变化，请刷新会话列表。");
            if (!Native.GetNumberOfConsoleInputEvents(input, out queued) || queued != 0)
                return WithReason(response, "input-submit-pending", "等待已入队按键消费后自动核验。");
            if (SubmissionObserved(screen, title, request.Message, request.ExpectedActivitySignature))
            {
                if (request.PendingInputStage == "enter")
                {
                    response.Sent = true;
                    return WithReason(response, "sent", "已核实上次回车后的提交状态，本轮未重复输入。");
                }
                if (request.PendingInputStage == "unknown")
                    return WithReason(response, "recovery-settled", "已观察到会话继续活动，恢复监控；未将遗失回执计为成功。");
            }
            HelperResponse observed = ParseScreen(screen, title, request.Message, false);
            if (observed.ReasonCode == "title-busy" || observed.ReasonCode == "busy-screen")
                return WithReason(response, "input-submit-pending", "当前一轮仍在执行，保持监控，空闲后接续输入。");
            string activity;
            if (PreparedMessageMatches(screen, title, request.Message, out activity))
            {
                // 此入口只提交逐字相同的现有草稿，既不重写正文，也不再清空。
                if (response.InputStage != "enter") response.InputStage = "text";
                return CompleteSubmission(request, output, input, cancellation, evidence, response, ref operationEvents);
            }
            bool empty = ReadSubmissionInput(screen, title, String.Empty, false, out activity);
            bool restartPreparation = request.PendingInputStage == "prepare" || request.PendingInputStage == "partial-text" ||
                (request.PendingInputStage == "text" && empty) ||
                (!empty && (request.ForceReplaceInput || request.ReplaceExistingInput));
            HelperResponse ready = ParseScreen(screen, title, request.Message, request.RequireIdleTitle, false,
                request.ReplaceExistingInput, request.ForceReplaceInput);
            if (restartPreparation && ready.ReasonCode == "ready")
                return WithReason(response, "retry-ready", "已复核当前输入状态，重新等待静默后自动准备输入。");
            return WithReason(response, "input-submit-pending", "输入状态尚在变化，保持监控并稍后自动核验。");
        }

        private static bool SubmissionObserved(ConsoleScreenSnapshot screen, string title, string message, string baseline)
        {
            string activity;
            // 忙碌标题本身不证明消息已提交：原草稿仍在输入框时继续等待。
            if (!ReadSubmissionInput(screen, title, String.Empty, false, out activity)) return false;
            HelperResponse observed = ParseScreen(screen, title, message, false);
            return observed.ReasonCode == "title-busy" || observed.ReasonCode == "busy-screen" ||
                (!String.IsNullOrEmpty(baseline) && !String.Equals(baseline, activity, StringComparison.Ordinal));
        }

        // 完整文字匹配仅用于本次提交与接续；普通模式仍保留用户草稿。
        private static bool PreparedMessageMatches(ConsoleScreenSnapshot screen, string title, string message, out string activity)
        {
            return ReadSubmissionInput(screen, title, message, true, out activity);
        }

        private static PromptSurface FindSubmissionPrompt(ConsoleScreenSnapshot screen, string[] rows, string title)
        {
            PromptSurface prompt = FindPrompt(screen, rows, title);
            if (prompt != null) return prompt;
            for (int y = rows.Length - 2; y > 0; --y)
            {
                PromptSurface candidate = ParsePromptLine(screen, y);
                if (candidate == null || (!IsRule(rows[y - 1]) && !IsCaptionedTopRule(rows[y - 1], title))) continue;
                for (int b = y + 1; b < rows.Length && b <= y + 64; ++b)
                {
                    if (!IsRule(rows[b]) && !IsFooter(rows[b])) continue;
                    int last = rows.Length - 1;
                    while (last > b && String.IsNullOrWhiteSpace(rows[last])) --last;
                    candidate.Top = y - 1; candidate.Bottom = b;
                    bool nativeCaret = screen.CursorRow >= y && screen.CursorRow < b;
                    if (last - b <= 6 && (nativeCaret || HasSubmissionCaret(screen, candidate))) return candidate;
                    break;
                }
            }
            return null;
        }

        private static bool HasSubmissionCaret(ConsoleScreenSnapshot screen, PromptSurface prompt)
        {
            int count = 0;
            for (int y = prompt.Row; y < prompt.Bottom; ++y)
            {
                if (!HasAttributes(screen, y)) return false;
                int start = y == prompt.Row ? prompt.Start : prompt.Boxed ? prompt.LeftWall + 1 : 0;
                int end = prompt.Boxed ? prompt.RightWall : screen.Rows[y].Length;
                for (int x = start; x < end; ++x)
                    if ((screen.Attributes[y][x] & ReverseVideo) != 0 && (screen.Attributes[y][x] & TrailingCell) == 0) ++count;
            }
            return count == 1;
        }

        private static string PreparedInputKey(ConsoleScreenSnapshot screen, string title)
        {
            string[] rows = new string[screen.Rows.Length];
            for (int y = 0; y < rows.Length; ++y) rows[y] = CellText(screen, y, 0, screen.Rows[y].Length);
            PromptSurface prompt = FindSubmissionPrompt(screen, rows, title);
            return prompt == null ? null : screen.Width + ":" + prompt.Top + ":" + prompt.Row + ":" + prompt.Start + ":" + prompt.Bottom + ":" + prompt.LeftWall + ":" + prompt.RightWall;
        }

        private static bool ReadSubmissionInput(ConsoleScreenSnapshot screen, string title, string message, bool checkState, out string activity)
        {
            activity = null;
            if (screen == null || screen.Rows == null || screen.ViewportLeft != 0 || screen.CursorRow < 0 || screen.CursorRow >= screen.Rows.Length ||
                screen.CursorColumn < 0 || screen.CursorColumn >= screen.Width) return false;
            string[] rows = new string[screen.Rows.Length];
            for (int y = 0; y < rows.Length; ++y) rows[y] = CellText(screen, y, 0, screen.Rows[y].Length);
            PromptSurface prompt = FindSubmissionPrompt(screen, rows, title);
            if (prompt == null || HasActiveChoiceSurface(rows, prompt)) return false;
            if (checkState && (ClassifyTitle(title) == -1 || HasEditorMode(rows, prompt.Bottom, NonInsertEditorMode))) return false;
            string[] stateRows = (string[])rows.Clone();
            for (int y = prompt.Top + 1; y < prompt.Bottom; ++y) stateRows[y] = String.Empty;
            if (checkState && LooksBusy(stateRows)) return false;
            for (int y = 0; y < prompt.Bottom; ++y) stateRows[y] = String.Empty;
            if (LooksLikeDialog(stateRows)) return false;
            // 终端物理软换行从第零列续写，编辑器逻辑换行则保留提示符缩进；两种均须逐字吻合。
            var positions = new HashSet<int> { 0 };
            for (int y = prompt.Row; y < prompt.Bottom; ++y)
            {
                int start = y == prompt.Row ? prompt.Start : prompt.Boxed ? prompt.LeftWall + 1 : prompt.Start;
                int end = prompt.Boxed ? prompt.RightWall : screen.Rows[y].Length;
                if (prompt.Boxed && (screen.Rows[y].Length <= prompt.RightWall || !IsVertical(screen.Rows[y][prompt.LeftWall]) || !IsVertical(screen.Rows[y][prompt.RightWall]))) return false;
                var next = new HashSet<int>();
                int[] starts = !prompt.Boxed && y != prompt.Row ? new int[] { 0, start } : new int[] { start };
                foreach (int column in starts)
                {
                    if (y != prompt.Row && !prompt.Boxed && column > 0 && !String.IsNullOrWhiteSpace(CellText(screen, y, 0, column))) continue;
                    string line = CellText(screen, y, column, end).TrimEnd(' ');
                    if (message.Length == 0 && y == prompt.Row && IsProvenPlaceholder(screen, prompt, line)) line = String.Empty;
                    foreach (int position in positions)
                    {
                        if (line.Length == 0) { next.Add(position); continue; }
                        MatchInputPart(message, line, position, next);
                        if (y != prompt.Row)
                        {
                            int afterSpace = position;
                            while (afterSpace < message.Length && message[afterSpace] == ' ') ++afterSpace;
                            if (afterSpace != position) MatchInputPart(message, line, afterSpace, next);
                        }
                    }
                }
                if (next.Count == 0) return false;
                positions = next;
            }
            if (!positions.Contains(message.TrimEnd(' ').Length)) return false;
            activity = CreateActivitySignature(rows, prompt);
            return true;
        }

        private static void MatchInputPart(string message, string line, int position, HashSet<int> matches)
        {
            if (position + line.Length <= message.Length && String.CompareOrdinal(message, position, line, 0, line.Length) == 0)
                matches.Add(position + line.Length);
        }

        private static bool IsLocalEvidencePath(string path)
        {
            try
            {
                if (String.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
                string full = Path.GetFullPath(path);
                if (!String.Equals(path, full, StringComparison.OrdinalIgnoreCase) ||
                    !path.EndsWith(".input-attempt", StringComparison.Ordinal)) return false;
                return new DriveInfo(Path.GetPathRoot(full)).DriveType == DriveType.Fixed;
            }
            catch { return false; }
        }

        private static void StartInputEvidence(string requestPath, string responsePath, string markerPath)
        {
            if (!IsLocalEvidencePath(markerPath) ||
                !String.Equals(markerPath, responsePath + ".input-attempt", StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(Path.GetDirectoryName(Path.GetFullPath(requestPath)), Path.GetDirectoryName(responsePath), StringComparison.OrdinalIgnoreCase) ||
                File.Exists(markerPath) || Directory.Exists(markerPath)) throw new InvalidDataException();
            using (FileStream started = CreateEvidenceFile(markerPath + ".started")) { }
        }

        private static FileStream CreateEvidenceFile(string path)
        {
            FileStream stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            try
            {
                stream.WriteByte((byte)'v'); stream.WriteByte((byte)'1');
                stream.Flush(true);
                return stream;
            }
            catch { stream.Dispose(); throw; }
        }

        private sealed class InputAttemptEvidence : IDisposable
        {
            private readonly string path;
            private FileStream attempt;

            public InputAttemptEvidence(string markerPath)
            {
                if (String.IsNullOrEmpty(markerPath)) return;
                if (!IsLocalEvidencePath(markerPath) || File.Exists(markerPath) || Directory.Exists(markerPath)) throw new InvalidDataException();
                using (FileStream started = new FileStream(markerPath + ".started", FileMode.Open, FileAccess.Read, FileShare.Read))
                    if (started.Length != 2 || started.ReadByte() != (byte)'v' || started.ReadByte() != (byte)'1') throw new InvalidDataException();
                path = markerPath;
            }

            public void BeforeInputAttempt()
            {
                // 先持久记录再调用 Win32；回执遗失时，只有新版 started 存在且
                // attempt 缺失才证明零输入。持锁到操作结束，防止中途删掉证据。
                if (path != null && attempt == null) attempt = CreateEvidenceFile(path);
            }

            public void Dispose()
            {
                // 证据已在写入前 Flush(true)，收尾释放异常不覆盖真实输入事件回执。
                try { if (attempt != null) attempt.Dispose(); }
                catch { }
            }
        }

        private static bool ValidRequest(HelperRequest request)
        {
            if (request == null || (request.Operation != "probe" && request.Operation != "send" && request.Operation != "title" && request.Operation != "window" && request.Operation != "recover") ||
                request.TargetPid <= 0 || request.TargetStartTimeUtcTicks <= 0 ||
                request.TargetStartTimeUtcTicks > DateTime.MaxValue.Ticks || !ValidMessage(request.Message) ||
                String.IsNullOrEmpty(request.CancelEventName) || !request.CancelEventName.StartsWith(CancelEventPrefix, StringComparison.Ordinal)) return false;
            if (request.Operation == "recover" && request.PendingInputStage != "prepare" && request.PendingInputStage != "partial-text" &&
                request.PendingInputStage != "text" && request.PendingInputStage != "enter" && request.PendingInputStage != "unknown") return false;
            Guid eventId;
            if (!Guid.TryParseExact(request.CancelEventName.Substring(CancelEventPrefix.Length), "N", out eventId)) return false;
            if (!String.IsNullOrEmpty(request.ExpectedActivitySignature))
            {
                if (request.ExpectedActivitySignature.Length != 64) return false;
                foreach (char c in request.ExpectedActivitySignature)
                    if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            }
            return true;
        }

        private static string InputWriteFailure(bool succeeded, int requested, uint written)
        {
            if (written > 0 && written != requested) return "write-partial";
            return succeeded && written == requested ? null : "write-failed";
        }

        // 0 = 普通无标签编辑器，1 = 明确 INSERT，2 = NORMAL，3 = VISUAL。
        // 只读取已识别输入框的页脚，正文中的示例标签没有切换含义。
        private static int GetEditorMode(ConsoleScreenSnapshot screen, string title)
        {
            string[] rows = new string[screen.Rows.Length];
            for (int y = 0; y < rows.Length; ++y) rows[y] = CellText(screen, y, 0, screen.Rows[y].Length);
            PromptSurface prompt = FindPrompt(screen, rows, title);
            int last = rows.Length - 1;
            while (last >= 0 && String.IsNullOrWhiteSpace(rows[last])) --last;
            int footer = prompt == null ? FindFooter(rows, Math.Max(0, last - 6), last) : prompt.Bottom;
            if (footer < 0) return 0;
            if (HasEditorMode(rows, footer, VisualEditorMode)) return 3;
            if (HasEditorMode(rows, footer, NormalEditorMode)) return 2;
            return HasEditorMode(rows, footer, InsertEditorMode) ? 1 : 0;
        }

        private static HelperResponse SwitchToInsert(HelperRequest request, SafeFileHandle output, SafeFileHandle input,
            EventWaitHandle cancellation, InputAttemptEvidence evidence, ref ConsoleScreenSnapshot screen, ref string title, ref HelperResponse response, ref int operationEvents)
        {
            int mode = GetEditorMode(screen, title);
            int modeEvents = response.ModeSwitchEvents;
            bool clearedExistingInput = response.ClearedExistingInput;
            // VISUAL 先仅退出选区，确认 NORMAL 后才发 i；NORMAL 只发一次 i。
            // 普通无 Vim 标签的编辑器不进入此分支，i 永远不混入发送正文。
            for (int step = 0; mode > 1 && step < 2; ++step)
            {
                HelperResponse targetFailure;
                uint pending;
                if (cancellation.WaitOne(0))
                    return operationEvents > 0 ? WithReason(response, "input-mode-pending", "已暂停；输入模式调整结果待核对，尚未发送内容。") : Canceled();
                if (!VerifyTarget(request, out targetFailure) || !ConsoleContainsTarget(request.TargetPid))
                    return WithReason(response, "input-mode-pending", "模式调整期间目标状态变化，尚未发送内容。");
                ConsoleScreenSnapshot before;
                string beforeTitle;
                int nativeError;
                if (!ReadStableScreen(output, out before, out beforeTitle, out nativeError) ||
                    !String.Equals(title, beforeTitle, StringComparison.Ordinal) || !SameScreen(screen, before))
                    return WithReason(response, operationEvents > 0 ? "input-mode-pending" : "console-changed", "输入画面正在变化，尚未调整后续输入。");
                if (!Native.GetNumberOfConsoleInputEvents(input, out pending) || pending != 0)
                    return WithReason(response, operationEvents > 0 ? "input-mode-pending" : "input-pending", "检测到待处理输入，尚未调整后续输入。");
                bool visual = mode == 3;
                Native.INPUT_RECORD[] batch = visual
                    ? new Native.INPUT_RECORD[] { MakeKey(true, 0x1B, '\u001b'), MakeKey(false, 0x1B, '\u001b') }
                    : new Native.INPUT_RECORD[] { MakeKey(true, 0x49, 'i'), MakeKey(false, 0x49, 'i') };
                if (cancellation.WaitOne(0))
                    return operationEvents > 0 ? WithReason(response, "input-mode-pending", "已暂停；输入模式调整结果待核对，尚未发送内容。") : Canceled();
                uint written;
                evidence.BeforeInputAttempt();
                if (cancellation.WaitOne(0))
                    return operationEvents > 0 ? WithReason(response, "input-mode-pending", "已暂停；输入模式调整结果待核对，尚未发送内容。") : Canceled();
                bool ok = Native.WriteConsoleInputW(input, batch, (uint)batch.Length, out written);
                operationEvents += (int)written;
                modeEvents += (int)written;
                response.EventsWritten = operationEvents;
                response.ModeSwitchEvents = modeEvents;
                string writeFailure = InputWriteFailure(ok, batch.Length, written);
                if (writeFailure != null)
                    return WithReason(response, writeFailure, "输入模式事件未完整写入，请检查此会话。");
                int expectedMode = visual ? 2 : 1;
                Stopwatch wait = Stopwatch.StartNew();
                bool confirmed = false;
                while (wait.ElapsedMilliseconds < 1600)
                {
                    if (cancellation.WaitOne(25))
                        return WithReason(response, "input-mode-pending", "已暂停；输入模式调整结果待核对，尚未发送内容。");
                    if (!VerifyTarget(request, out targetFailure) || !ConsoleContainsTarget(request.TargetPid))
                        return WithReason(response, "input-mode-pending", "输入模式调整期间目标变化，尚未发送内容。");
                    ConsoleScreenSnapshot next;
                    string nextTitle;
                    if (!ReadStableScreen(output, out next, out nextTitle, out nativeError)) continue;
                    HelperResponse check = ParseScreen(next, nextTitle, request.Message, request.RequireIdleTitle, false, false, true);
                    if (check.ReasonCode != "ready")
                        return WithReason(response, "input-mode-pending", "输入模式调整后会话状态变化，尚未发送内容。");
                    if (GetEditorMode(next, nextTitle) != expectedMode) continue;
                    if (!Native.GetNumberOfConsoleInputEvents(input, out pending) || pending != 0) continue;
                    ConsoleScreenSnapshot stable;
                    string stableTitle;
                    if (!ReadStableScreen(output, out stable, out stableTitle, out nativeError) ||
                        !String.Equals(nextTitle, stableTitle, StringComparison.Ordinal) || !SameScreen(next, stable)) continue;
                    response = check;
                    response.EventsWritten = operationEvents;
                    response.ModeSwitchEvents = modeEvents;
                    response.ClearedExistingInput = clearedExistingInput;
                    screen = next;
                    title = nextTitle;
                    mode = expectedMode;
                    confirmed = true;
                    break;
                }
                if (!confirmed) return WithReason(response, "input-mode-pending", "输入模式调整结果待核验，稍后自动继续。");
            }
            return mode == 1 ? null : WithReason(response, "input-mode-pending", "输入模式尚未就绪，保持监控并稍后自动核验。");
        }

        private static bool ValidMessage(string message)
        {
            if (String.IsNullOrWhiteSpace(message) || message.Length > MaxMessageLength) return false;
            for (int i = 0; i < message.Length; ++i)
            {
                char c = message[i];
                if (Char.IsControl(c) || c == '\u2028' || c == '\u2029') return false;
                if (Char.IsHighSurrogate(c))
                {
                    if (i + 1 == message.Length || !Char.IsLowSurrogate(message[++i])) return false;
                }
                else if (Char.IsLowSurrogate(c)) return false;
            }
            return true;
        }

        private static bool VerifyTarget(HelperRequest request, out HelperResponse failure)
        {
            failure = null;
            try
            {
                using (Process target = Process.GetProcessById(request.TargetPid))
                {
                    if (target.HasExited || !String.Equals(target.ProcessName, "claude", StringComparison.OrdinalIgnoreCase) ||
                        target.StartTime.ToUniversalTime().Ticks != request.TargetStartTimeUtcTicks)
                    {
                        failure = Failure("target-changed", "目标进程已变化，请刷新并重新选择会话。", 0);
                        return false;
                    }
                }
                return true;
            }
            catch
            {
                failure = Failure("target-unavailable", "目标进程已退出或访问失败，请刷新会话。", 0);
                return false;
            }
        }

        private static bool ConsoleContainsTarget(int pid)
        {
            uint[] processes = new uint[4096];
            uint count = Native.GetConsoleProcessList(processes, (uint)processes.Length);
            if (count == 0 || count > processes.Length) return false;
            for (int i = 0; i < count; ++i) if (processes[i] == (uint)pid) return true;
            return false;
        }

        private static SafeFileHandle OpenConsole(string name, uint access)
        {
            return Native.CreateFileW(name, access, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        }

        private static bool ReadStableScreen(SafeFileHandle output, out ConsoleScreenSnapshot snapshot, out string title, out int error)
        {
            snapshot = null;
            title = ReadTitle();
            error = 0;
            Native.CONSOLE_SCREEN_BUFFER_INFO before;
            if (!Native.GetConsoleScreenBufferInfo(output, out before)) { error = Marshal.GetLastWin32Error(); return false; }
            int width = before.Window.Right - before.Window.Left + 1;
            int height = before.Window.Bottom - before.Window.Top + 1;
            if (width < 1 || height < 1 || width > 4096 || height > 2048 || (long)width * height > 524288) return false;
            Native.CHAR_INFO[] cells = new Native.CHAR_INFO[width * height];
            Native.COORD size = new Native.COORD { X = (short)width, Y = (short)height };
            Native.COORD origin = new Native.COORD();
            Native.SMALL_RECT region = before.Window;
            if (!Native.ReadConsoleOutputW(output, cells, size, origin, ref region)) { error = Marshal.GetLastWin32Error(); return false; }
            Native.CONSOLE_SCREEN_BUFFER_INFO after;
            if (!Native.GetConsoleScreenBufferInfo(output, out after)) { error = Marshal.GetLastWin32Error(); return false; }
            string titleAfter = ReadTitle();
            if (!SameRegion(region, before.Window) || !SameBufferInfo(before, after) || title != titleAfter) return false;

            snapshot = new ConsoleScreenSnapshot();
            snapshot.Rows = new string[height];
            snapshot.Attributes = new ushort[height][];
            snapshot.Width = width;
            snapshot.ViewportLeft = before.Window.Left;
            snapshot.CursorColumn = before.CursorPosition.X - before.Window.Left;
            snapshot.CursorRow = before.CursorPosition.Y - before.Window.Top;
            snapshot.DefaultAttributes = before.Attributes;
            for (int y = 0; y < height; ++y)
            {
                char[] row = new char[width];
                ushort[] attributes = new ushort[width];
                for (int x = 0; x < width; ++x)
                {
                    Native.CHAR_INFO cell = cells[y * width + x];
                    row[x] = cell.UnicodeChar == '\0' ? ' ' : cell.UnicodeChar;
                    attributes[x] = cell.Attributes;
                }
                snapshot.Rows[y] = new string(row);
                snapshot.Attributes[y] = attributes;
            }
            return true;
        }

        private static string ReadTitle()
        {
            StringBuilder title = new StringBuilder(4096);
            uint length = Native.GetConsoleTitleW(title, (uint)title.Capacity);
            return length == 0 || length >= title.Capacity - 1 ? String.Empty : title.ToString();
        }

        private static bool SameRegion(Native.SMALL_RECT a, Native.SMALL_RECT b)
        {
            return a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;
        }

        private static bool SameBufferInfo(Native.CONSOLE_SCREEN_BUFFER_INFO a, Native.CONSOLE_SCREEN_BUFFER_INFO b)
        {
            return SameRegion(a.Window, b.Window) && a.Size.X == b.Size.X && a.Size.Y == b.Size.Y &&
                a.CursorPosition.X == b.CursorPosition.X && a.CursorPosition.Y == b.CursorPosition.Y && a.Attributes == b.Attributes;
        }

        private static bool SameScreen(ConsoleScreenSnapshot a, ConsoleScreenSnapshot b)
        {
            if (a.CursorColumn != b.CursorColumn || a.CursorRow != b.CursorRow || a.Width != b.Width ||
                a.ViewportLeft != b.ViewportLeft || a.DefaultAttributes != b.DefaultAttributes || a.Rows.Length != b.Rows.Length) return false;
            for (int y = 0; y < a.Rows.Length; ++y)
            {
                if (!String.Equals(a.Rows[y], b.Rows[y], StringComparison.Ordinal)) return false;
                for (int x = 0; x < a.Attributes[y].Length; ++x)
                    if (a.Attributes[y][x] != b.Attributes[y][x]) return false;
            }
            return true;
        }

        // Pure parsing seam: no process access, console calls, file writes, or input events.
        public static HelperResponse ParseScreen(ConsoleScreenSnapshot screen, string title, string message, bool requireIdleTitle)
        {
            return ParseScreen(screen, title, message, requireIdleTitle, false);
        }

        public static HelperResponse ParseScreen(ConsoleScreenSnapshot screen, string title, string message, bool requireIdleTitle, bool requireVimInsert)
        {
            // Legacy callers may still serialize this field. Ordinary Claude
            // editing has no INSERT label and must not depend on one.
            return ParseScreen(screen, title, message, requireIdleTitle, requireVimInsert, false);
        }

        public static HelperResponse ParseScreen(ConsoleScreenSnapshot screen, string title, string message, bool requireIdleTitle, bool requireVimInsert, bool replaceExistingInput)
        {
            return ParseScreen(screen, title, message, requireIdleTitle, requireVimInsert, replaceExistingInput, false);
        }

        public static HelperResponse ParseScreen(ConsoleScreenSnapshot screen, string title, string message, bool requireIdleTitle, bool requireVimInsert, bool replaceExistingInput, bool forceReplaceInput)
        {
            HelperResponse response = new HelperResponse();
            response.Attached = true;
            response.Title = title ?? String.Empty;
            response.InputText = String.Empty;
            if (!ValidMessage(message)) return WithReason(response, "invalid-request", "发送内容请使用 1–500 个字符的单行文字。");
            if (screen == null || screen.Rows == null || screen.Rows.Length == 0 || screen.Rows.Length > 2048)
                return WithReason(response, "console-unreadable", "控制台画面读取失败，本轮已跳过。");
            for (int row = 0; row < screen.Rows.Length; ++row)
                if (screen.Rows[row] == null || screen.Rows[row].Length > 4096)
                    return WithReason(response, "console-unreadable", "控制台画面数据不完整，本轮已跳过。");
            response.Readable = true;
            int titleState = ClassifyTitle(title);
            response.IsIdle = titleState == 1;
            string[] detectionRows = new string[screen.Rows.Length];
            for (int row = 0; row < screen.Rows.Length; ++row)
                detectionRows[row] = CellText(screen, row, 0, screen.Rows[row].Length);
            PromptSurface prompt = FindPrompt(screen, detectionRows, title);
            response.ActivitySignature = CreateActivitySignature(detectionRows, prompt);
            string[] stateRows = (string[])detectionRows.Clone();
            // Draft text is not a live confirmation dialog or a running task.
            // Still inspect the complete transcript and footer around the editor.
            if (prompt != null)
                for (int row = prompt.Top + 1; row < prompt.Bottom; ++row) stateRows[row] = String.Empty;
            bool activeChoice = HasActiveChoiceSurface(screen, title);
            string[] dialogRows = (string[])stateRows.Clone();
            if (prompt != null)
                for (int row = 0; row < prompt.Bottom; ++row) dialogRows[row] = String.Empty;
            response.DialogLike = activeChoice || LooksLikeDialog(dialogRows);
            if (!forceReplaceInput && response.DialogLike) return WithReason(response, "dialog", "检测到当前确认、权限或选择界面，等待手动处理。");
            if (LooksBusy(stateRows, activeChoice)) return WithReason(response, "busy-screen", "Claude 仍在处理任务，本轮已跳过。");
            if (titleState == -1) return WithReason(response, "title-busy", "Claude 标题显示忙碌，等待任务结束。");
            if (forceReplaceInput)
            {
                response.InputRecognized = prompt != null;
                return WithReason(response, "ready", "控制台已稳定，强制覆盖将在准备输入后发送。");
            }
            if (requireIdleTitle && titleState != 1) return WithReason(response, "title-unknown", "标题未显示明确空闲标记，本轮已跳过。");

            if (screen.ViewportLeft != 0 || screen.CursorRow < 0 || screen.CursorRow >= screen.Rows.Length || screen.CursorColumn < 0 ||
                (screen.Width > 0 && screen.CursorColumn >= screen.Width))
                return WithReason(response, "input-unrecognized", "光标不在可识别的输入区域，本轮已跳过。");
            if (prompt == null) return WithReason(response, "input-unrecognized", "尚未识别 Claude 输入框；请保持输入区域可见。");
            response.InputRecognized = true;
            if (!forceReplaceInput && HasEditorMode(detectionRows, prompt.Bottom, NonInsertEditorMode))
                return WithReason(response, "editor-not-insert", "输入框当前处于命令或选区状态，等待恢复普通文字编辑。");
            if (replaceExistingInput || forceReplaceInput)
                return WithReason(response, "ready", "已识别空闲输入框，将替换现有内容后发送。");
            if (screen.CursorRow != prompt.Row && !prompt.NativeCursorBeforePrompt)
                return WithReason(response, "draft-present", "输入框含多行内容或光标已移动，保留现有草稿。");
            for (int y = prompt.Top + 1; y < prompt.Bottom; ++y)
            {
                if (y == prompt.Row) continue;
                string line = screen.Rows[y];
                if (prompt.Boxed)
                {
                    if (line.Length <= prompt.RightWall || !IsVertical(line[prompt.LeftWall]) || !IsVertical(line[prompt.RightWall]))
                        return WithReason(response, "draft-present", "输入框有额外内容，保留现有草稿。");
                    line = CellText(screen, y, prompt.LeftWall + 1, prompt.RightWall);
                }
                if (!String.IsNullOrWhiteSpace(line))
                    return WithReason(response, "draft-present", "输入框有多行内容，保留现有草稿。");
            }

            string content = CellText(screen, prompt.Row, prompt.Start, prompt.End).TrimEnd(' ');
            if (content.Length == 0)
            {
                if (screen.CursorColumn != prompt.Start && !prompt.NativeCursorBeforePrompt)
                    return WithReason(response, "draft-present", "输入位置有变化，保留现有草稿。");
            }
            else if (IsProvenPlaceholder(screen, prompt, content))
            {
                // A known dim suggestion is rendered after an empty caret. Never erase it:
                // normal typing lets Claude replace its own placeholder.
            }
            else return WithReason(response, "draft-present", "输入框已有内容，保留现有草稿。");
            return WithReason(response, "ready", "已识别空闲输入框，发送条件满足。");
        }

        private static string CreateActivitySignature(string[] rows, PromptSurface prompt)
        {
            StringBuilder activity = new StringBuilder();
            int end = prompt == null ? rows.Length : Math.Max(0, prompt.Top);
            for (int y = 0; y < end; ++y)
            {
                string row = rows[y].TrimEnd();
                if (String.IsNullOrWhiteSpace(row) || IsFooter(row)) continue;
                // Claude's live elapsed-time line is chrome, not new output.
                string trimmed = row.TrimStart();
                if (trimmed.Length > 0 && "✻✽✢✶✳".IndexOf(trimmed[0]) >= 0 &&
                    Regex.IsMatch(trimmed, @"\b(?:for|in)\s+\d+(?:\.\d+)?(?:s|m|h|ms)\b", RegexOptions.CultureInvariant)) continue;
                activity.Append(row).Append('\n');
            }
            using (SHA256 hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Utf8.GetBytes(activity.ToString()))).Replace("-", String.Empty).ToLowerInvariant();
        }

        private static bool HasConfirmedDraft(ConsoleScreenSnapshot screen, string title)
        {
            string[] rows = new string[screen.Rows.Length];
            for (int y = 0; y < rows.Length; ++y) rows[y] = CellText(screen, y, 0, screen.Rows[y].Length);
            PromptSurface prompt = FindPrompt(screen, rows, title);
            if (prompt == null) return false;
            for (int y = prompt.Top + 1; y < prompt.Bottom; ++y)
            {
                int start = y == prompt.Row ? prompt.Start : prompt.Boxed ? prompt.LeftWall + 1 : 0;
                int end = prompt.Boxed ? prompt.RightWall : screen.Rows[y].Length;
                if (CellText(screen, y, start, end).TrimEnd(' ').Length > 0) return true;
            }
            // A native caret inside the editor beyond the insertion origin can
            // prove a whitespace/newline-only draft. A stale caret outside it
            // is not evidence, and must never trigger an empty-editor Ctrl+C.
            return !prompt.NativeCursorBeforePrompt && screen.CursorRow >= prompt.Row && screen.CursorRow < prompt.Bottom &&
                (screen.CursorRow > prompt.Row || screen.CursorColumn > prompt.Start);
        }

        // 1 = explicit idle marker, -1 = known spinner, 0 = unknown.
        public static int ClassifyTitle(string title)
        {
            if (String.IsNullOrWhiteSpace(title)) return 0;
            string text = StripElevationPrefix(title);
            if (text.Length == 0) return 0;
            char first = text[0];
            if (first == '✳' || first == '*') return 1;
            if ("◐◓◑◒⠋⠙⠹⠸⠼⠴⠦⠧⠇⠏⠂⠄⡀⢀⠠⠐⠈⣷⣯⣟⡿⢿⣻⣽⣾✢✶✻✽".IndexOf(first) >= 0) return -1;
            return 0;
        }

        private static string StripElevationPrefix(string title)
        {
            string text = (title ?? String.Empty).TrimStart();
            foreach (string prefix in new string[] { "管理员:", "管理员：", "Administrator:" })
                if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return text.Substring(prefix.Length).TrimStart();
            return text;
        }

        private static bool LooksLikeDialog(string[] rows)
        {
            // Dialogs can span most of the screen; checking only the bottom few rows misses
            // confirmation headers and numbered choices above explanatory text.
            for (int i = 0; i < rows.Length; ++i)
            {
                // Native console rows are padded to the viewport width. Remove
                // padding before regex matching: several optional whitespace
                // groups otherwise backtrack across hundreds of blank cells.
                string text = rows[i].Trim().ToLowerInvariant();
                if (text.Length == 0) continue;
                foreach (string phrase in DialogPhrases) if (text.Contains(phrase)) return true;
                if (NumberedDecision.IsMatch(text)) return true;
            }
            return false;
        }

        private static bool HasActiveChoiceSurface(ConsoleScreenSnapshot screen, string title)
        {
            string[] rows = new string[screen.Rows.Length];
            for (int y = 0; y < rows.Length; ++y) rows[y] = CellText(screen, y, 0, screen.Rows[y].Length);
            return HasActiveChoiceSurface(rows, FindPrompt(screen, rows, title));
        }

        private static bool HasActiveChoiceSurface(string[] rows, PromptSurface prompt)
        {
            // 提交阶段已凭完整草稿确认的输入框也作为边界，避免缩短页脚后重扫历史菜单。
            int last = rows.Length - 1;
            while (last >= 0 && String.IsNullOrWhiteSpace(rows[last])) --last;
            int start = Math.Max(0, last - 14);
            // 新的普通输入框出现后，它上方的编号回答/选择记录只是历史。
            // 当前提示符自身为编号选项时仍按真实选择 surface 检查。
            if (prompt != null && !NumberedDecision.IsMatch(rows[prompt.Row].Trim())) start = Math.Max(start, prompt.Bottom);
            int choices = 0;
            bool selectionHint = false;
            bool selectedChoice = false;
            for (int y = start; y <= last; ++y)
            {
                string line = rows[y].Trim().ToLowerInvariant();
                if (NumberedDecision.IsMatch(line))
                {
                    ++choices;
                    if (line.StartsWith("❯", StringComparison.Ordinal) || line.StartsWith(">", StringComparison.Ordinal)) selectedChoice = true;
                }
                if (line.Contains("enter to select") || line.Contains("enter to confirm") || line.Contains("回车确认") || line.Contains("按回车选择")) selectionHint = true;
            }
            return choices >= 2 && (selectionHint || selectedChoice);
        }

        private static bool LooksBusy(string[] rows, bool choiceSurface = false)
        {
            int last = rows.Length - 1;
            while (last >= 0 && String.IsNullOrWhiteSpace(rows[last])) --last;
            int start = Math.Max(0, last - 16);
            // 只有出现明确的中断提示才算忙碌；光秃动名词单独出现不足以判定，
            // 避免把这些词当正文显示的空闲画面误判为“正在工作”。
            for (int i = start; i <= last; ++i)
            {
                string text = rows[i].ToLowerInvariant();
                foreach (string hint in BusyInterruptHints)
                    if (text.Contains(hint) && !(choiceSurface && hint == "esc to cancel")) return true;
            }
            return false;
        }

        private static PromptSurface FindPrompt(ConsoleScreenSnapshot screen, string[] textRows, string title)
        {
            // Fullscreen renderers may leave the native cursor on an unrelated
            // row. A unique reverse-video caret on a complete tail-anchored
            // editor is stronger evidence than that stale native coordinate.
            int first = Math.Max(0, Math.Min(screen.CursorRow - 32, screen.Rows.Length - 128));
            int last = screen.Rows.Length - 1;
            for (int y = last; y >= first; --y)
            {
                PromptSurface prompt = ParsePromptLine(screen, y);
                if (prompt == null) continue;
                int top = y - 1;
                bool plainTopRule = top >= 0 && IsRule(textRows[top]);
                bool captionedTop = top >= 0 && !plainTopRule && textRows[top].TrimStart().StartsWith("─────", StringComparison.Ordinal);
                bool topRule = plainTopRule || (captionedTop && IsCaptionedTopRule(textRows[top], title));
                bool nativeCursorBeforePrompt = screen.CursorRow != y && !prompt.Boxed && topRule &&
                    ClassifyTitle(title) == 1 && HasPromptCaret(screen, prompt);
                if (y > screen.CursorRow && !nativeCursorBeforePrompt) continue;
                int bottom = -1;
                if (topRule)
                {
                    for (int b = y + 1; b < screen.Rows.Length && b <= y + 32; ++b)
                        if (IsRule(textRows[b])) { bottom = b; break; }
                }
                if (bottom >= 0 && (screen.CursorRow < bottom || nativeCursorBeforePrompt) && IsTailSurface(textRows, bottom, !prompt.Boxed))
                {
                    prompt.Top = top;
                    prompt.Bottom = bottom;
                    prompt.NativeCursorBeforePrompt = nativeCursorBeforePrompt;
                    return prompt;
                }
                // Some older Claude builds omit borders, but still show their own footer.
                // A bare '>' without either a box or Claude footer is deliberately ambiguous.
                // Do not reinterpret an unverified/missing titled border as a
                // borderless legacy prompt. Its caption must match this title.
                if (!prompt.Boxed && !captionedTop)
                {
                    int footer = FindFooter(textRows, y + 1, Math.Min(screen.Rows.Length - 1, y + 8), topRule);
                    if (footer >= 0 && (screen.CursorRow < footer || nativeCursorBeforePrompt) && IsTailSurface(textRows, footer, false))
                    {
                        prompt.Top = y - 1;
                        prompt.Bottom = footer;
                        prompt.NativeCursorBeforePrompt = nativeCursorBeforePrompt;
                        return prompt;
                    }
                }
            }
            return null;
        }

        private static PromptSurface ParsePromptLine(ConsoleScreenSnapshot screen, int y)
        {
            string row = screen.Rows[y];
            int position = 0;
            while (position < row.Length && row[position] == ' ') ++position;
            if (position >= row.Length) return null;
            bool boxed = IsVertical(row[position]);
            int wall = boxed ? position : -1;
            if (boxed)
            {
                ++position;
                if (position < row.Length && row[position] == ' ') ++position;
                // Continuation indentation is not a new input prompt.
            }
            else if (position > 1) return null;
            if (position >= row.Length || (row[position] != '>' && row[position] != '❯')) return null;
            ++position;
            if (HasAttributes(screen, y) && position < row.Length && (screen.Attributes[y][position] & TrailingCell) != 0) ++position;
            // Fullscreen Claude uses one NBSP after '>'; do not normalize any
            // whitespace in the draft itself or skip additional separator cells.
            if (position < row.Length && (row[position] == ' ' || row[position] == '\u00A0')) ++position;
            else if (position < row.Length) return null;

            int end = row.Length;
            int rightWall = -1;
            if (boxed)
            {
                int last = row.Length - 1;
                while (last >= position && row[last] == ' ') --last;
                if (last < position || !IsVertical(row[last])) return null;
                rightWall = last;
                end = last;
            }
            return new PromptSurface { Row = y, Start = position, End = end, Boxed = boxed, LeftWall = wall, RightWall = rightWall };
        }

        private static bool IsVertical(char c) { return c == '│' || c == '┃' || c == '║' || c == '|'; }

        private static bool IsCaptionedTopRule(string line, string title)
        {
            if (ClassifyTitle(title) != 1) return false;
            string caption = StripElevationPrefix(title).Substring(1).Trim();
            if (caption.Length == 0) return false;
            string text = line.Trim();
            int leading = 0;
            while (leading < text.Length && text[leading] == '─') ++leading;
            if (leading < 5) return false;
            int end = text.Length - 1;
            while (end >= leading && text[end] == '─') --end;
            if (end < leading || end == text.Length - 1) return false;
            return String.Equals(text.Substring(leading, end - leading + 1), " " + caption + " ", StringComparison.Ordinal);
        }

        private static bool IsRule(string line)
        {
            string text = line.Trim();
            if (text.Length < 5) return false;
            int horizontal = 0;
            for (int i = 0; i < text.Length; ++i)
            {
                char c = text[i];
                if ("─━═╌╍┄┅┈┉-—_".IndexOf(c) >= 0) { ++horizontal; continue; }
                if (c == ' ') continue;
                if ((i == 0 || i == text.Length - 1) && "╭╮╰╯┌┐└┘┏┓┗┛╔╗╚╝+".IndexOf(c) >= 0) continue;
                return false;
            }
            return horizontal >= 5;
        }

        private static bool IsTailSurface(string[] rows, int bottom, bool requireFooter)
        {
            int last = rows.Length - 1;
            while (last > bottom && String.IsNullOrWhiteSpace(rows[last])) --last;
            if (last - bottom > 6) return false;
            bool footer = FindFooter(rows, bottom + 1, last) >= 0;
            return requireFooter ? footer : last == bottom || footer || IsFooter(rows[bottom]);
        }

        private static int FindFooter(string[] rows, int start, int end, bool allowFullscreenVim = true)
        {
            for (int y = Math.Max(0, start); y <= end && y < rows.Length; ++y) if (IsFooter(rows[y], allowFullscreenVim)) return y;
            return -1;
        }

        private static bool IsFooter(string line, bool allowFullscreenVim = true)
        {
            string text = line.Trim().ToLowerInvariant();
            return text.Contains("? for shortcuts") || text.Contains("shift+tab to cycle") || text.Contains("shift-tab to cycle") ||
                text.Contains("shift+tab to auto-accept") || text.Contains("ctrl+t to show tasks") ||
                text.Contains("? 查看快捷键") || text.Contains("? 显示快捷键") ||
                (allowFullscreenVim && (FullscreenVimFooter.IsMatch(text) || IsFullscreenPermissionFooter(TrimLeadingFooterDecoration(text))));
        }

        private static bool IsFullscreenPermissionFooter(string text)
        {
            // PR 提示、后台 shell 数量和管理入口是可选状态段，不代表当前任务忙碌。
            // 保留权限前缀和 agents 锚点，只接受有界的已知段，避免把正文或残缺页脚当输入区。
            if (text.Length > 256) return false;
            string[] parts = text.Split('·');
            if (parts.Length < 2 || parts.Length > 5) return false;
            for (int i = 0; i < parts.Length; ++i) parts[i] = parts[i].Trim();
            if (!FullscreenPermissionHeader.IsMatch(parts[0])) return false;
            int anchor = parts.Length - 1;
            if (parts[anchor].StartsWith("↓", StringComparison.Ordinal) && parts[anchor].Substring(1).TrimStart() == "to manage") --anchor;
            if (anchor < 1 || !parts[anchor].StartsWith("←", StringComparison.Ordinal) || parts[anchor].Substring(1).TrimStart() != "for agents") return false;
            bool prStatus = false, shellStatus = false;
            for (int i = 1; i < anchor; ++i)
            {
                if (!prStatus && parts[i] == "install gh for pr status") prStatus = true;
                else if (!shellStatus && FullscreenShellStatus.IsMatch(parts[i])) shellStatus = true;
                else return false;
            }
            return true;
        }

        private static bool HasEditorMode(string[] rows, int bottom, Regex marker)
        {
            // Only the identified prompt's status/footer region describes its
            // editor mode. A quoted Vim marker in older transcript text does not.
            for (int y = Math.Max(0, bottom); y < rows.Length && y <= bottom + 6; ++y)
            {
                string text = rows[y].TrimStart();
                if (marker.IsMatch(text)) return true;
                string undecorated = TrimLeadingFooterDecoration(text);
                if (!String.Equals(text, undecorated, StringComparison.Ordinal) && marker.IsMatch(undecorated)) return true;
            }
            return false;
        }

        private static string TrimLeadingFooterDecoration(string text)
        {
            int start = 0;
            while (start < text.Length)
            {
                char c = text[start];
                if (c != ' ' && c != '\u2500' && c != '\u2501' && c != '\u2550' &&
                    c != '\u254C' && c != '\u254D' && c != '\u2504' && c != '\u2505' &&
                    c != '\u2508' && c != '\u2509' && c != '\u2014' && c != '_') break;
                ++start;
            }
            return start == 0 ? text : text.Substring(start);
        }

        private static bool HasAttributes(ConsoleScreenSnapshot screen, int row)
        {
            return screen.Attributes != null && row < screen.Attributes.Length && screen.Attributes[row] != null &&
                screen.Attributes[row].Length == screen.Rows[row].Length;
        }

        private static bool HasPromptCaret(ConsoleScreenSnapshot screen, PromptSurface prompt)
        {
            if (!HasAttributes(screen, prompt.Row) || prompt.Start < 0 || prompt.Start >= screen.Attributes[prompt.Row].Length)
                return false;
            int caretCount = 0;
            for (int x = prompt.Start; x < prompt.End && x < screen.Attributes[prompt.Row].Length; ++x)
            {
                if ((screen.Attributes[prompt.Row][x] & ReverseVideo) == 0) continue;
                ++caretCount;
                if (x != prompt.Start) return false;
            }
            return caretCount == 1;
        }

        private static string CellText(ConsoleScreenSnapshot screen, int row, int start, int end)
        {
            StringBuilder text = new StringBuilder();
            bool attributes = HasAttributes(screen, row);
            string line = screen.Rows[row];
            for (int x = Math.Max(0, start); x < Math.Min(end, line.Length); ++x)
            {
                if (attributes && (screen.Attributes[row][x] & TrailingCell) != 0) continue;
                text.Append(line[x]);
            }
            return text.ToString();
        }

        private static bool IsProvenPlaceholder(ConsoleScreenSnapshot screen, PromptSurface prompt, string content)
        {
            if ((screen.CursorColumn != prompt.Start && !prompt.NativeCursorBeforePrompt) || !HasAttributes(screen, prompt.Row) || (screen.DefaultAttributes & 15) == 8) return false;
            // Known Claude hint grammar, plus independent rendering and caret evidence.
            // Plain text matching alone is insufficient: it might be the user's draft.
            bool grammar = (content.StartsWith("Try \"", StringComparison.Ordinal) && content.EndsWith("\"", StringComparison.Ordinal)) ||
                (content.StartsWith("Try '", StringComparison.Ordinal) && content.EndsWith("'", StringComparison.Ordinal)) ||
                (content.StartsWith("Try “", StringComparison.Ordinal) && content.EndsWith("”", StringComparison.Ordinal));
            if (!grammar || content.Length < 7 || content.Length > 240) return false;
            int background = screen.DefaultAttributes & 0xF0;
            string row = screen.Rows[prompt.Row];
            for (int x = prompt.Start; x < prompt.End; ++x)
            {
                if (row[x] == ' ' || (screen.Attributes[prompt.Row][x] & TrailingCell) != 0) continue;
                int attributes = screen.Attributes[prompt.Row][x];
                if ((attributes & 15) != 8 || (attributes & 0xF0) != background) return false;
            }
            return true;
        }

        private static HelperResponse Failure(string code, string detail, int nativeError)
        {
            return new HelperResponse { ReasonCode = code, Detail = detail, NativeError = nativeError, InputText = String.Empty, Title = String.Empty };
        }

        private static HelperResponse AttachedFailure(string code, string detail, int nativeError)
        {
            HelperResponse response = Failure(code, detail, nativeError);
            response.Attached = true;
            return response;
        }

        private static HelperResponse Canceled() { return Failure("canceled", "已暂停，本轮已取消。", 0); }

        private static HelperResponse WithReason(HelperResponse response, string code, string detail)
        {
            response.ReasonCode = code;
            response.Detail = detail;
            return response;
        }

        private static Native.INPUT_RECORD MakeKey(bool down, ushort key, char character)
        {
            Native.INPUT_RECORD record = new Native.INPUT_RECORD();
            record.EventType = 1;
            record.KeyEvent.KeyDown = down ? 1 : 0;
            record.KeyEvent.RepeatCount = 1;
            record.KeyEvent.VirtualKeyCode = key;
            record.KeyEvent.UnicodeChar = character;
            return record;
        }

        private static Native.INPUT_RECORD MakeControlKey(bool down, ushort key, char character)
        {
            Native.INPUT_RECORD record = MakeKey(down, key, character);
            record.KeyEvent.ControlKeyState = 0x0008; // LEFT_CTRL_PRESSED
            return record;
        }

        public static bool HasExpectedNativeLayout()
        {
            return Marshal.SizeOf(typeof(Native.KEY_EVENT_RECORD)) == 16 && Marshal.SizeOf(typeof(Native.INPUT_RECORD)) == 20 &&
                Marshal.OffsetOf(typeof(Native.INPUT_RECORD), "KeyEvent").ToInt32() == 4 && Marshal.SizeOf(typeof(Native.CHAR_INFO)) == 4 &&
                Marshal.SizeOf(typeof(Native.CONSOLE_SCREEN_BUFFER_INFO)) == 22;
        }

        private static class Native
        {
            internal const uint GenericRead = 0x80000000;
            internal const uint GenericWrite = 0x40000000;

            [StructLayout(LayoutKind.Sequential)]
            internal struct COORD { public short X; public short Y; }

            [StructLayout(LayoutKind.Sequential)]
            internal struct SMALL_RECT { public short Left; public short Top; public short Right; public short Bottom; }

            [StructLayout(LayoutKind.Sequential)]
            internal struct CONSOLE_SCREEN_BUFFER_INFO
            {
                public COORD Size;
                public COORD CursorPosition;
                public ushort Attributes;
                public SMALL_RECT Window;
                public COORD MaximumWindowSize;
            }

            [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode, Size = 4)]
            internal struct CHAR_INFO
            {
                [FieldOffset(0)] public char UnicodeChar;
                [FieldOffset(2)] public ushort Attributes;
            }

            [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode, Size = 16)]
            internal struct KEY_EVENT_RECORD
            {
                [FieldOffset(0)] public int KeyDown;
                [FieldOffset(4)] public ushort RepeatCount;
                [FieldOffset(6)] public ushort VirtualKeyCode;
                [FieldOffset(8)] public ushort VirtualScanCode;
                [FieldOffset(10)] public char UnicodeChar;
                [FieldOffset(12)] public uint ControlKeyState;
            }

            [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode, Size = 20)]
            internal struct INPUT_RECORD
            {
                [FieldOffset(0)] public ushort EventType;
                [FieldOffset(4)] public KEY_EVENT_RECORD KeyEvent;
            }

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool FreeConsole();

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool AttachConsole(uint processId);

            [DllImport("kernel32.dll")]
            internal static extern IntPtr GetConsoleWindow();

            [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
            internal static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool GetConsoleScreenBufferInfo(SafeFileHandle output, out CONSOLE_SCREEN_BUFFER_INFO info);

            [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool ReadConsoleOutputW(SafeFileHandle output, [Out] CHAR_INFO[] cells, COORD size, COORD origin, ref SMALL_RECT region);

            [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
            internal static extern uint GetConsoleTitleW([Out] StringBuilder title, uint length);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern uint GetConsoleProcessList([Out] uint[] processes, uint count);

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool GetNumberOfConsoleInputEvents(SafeFileHandle input, out uint count);

            [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool WriteConsoleInputW(SafeFileHandle input, [In] INPUT_RECORD[] records, uint count, out uint written);
        }
    }
}
