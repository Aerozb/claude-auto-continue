using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace AutoContinueApp
{
    /// <summary>
    /// A single background worker owns all probes. Pausing signals the child before
    /// invalidating its generation; resuming never starts a second worker.
    /// </summary>
    public sealed class ContinueEngine : IDisposable
    {
        private const int HelperTimeoutMilliseconds = 15000;
        private readonly object _gate = new object();
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly List<RunContext> _retired = new List<RunContext>();
        private readonly string _executablePath;
        private readonly Thread _worker;
        private readonly Func<List<TargetProcess>> _targetFinder;
        private readonly Func<TargetProcess, bool> _targetValidator;
        private readonly Func<HelperRequest, EventWaitHandle, EngineHelperResult> _helperOverride;
        private RunContext _run;
        private Process _activeHelper;
        private EventWaitHandle _activeCancellation;
        private bool _disposed;
        private int _generation;
        private int _statisticsVersion;
        private int _bindingVersion;
        private int _selectedPid;
        private long _selectedStartTicks;
        private bool _selectionInitialized;
        private TargetProcess _boundTarget;
        private int _sendCount;
        private DateTime? _lastSendUtc;
        private long? _cooldownStamp;
        private long? _transcriptAtLastAction;
        private string _consoleSignature;
        private long _consoleStableStamp;
        private bool _waitingForConsoleActivity;
        private PendingInput _pendingInput;
        private string _lastStatusCode;
        private long _lastStatusLogStamp;
        private EngineSnapshot _snapshot = new EngineSnapshot { Status = "已暂停", TargetTitle = "" };
        private TranscriptMonitor _transcripts;

        public event Action<EngineSnapshot> Changed;
        public event Action<string> Log;

        public ContinueEngine(string executablePath)
            : this(executablePath, null, null, null)
        {
        }

        // Deterministic fixture seams: production always uses real process identities
        // and the out-of-process bridge. Test delegates never touch a user's console.
        internal ContinueEngine(string executablePath, Func<List<TargetProcess>> targetFinder,
            Func<TargetProcess, bool> targetValidator,
            Func<HelperRequest, EventWaitHandle, EngineHelperResult> helperOverride)
        {
            if (String.IsNullOrWhiteSpace(executablePath)) throw new ArgumentException("请提供程序路径。", "executablePath");
            _executablePath = Path.GetFullPath(executablePath);
            _targetFinder = targetFinder ?? GetTargets;
            _targetValidator = targetValidator ?? IsCurrentTarget;
            _helperOverride = helperOverride;
            _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "AutoContinue monitor" };
            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            _worker.Start();
        }

        public bool IsRunning
        {
            get { lock (_gate) return !_disposed && _run != null; }
        }

        public EngineSnapshot Snapshot
        {
            get { lock (_gate) return CopySnapshot(_snapshot); }
        }

        internal TargetProcess BoundTarget
        {
            get
            {
                lock (_gate) return _boundTarget == null ? null : new TargetProcess
                    { Id = _boundTarget.Id, StartTimeUtcTicks = _boundTarget.StartTimeUtcTicks, Title = _boundTarget.Title };
            }
        }

        public void Start(AppSettings options)
        {
            if (options == null) throw new ArgumentNullException("options");
            AppSettings settings = options.Clone();
            // 强制模式观察目标自己的输出，不被别的会话 JSONL 活动拖住。
            settings.UseConsoleActivity = settings.UseConsoleActivity || settings.ForceReplaceInput;
            string error = settings.Validate();
            if (error != null) throw new ArgumentException(error, "options");
            RunContext next;
            bool alreadyAtLimit;
            lock (_gate)
            {
                ThrowIfDisposed();
                if (_run != null) return;
                if (!_selectionInitialized || _selectedPid != settings.PinnedPid ||
                    _selectedStartTicks != settings.PinnedStartTimeUtcTicks)
                {
                    bool sameBoundIdentity = _boundTarget != null && _boundTarget.Id == settings.PinnedPid &&
                        _boundTarget.StartTimeUtcTicks == settings.PinnedStartTimeUtcTicks;
                    _selectedPid = settings.PinnedPid;
                    _selectedStartTicks = settings.PinnedStartTimeUtcTicks;
                    _selectionInitialized = true;
                    if (!sameBoundIdentity)
                    {
                        _boundTarget = null;
                        _transcriptAtLastAction = null;
                        _consoleSignature = null;
                        _waitingForConsoleActivity = false;
                        _pendingInput = null;
                        _bindingVersion++;
                        _snapshot.TargetTitleKnown = false;
                    }
                }
                alreadyAtLimit = settings.MaxSends > 0 && _sendCount >= settings.MaxSends;
                if (_pendingInput != null && !String.Equals(_pendingInput.Message, settings.Message, StringComparison.Ordinal))
                    _pendingInput = null;
                if (alreadyAtLimit)
                {
                    _snapshot.Status = "已达到次数上限，请先重置计数或调整上限";
                    _snapshot.NextCheckSeconds = 0;
                    next = null;
                }
                else
                {
                    next = new RunContext(++_generation, _statisticsVersion, _bindingVersion, settings);
                    _run = next;
                    _snapshot.Running = true;
                    _snapshot.Status = settings.StartupDelaySeconds > 0 ? "启动等待中" : "正在检查";
                    _snapshot.TargetPid = _boundTarget == null ? 0 : _boundTarget.Id;
                    _snapshot.TargetTitle = _boundTarget == null ? "" : _boundTarget.Title;
                    _snapshot.QuietSeconds = null;
                    _snapshot.NextCheckSeconds = 0;
                    _lastStatusCode = null;
                }
            }
            RaiseChanged();
            if (alreadyAtLimit)
            {
                WriteLog("已达到次数上限；计数和冷却记录已保留。");
                return;
            }
            WriteLog(settings.DryRun ? "已启动预览模式：只检测并记录模拟次数，不发送按键。" : "已启动自动继续；暂停后保留计数、冷却和目标会话。");
            if (settings.UseConsoleActivity)
                WriteLog("独立观察当前控制台输出；每个会话单独等待静默、响应和冷却，不共用日志活动。");
            else if (settings.IgnoreTranscript)
                WriteLog("已关闭会话日志检测：仅依据控制台状态和冷却间隔；可能重复发送。");
            if (settings.StartupDelaySeconds > 0)
                WriteLog("启动等待 " + settings.StartupDelaySeconds + " 秒；立即检查也遵守此等待。");
            SignalWake();
        }

        public void Pause()
        {
            bool changed;
            lock (_gate)
            {
                if (_disposed) return;
                changed = StopLocked("已暂停");
            }
            if (changed)
            {
                SignalWake();
                RaiseChanged();
                WriteLog("已暂停；待执行操作已取消，计数和冷却记录保留。");
            }
        }

        public void ResetStatistics()
        {
            lock (_gate)
            {
                ThrowIfDisposed();
                if (_run != null) throw new InvalidOperationException("请先暂停，再重置计数并重新识别会话。");
                _statisticsVersion++;
                _bindingVersion++;
                _sendCount = 0;
                _lastSendUtc = null;
                _cooldownStamp = null;
                _transcriptAtLastAction = null;
                _consoleSignature = null;
                _waitingForConsoleActivity = false;
                _pendingInput = null;
                _boundTarget = null;
                _snapshot = new EngineSnapshot { Status = "已重置，等待启动并重新识别", TargetTitle = "" };
                _lastStatusCode = null;
            }
            RaiseChanged();
            WriteLog("计数、冷却和目标绑定已重置；下次启动将重新识别。");
        }

        public void CheckNow()
        {
            lock (_gate)
            {
                if (_disposed || _run == null || _run.Checking) return;
                _run.NextCheckStamp = NowStamp();
                _snapshot.NextCheckSeconds = 0;
            }
            SignalWake();
        }

        public static List<TargetProcess> GetTargets()
        {
            var targets = new List<TargetProcess>();
            Process[] processes = Process.GetProcessesByName("claude");
            foreach (Process process in processes)
            {
                using (process)
                {
                    int pid;
                    try { pid = process.Id; }
                    catch (InvalidOperationException) { continue; }
                    try { if (process.HasExited) continue; } catch { }
                    // Include inaccessible identities in the count. Omitting them
                    // would turn an ambiguous auto-selection into a false unique one.
                    long start = 0;
                    string title = "";
                    try { start = process.StartTime.ToUniversalTime().Ticks; } catch { }
                    try { title = CleanTitle(process.MainWindowTitle); } catch { }
                    targets.Add(new TargetProcess { Id = pid, StartTimeUtcTicks = start, Title = title });
                }
            }
            targets.Sort(delegate(TargetProcess a, TargetProcess b) { return a.Id.CompareTo(b.Id); });
            return targets;
        }

        internal static bool IsCurrentTarget(TargetProcess target)
        {
            if (target == null || target.Id <= 0 || target.StartTimeUtcTicks <= 0) return false;
            try
            {
                using (Process process = Process.GetProcessById(target.Id))
                {
                    return !process.HasExited && String.Equals(process.ProcessName, "claude", StringComparison.OrdinalIgnoreCase) &&
                        process.StartTime.ToUniversalTime().Ticks == target.StartTimeUtcTicks;
                }
            }
            catch { return false; }
        }

        private void WorkerLoop()
        {
            try
            {
                while (true)
                {
                    DrainRetired();
                    RunContext context;
                    long until;
                    lock (_gate)
                    {
                        if (_disposed) break;
                        context = _run;
                        until = context == null ? 0 : context.NextCheckStamp - NowStamp();
                    }
                    if (context == null)
                    {
                        DisposeTranscriptMonitor();
                        _wake.WaitOne();
                        continue;
                    }
                    if (until > 0)
                    {
                        UpdateCountdown(context, (int)Math.Ceiling(until / (double)Stopwatch.Frequency));
                        _wake.WaitOne((int)Math.Max(1, Math.Min(1000, until * 1000.0 / Stopwatch.Frequency)));
                        continue;
                    }
                    bool check;
                    lock (_gate)
                    {
                        check = IsCurrentLocked(context);
                        if (check) { context.Checking = true; _snapshot.NextCheckSeconds = 0; }
                    }
                    if (!check)
                    {
                        // A signaled active event (for example after a timeout) is
                        // terminal for this generation, never a zero-delay retry.
                        AutoPause(context, "本轮操作已取消，已自动暂停");
                        continue;
                    }
                    try { Evaluate(context); }
                    catch (Exception ex)
                    {
                        SetStatus(context, "check-error", "检查暂时中断（" + ex.GetType().Name + "），稍后重试", null);
                    }
                    finally
                    {
                        lock (_gate)
                        {
                            context.Checking = false;
                            if (IsCurrentLocked(context))
                            {
                                double delay = context.Options.CheckIntervalSeconds;
                                double startupRemaining = SecondsUntil(context.ReadyStamp);
                                if (startupRemaining > 0) delay = Math.Min(delay, startupRemaining);
                                context.NextCheckStamp = AddSeconds(NowStamp(), Math.Max(0.1, delay));
                            }
                        }
                    }
                }
            }
            finally
            {
                DisposeTranscriptMonitor();
                DrainRetired();
                AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
                _wake.Dispose();
            }
        }

        private void Evaluate(RunContext context)
        {
            if (!IsCurrent(context)) return;
            AppSettings options = context.Options;
            if (SecondsUntil(context.ReadyStamp) > 0)
            {
                SetStatus(context, "startup", "启动等待中（还需 " + (int)Math.Ceiling(SecondsUntil(context.ReadyStamp)) + " 秒）", null);
                return;
            }
            bool atLimit;
            lock (_gate)
            {
                if (!IsCurrentLocked(context)) return;
                atLimit = options.MaxSends > 0 && _sendCount >= options.MaxSends;
            }
            if (atLimit)
            {
                AutoPause(context, "已达到次数上限，已自动暂停");
                return;
            }
            TargetProcess target = ResolveTarget(context);
            if (target == null || !IsCurrent(context)) return;
            PendingInput pendingInput;
            lock (_gate) pendingInput = _pendingInput;
            if (pendingInput != null)
            {
                RecoverPendingInput(context, target, pendingInput);
                return;
            }
            TranscriptObservation observation = null;
            double? quiet = null;
            string expectedActivity = null;
            if (options.UseConsoleActivity)
            {
                DisposeTranscriptMonitor();
                if (!ObserveConsoleActivity(context, target, out expectedActivity, out quiet)) return;
            }
            else if (!options.IgnoreTranscript)
            {
                string fullPath;
                try { fullPath = Path.GetFullPath(Environment.ExpandEnvironmentVariables(options.TranscriptPath)); }
                catch
                {
                    SetStatus(context, "transcript-path", "日志路径格式有误，请暂停后重新选择", null);
                    return;
                }
                if (_transcripts == null || !String.Equals(_transcripts.PathName, fullPath, StringComparison.OrdinalIgnoreCase))
                {
                    DisposeTranscriptMonitor();
                    _transcripts = new TranscriptMonitor(fullPath);
                    if (!_transcripts.IsExactFile)
                        WriteLog("当前监控整个日志目录及其子目录；其他项目活动也会延迟发送。指定当前会话 JSONL 文件会更准确。");
                }
                observation = _transcripts.Observe(context.Cancel);
                if (!IsCurrent(context)) return;
                if (!observation.Available)
                {
                    SetStatus(context, observation.Code, observation.Status, null);
                    return;
                }
                quiet = observation.QuietSeconds;
                if (quiet.Value < options.IdleSeconds)
                {
                    SetStatus(context, "transcript-active", "会话仍有活动（静默 " + (int)quiet.Value + " / " + options.IdleSeconds + " 秒）", quiet);
                    return;
                }
                long? lastTranscript;
                lock (_gate) lastTranscript = _transcriptAtLastAction;
                if (lastTranscript.HasValue && observation.LatestWriteTicks <= lastTranscript.Value)
                {
                    SetStatus(context, "wait-new-activity", "已处理本次停顿，等待新的会话日志活动", quiet);
                    return;
                }
            }
            else DisposeTranscriptMonitor();

            double remaining;
            lock (_gate)
            {
                if (!IsCurrentLocked(context)) return;
                remaining = _cooldownStamp.HasValue ? options.CooldownSeconds - ElapsedSeconds(_cooldownStamp.Value) : 0;
            }
            if (remaining > 0)
            {
                SetStatus(context, "cooldown", "冷却中（还需 " + (int)Math.Ceiling(remaining) + " 秒）", quiet);
                return;
            }
            if (observation != null && !_transcripts.IsCurrentObservation(observation))
            {
                SetStatus(context, "transcript-active", "刚检测到新的日志活动，等待下一次检查", quiet);
                return;
            }
            if (!IsCurrent(context) || !_targetValidator(target))
            {
                if (IsCurrent(context)) AutoPause(context, "目标会话已结束或身份已变化，已自动暂停");
                return;
            }
            var request = new HelperRequest
            {
                Operation = options.DryRun ? "probe" : "send",
                TargetPid = target.Id,
                TargetStartTimeUtcTicks = target.StartTimeUtcTicks,
                Message = options.Message,
                RequireIdleTitle = options.RequireIdleTitle,
                RequireVimInsert = options.RequireVimInsert,
                ReplaceExistingInput = options.ReplaceExistingInput,
                ForceReplaceInput = options.ForceReplaceInput,
                ExpectedActivitySignature = expectedActivity,
                CancelEventName = context.CancelName
            };
            EngineHelperResult result = CallHelper(context, request);
            HandleHelperResult(context, request, result, observation, quiet);
        }

        private void HandleHelperResult(RunContext context, HelperRequest request, EngineHelperResult result,
            TranscriptObservation observation, double? quiet)
        {
            AppSettings options = context.Options;
            bool recovering = request.Operation == "recover";
            if (result == null) result = new EngineHelperResult { Started = true, FailureCode = "invalid-response" };
            HelperResponse response = result.Response;
            if (response != null)
            {
                lock (_gate)
                    if (Object.ReferenceEquals(_run, context)) UpdateTargetTitleLocked(response.Title);
                if (!KnownResponseCode(response.ReasonCode) ||
                    // 清空前后都可能执行 Esc+i；两段最多累计 8 个事件。
                    (response.ModeSwitchEvents < 0 || response.ModeSwitchEvents > 8 || response.ModeSwitchEvents % 2 != 0) ||
                    (response.ModeSwitchEvents > 0 && (!options.ForceReplaceInput || options.DryRun)) ||
                    (response.ReasonCode == "sent" && (options.DryRun || !response.Sent ||
                        (response.ClearedExistingInput && !options.ReplaceExistingInput && !options.ForceReplaceInput) ||
                        (recovering ? response.ClearedExistingInput || response.ModeSwitchEvents != 0 ||
                            (response.EventsWritten != 0 && response.EventsWritten != 2) ||
                            (response.EventsWritten == 0 && request.PendingInputStage != "enter") :
                            response.EventsWritten != (options.Message.Length + 1) * 2 + (response.ClearedExistingInput ? 2 : 0) + response.ModeSwitchEvents))) ||
                    ((response.ReasonCode == "retry-ready" || response.ReasonCode == "recovery-settled") &&
                        (!recovering || response.Sent || response.EventsWritten != 0 || response.ModeSwitchEvents != 0 || response.ClearedExistingInput)) ||
                    (response.Sent && response.ReasonCode != "sent") ||
                    (response.ReasonCode == "ready" && (!options.DryRun || !response.Attached || !response.Readable ||
                        response.EventsWritten != 0 || (!options.ForceReplaceInput &&
                        (!response.InputRecognized || response.DialogLike || (options.RequireIdleTitle && !response.IsIdle))))))
                {
                    result.ResponseReadIssue = "contract-mismatch";
                    result.FailureCode = "invalid-response";
                    response.ReasonCode = "invalid-response";
                }
            }
            bool simulated = options.DryRun && response != null && String.Equals(response.ReasonCode, "ready", StringComparison.Ordinal);
            bool sent = !options.DryRun && response != null && response.Sent && response.ReasonCode == "sent";
            if (sent || (simulated && IsCurrent(context)))
            {
                ClearPendingInput(context, false);
                if (sent && options.UseConsoleActivity && !String.IsNullOrWhiteSpace(response.ActivitySignature))
                {
                    lock (_gate)
                    {
                        // Clearing a multiline draft may reflow the viewport.
                        // Its confirmed post-clear surface is not a new reply.
                        if (context.BindingVersion == _bindingVersion)
                        {
                            _consoleSignature = response.ActivitySignature;
                            _consoleStableStamp = NowStamp();
                        }
                    }
                }
                bool recorded = RecordAction(context, observation, true);
                if (recorded)
                {
                    int count;
                    lock (_gate) count = _sendCount;
                    WriteLog((sent ? recovering ? "已核验并接续提交（模型回复待确认）" : "已分阶段提交文字和回车（模型回复待确认）" : "预览检测通过，已记录一次模拟（未发送）") + "；累计 " + count + " 次。");
                }
                // A validated receipt is authoritative even if process teardown
                // was slow. Keep its cooldown rather than pausing a healthy session.
                if (IsCurrent(context))
                {
                    if (options.MaxSends > 0 && Snapshot.SendCount >= options.MaxSends)
                        AutoPause(context, "已达到次数上限，已自动暂停");
                    else SetStatus(context, sent ? "sent" : "preview-ready", sent ? "已提交，等待模型回复" : "预览检测通过（未发送）", quiet);
                }
                return;
            }

            string reason = response == null ? (result.FailureCode ?? "invalid-response") : (response.ReasonCode ?? "invalid-response");
            if (recovering && (reason == "retry-ready" || reason == "recovery-settled"))
            {
                ClearPendingInput(context, true);
                SetStatus(context, reason, reason == "retry-ready" ? "已复核输入，重新等待静默后自动发送" : "已观察到会话继续活动，恢复监控（本次未计成功）", quiet);
                return;
            }
            if (result.FailureCode != null || reason == "invalid-response")
                WriteLog("助手回执诊断：operation=" + request.Operation + "; category=" + DiagnosticToken(result.ResponseReadIssue ?? result.FailureCode) +
                    "; exit=" + (result.ExitCode.HasValue ? result.ExitCode.Value.ToString() : "unknown") +
                    "; events=" + (response == null ? "unknown" : response.EventsWritten.ToString()) +
                    "; modeEvents=" + (response == null ? "unknown" : response.ModeSwitchEvents.ToString()) +
                    "; noInputAttempt=" + result.NoInputAttemptConfirmed + "。");
            // 新版 helper 在首次原生输入前持久记录标记；仅它已退出且
            // 启动证据完整、写入标记确实缺失时，才将丢回执视为零写并重试。
            if (result.NoInputAttemptConfirmed && (result.FailureCode != null || reason == "helper-error" || reason == "invalid-response") &&
                (response == null || (!response.Sent && response.EventsWritten == 0)))
            {
                lock (_gate) if (IsCurrentLocked(context)) context.ConsoleNeedsBaseline = true;
                if (IsCurrent(context)) SetStatus(context, "helper-no-input", "本次助手未写入按键，稍后自动重试", quiet);
                return;
            }
            bool partial = response != null && (response.EventsWritten > 0 || reason == "write-partial");
            bool uncertain = !options.DryRun && result.Started &&
                (response == null || partial || reason == "helper-error" || reason == "write-failed" || reason == "invalid-response");
            if (uncertain || (!options.DryRun && (reason == "input-submit-pending" || reason == "input-clear-pending" || reason == "input-mode-pending")))
            {
                QueueInputRecovery(context, request, response, observation, reason);
                return;
            }
            if (result.FailureCode == "timeout")
            {
                if (IsCurrent(context))
                    SetStatus(context, "helper-timeout", "本次控制台读取较慢，稍后自动重试", quiet);
                return;
            }
            if (!IsCurrent(context)) return;
            if (reason == "timeout" || reason == "invalid-response" || reason == "start-failed" ||
                     reason == "helper-error" || reason == "cancel-unavailable" || reason == "invalid-request" || reason == "write-failed")
            {
                SetStatus(context, "helper-" + reason, HelperStatus(reason) + "，保持运行并稍后自动重试", quiet);
            }
            else if (reason == "target-changed" || reason == "target-unavailable")
            {
                AutoPause(context, "目标会话已结束或身份已变化，已自动暂停");
            }
            else SetStatus(context, "helper-" + reason, HelperStatus(reason), quiet);
        }

        private void RecoverPendingInput(RunContext context, TargetProcess target, PendingInput pending)
        {
            double wait = SecondsUntil(pending.NextAttemptStamp);
            if (wait > 0)
            {
                SetStatus(context, "input-recovery-wait", "输入待核验，" + (int)Math.Ceiling(wait) + " 秒后自动接续（不重写已有完整文字）", null);
                return;
            }
            if (!IsCurrent(context) || !_targetValidator(target)) return;
            // 在调用前就设置下一次最早时间，启动失败或零事件回执也不会紧循环。
            pending.NextAttemptStamp = AddSeconds(NowStamp(), Math.Max(5, context.Options.CooldownSeconds));
            var request = new HelperRequest {
                Operation = "recover", TargetPid = target.Id, TargetStartTimeUtcTicks = target.StartTimeUtcTicks,
                Message = pending.Message, PendingInputStage = pending.Stage, ExpectedActivitySignature = pending.ActivitySignature,
                RequireIdleTitle = context.Options.RequireIdleTitle, ReplaceExistingInput = context.Options.ReplaceExistingInput,
                ForceReplaceInput = context.Options.ForceReplaceInput
            };
            HandleHelperResult(context, request, CallHelper(context, request), pending.Observation, null);
        }

        private void QueueInputRecovery(RunContext context, HelperRequest request, HelperResponse response,
            TranscriptObservation observation, string reason)
        {
            string stage = response == null ? null : response.InputStage;
            if (!KnownInputStage(stage))
            {
                stage = request.Operation == "recover" ? request.PendingInputStage : "unknown";
                if (request.Operation != "recover" && response != null)
                {
                    if (reason == "input-clear-pending" || reason == "input-mode-pending" ||
                        (reason == "write-failed" && response.EventsWritten == 0)) stage = "prepare";
                    else if (reason == "input-submit-pending")
                    {
                        int preparedEvents = (response.ClearedExistingInput ? 2 : 0) + response.ModeSwitchEvents;
                        stage = response.EventsWritten >= request.Message.Length * 2 + preparedEvents + 2 ? "enter" :
                            response.EventsWritten >= request.Message.Length * 2 + preparedEvents ? "text" : "partial-text";
                    }
                }
            }
            bool active;
            lock (_gate)
            {
                if (_disposed || context.StatisticsVersion != _statisticsVersion || context.BindingVersion != _bindingVersion) return;
                if (_run != null && !String.Equals(_run.Options.Message, request.Message, StringComparison.Ordinal)) return;
                _pendingInput = new PendingInput { Message = request.Message, Stage = stage,
                    ActivitySignature = response != null && ValidActivitySignature(response.ActivitySignature) ? response.ActivitySignature :
                        ValidActivitySignature(request.ExpectedActivitySignature) ? request.ExpectedActivitySignature : null,
                    Observation = observation, NextAttemptStamp = AddSeconds(NowStamp(), Math.Max(5, context.Options.CooldownSeconds)) };
                _cooldownStamp = NowStamp();
                active = _run != null;
                _snapshot.Status = active ? "输入提交待核验，保持运行并自动接续" : "已暂停；上次输入待核验，启动后自动接续";
            }
            RaiseChanged();
            WriteLog((active ? "输入提交待核验，保持运行并自动接续" : "已手动暂停，保留上次输入供恢复时核验") +
                "；阶段=" + stage + "；本轮事件=" + (response == null ? "unknown" : response.EventsWritten.ToString()) + "。");
        }

        private void ClearPendingInput(RunContext context, bool resetObservation)
        {
            lock (_gate)
            {
                if (context.StatisticsVersion != _statisticsVersion || context.BindingVersion != _bindingVersion) return;
                _pendingInput = null;
                if (!resetObservation) return;
                _waitingForConsoleActivity = false;
                _consoleSignature = null;
                _transcriptAtLastAction = null;
                _cooldownStamp = NowStamp();
                if (_run != null) _run.ConsoleNeedsBaseline = true;
            }
        }

        private static bool KnownInputStage(string stage)
        {
            return stage == "prepare" || stage == "partial-text" || stage == "text" || stage == "enter" || stage == "unknown";
        }

        private static bool ValidActivitySignature(string signature)
        {
            if (signature == null || signature.Length != 64) return false;
            foreach (char character in signature)
                if (!((character >= '0' && character <= '9') || (character >= 'a' && character <= 'f'))) return false;
            return true;
        }

        private bool ObserveConsoleActivity(RunContext context, TargetProcess target, out string signature, out double? quiet)
        {
            signature = null;
            quiet = null;
            var request = new HelperRequest
            {
                Operation = "probe", TargetPid = target.Id, TargetStartTimeUtcTicks = target.StartTimeUtcTicks,
                Message = context.Options.Message, RequireIdleTitle = context.Options.RequireIdleTitle,
                RequireVimInsert = false, ReplaceExistingInput = context.Options.ReplaceExistingInput,
                ForceReplaceInput = context.Options.ForceReplaceInput
            };
            EngineHelperResult result = CallHelper(context, request);
            if (!IsCurrent(context)) return false;
            HelperResponse response = result == null ? null : result.Response;
            if (response == null)
            {
                lock (_gate) if (IsCurrentLocked(context))
                {
                    _consoleStableStamp = NowStamp();
                    context.ConsoleNeedsBaseline = true;
                }
                SetStatus(context, "console-probe-wait", "本次控制台读取较慢，稍后自动重试", null);
                return false;
            }
            if (response.Sent || response.EventsWritten != 0 || response.ModeSwitchEvents != 0 || response.ClearedExistingInput || !KnownResponseCode(response.ReasonCode))
            {
                lock (_gate) if (IsCurrentLocked(context)) context.ConsoleNeedsBaseline = true;
                SetStatus(context, "console-probe-invalid", "控制台检测回执待核验，保持运行并稍后重读", null);
                return false;
            }
            if (response.ReasonCode == "target-changed" || response.ReasonCode == "target-unavailable")
            {
                AutoPause(context, "目标会话已结束或身份已变化，已自动暂停");
                return false;
            }
            bool busy = response.ReasonCode == "title-busy" || response.ReasonCode == "busy-screen";
            lock (_gate)
            {
                if (!IsCurrentLocked(context)) return false;
                UpdateTargetTitleLocked(response.Title);
                // 读取中断或忙碌后的第一帧重新起算静默；保留旧签名用于响应去重。
                if (context.ConsoleNeedsBaseline) _consoleStableStamp = NowStamp();
                context.ConsoleNeedsBaseline = busy || response.ReasonCode != "ready" ||
                    !response.Attached || !response.Readable || String.IsNullOrWhiteSpace(response.ActivitySignature);
                if (!String.IsNullOrWhiteSpace(response.ActivitySignature) &&
                    !String.Equals(response.ActivitySignature, _consoleSignature, StringComparison.Ordinal))
                {
                    if (_consoleSignature != null) _waitingForConsoleActivity = false;
                    _consoleSignature = response.ActivitySignature;
                    _consoleStableStamp = NowStamp();
                }
                if (busy)
                {
                    _waitingForConsoleActivity = false;
                    _consoleStableStamp = NowStamp();
                }
                else if (response.ReasonCode != "ready" || String.IsNullOrWhiteSpace(response.ActivitySignature))
                    _consoleStableStamp = NowStamp();
                signature = _consoleSignature;
                quiet = _consoleSignature == null ? (double?)null : ElapsedSeconds(_consoleStableStamp);
            }
            if (response.ReasonCode != "ready")
            {
                SetStatus(context, "helper-" + response.ReasonCode, HelperStatus(response.ReasonCode), quiet);
                return false;
            }
            if (!response.Attached || !response.Readable || String.IsNullOrWhiteSpace(response.ActivitySignature) ||
                (!context.Options.ForceReplaceInput && (!response.InputRecognized || response.DialogLike ||
                (context.Options.RequireIdleTitle && !response.IsIdle))))
            {
                SetStatus(context, "console-activity-unavailable", "正在确认此会话的输出活动，稍后重试", quiet);
                return false;
            }
            bool waiting;
            lock (_gate) waiting = _waitingForConsoleActivity;
            if (waiting)
            {
                SetStatus(context, "console-wait-response", "已处理本次停顿，等待此会话产生新的响应", quiet);
                return false;
            }
            if (!quiet.HasValue || quiet.Value < context.Options.IdleSeconds)
            {
                SetStatus(context, "console-active", "此会话输出静默 " + (int)(quiet ?? 0) + " / " + context.Options.IdleSeconds + " 秒", quiet);
                return false;
            }
            return true;
        }

        private TargetProcess ResolveTarget(RunContext context)
        {
            TargetProcess target;
            lock (_gate)
            {
                if (!IsCurrentLocked(context)) return null;
                target = _boundTarget;
            }
            if (target != null)
            {
                if (_targetValidator(target)) return target;
                AutoPause(context, "已绑定会话已结束，已暂停；请重置计数 / 重新识别");
                return null;
            }
            if (context.Options.PinnedPid > 0)
            {
                target = new TargetProcess
                {
                    Id = context.Options.PinnedPid,
                    StartTimeUtcTicks = context.Options.PinnedStartTimeUtcTicks,
                    Title = ""
                };
                if (!_targetValidator(target))
                {
                    AutoPause(context, "所选会话已结束或重启，请重新选择目标");
                    return null;
                }
            }
            else
            {
                List<TargetProcess> candidates = _targetFinder();
                if (!IsCurrent(context)) return null;
                if (candidates == null || candidates.Count == 0)
                {
                    SetStatus(context, "no-target", "等待 Claude Code 启动", null);
                    return null;
                }
                if (candidates.Count != 1)
                {
                    SetStatus(context, "multiple-targets", "发现 " + candidates.Count + " 个 Claude 会话，请暂停后选择目标", null);
                    return null;
                }
                target = candidates[0];
                if (target == null || target.StartTimeUtcTicks <= 0 || !_targetValidator(target))
                {
                    SetStatus(context, "target-identity", "目标身份暂未确认，等待下次检查", null);
                    return null;
                }
            }
            lock (_gate)
            {
                if (!IsCurrentLocked(context)) return null;
                _boundTarget = target;
                _snapshot.TargetPid = target.Id;
                _snapshot.TargetTitle = CleanTitle(target.Title);
            }
            WriteLog("已锁定 Claude 会话 PID " + target.Id + "；切换会话请先暂停并重新识别。");
            RaiseChanged();
            return target;
        }

        private EngineHelperResult CallHelper(RunContext context, HelperRequest request)
        {
            // One cancellation channel per operation: a timed-out read retires
            // its helper without poisoning the whole monitoring generation.
            string name = "Local\\AutoContinue.Cancel." + Guid.NewGuid().ToString("N");
            using (var cancellation = new EventWaitHandle(false, EventResetMode.ManualReset, name))
            {
                lock (_gate)
                {
                    if (!IsCurrentLocked(context)) return new EngineHelperResult { FailureCode = "canceled" };
                    _activeCancellation = cancellation;
                    request.CancelEventName = name;
                }
                try
                {
                    return _helperOverride == null ? InvokeHelper(context, request, cancellation) : _helperOverride(request, cancellation);
                }
                finally
                {
                    lock (_gate) if (Object.ReferenceEquals(_activeCancellation, cancellation)) _activeCancellation = null;
                }
            }
        }

        private EngineHelperResult InvokeHelper(RunContext context, HelperRequest request, EventWaitHandle cancellation)
        {
            var result = new EngineHelperResult();
            string directory = Path.Combine(Path.GetTempPath(), "ClaudeAutoContinue", Guid.NewGuid().ToString("N"));
            string input = Path.Combine(directory, "request.json");
            string output = Path.Combine(directory, "response.json");
            string attempt = output + ".input-attempt";
            request.InputAttemptMarkerPath = attempt;
            Process helper = null;
            try
            {
                if (!IsCurrent(context)) { result.FailureCode = "canceled"; return result; }
                Directory.CreateDirectory(directory);
                File.WriteAllText(input, new JavaScriptSerializer().Serialize(request), new UTF8Encoding(false));
                string executable = HelperRuntimeCache.GetExecutable(_executablePath);
                helper = new Process();
                helper.StartInfo = new ProcessStartInfo
                {
                    FileName = executable,
                    Arguments = "--helper " + QuoteArgument(input) + " " + QuoteArgument(output),
                    WorkingDirectory = Path.GetDirectoryName(executable),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                lock (_gate)
                {
                    if (!IsCurrentLocked(context)) { result.FailureCode = "canceled"; return result; }
                }
                // Process creation may be slowed by disk or AV. Keep it outside
                // the UI state lock: a concurrent Pause signals the mandatory
                // child event, so even a late-launching child exits before writes.
                if (!helper.Start()) { result.FailureCode = "start-failed"; return result; }
                result.Started = true;
                lock (_gate) _activeHelper = helper;
                long launched = NowStamp();
                long? exited = null;
                while (true)
                {
                    // The helper publishes atomically only after completing its
                    // work. Do not wait for CLR/AV/process teardown to accept it.
                    string readIssue;
                    result.Response = ReadHelperResponse(output, out readIssue);
                    result.ResponseReadIssue = readIssue;
                    if (result.Response != null) break;
                    bool hasExited = helper.HasExited;
                    if (hasExited)
                    {
                        result.ExitCode = helper.ExitCode;
                        if (!exited.HasValue) exited = NowStamp();
                        if (ElapsedSeconds(exited.Value) >= 1.5) break;
                    }
                    if (cancellation.WaitOne(0))
                    {
                        result.FailureCode = "canceled";
                        if (!helper.WaitForExit(250)) KillAndWait(helper);
                        break;
                    }
                    if (ElapsedSeconds(launched) * 1000 >= HelperTimeoutMilliseconds)
                    {
                        result.FailureCode = "timeout";
                        // Do not let a timed-out child perform a late write.
                        cancellation.Set();
                        if (!helper.WaitForExit(250)) KillAndWait(helper);
                        break;
                    }
                    if (hasExited) cancellation.WaitOne(50);
                    else helper.WaitForExit(50);
                }
                if (result.Response == null)
                {
                    string readIssue;
                    result.Response = ReadHelperResponse(output, out readIssue);
                    result.ResponseReadIssue = readIssue;
                }
                if (result.Response == null && result.FailureCode == null) result.FailureCode = "invalid-response";
            }
            catch (Exception ex)
            {
                result.ResponseReadIssue = "helper-transport-" + ex.GetType().Name;
                if (result.FailureCode == null) result.FailureCode = result.Started ? "invalid-response" : "start-failed";
            }
            finally
            {
                if (helper != null)
                {
                    KillAndWait(helper);
                    try
                    {
                        if (helper.HasExited)
                        {
                            result.ExitCode = helper.ExitCode;
                            result.NoInputAttemptConfirmed = ConfirmNoInputAttempt(attempt);
                        }
                    }
                    catch { }
                    lock (_gate) { if (Object.ReferenceEquals(_activeHelper, helper)) _activeHelper = null; }
                    helper.Dispose();
                }
                TryDeleteFile(input);
                TryDeleteFile(output);
                TryDeleteFile(output + ".tmp");
                TryDeleteFile(attempt);
                TryDeleteFile(attempt + ".started");
                try { if (Directory.Exists(directory)) Directory.Delete(directory, false); } catch { }
            }
            return result;
        }

        private static HelperResponse ReadHelperResponse(string path)
        {
            string issue;
            return ReadHelperResponse(path, out issue);
        }

        internal static HelperResponse ReadHelperResponse(string path, out string issue)
        {
            issue = null;
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long length = file.Length;
                    if (length <= 0 || length > 65536) { issue = "response-size"; return null; }
                    // 以固定长度读取，避免写入方持续增长造成无界读取。
                    byte[] bytes = new byte[(int)length];
                    int offset = 0;
                    while (offset < bytes.Length)
                    {
                        int count = file.Read(bytes, offset, bytes.Length - offset);
                        if (count == 0) { issue = "response-incomplete"; return null; }
                        offset += count;
                    }
                    if (file.Length != bytes.Length) { issue = "response-changing"; return null; }
                    string json = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
                    var serializer = new JavaScriptSerializer { MaxJsonLength = 65536, RecursionLimit = 16 };
                    HelperResponse response = serializer.Deserialize<HelperResponse>(json);
                    if (response == null) issue = "response-null";
                    return response;
                }
            }
            catch (FileNotFoundException) { issue = "response-missing"; }
            catch (DirectoryNotFoundException) { issue = "response-directory-missing"; }
            catch (IOException) { issue = "response-io"; }
            catch (UnauthorizedAccessException) { issue = "response-access"; }
            catch (ArgumentException) { issue = "response-json"; }
            catch (InvalidOperationException) { issue = "response-json"; }
            return null;
        }

        internal static bool ConfirmNoInputAttempt(string marker)
        {
            try
            {
                byte[] started = File.ReadAllBytes(marker + ".started");
                if (started.Length != 2 || started[0] != (byte)'v' || started[1] != (byte)'1') return false;
                // File.Exists 遇到访问错误也返回 false；完整枚举目录才能确认缺失。
                foreach (string path in Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(marker)))
                    if (String.Equals(path, marker, StringComparison.OrdinalIgnoreCase)) return false;
                return true;
            }
            catch { return false; }
        }

        private static string DiagnosticToken(string value)
        {
            if (String.IsNullOrEmpty(value)) return "unknown";
            foreach (char c in value) if (!(Char.IsLetterOrDigit(c) || c == '-')) return "unknown";
            return value.Length > 64 ? "unknown" : value;
        }

        private bool RecordAction(RunContext context, TranscriptObservation observation, bool increment)
        {
            bool recorded;
            lock (_gate)
            {
                recorded = context.StatisticsVersion == _statisticsVersion;
                if (recorded)
                {
                    _cooldownStamp = NowStamp();
                    if (increment)
                    {
                        _sendCount++;
                        _lastSendUtc = DateTime.UtcNow;
                    }
                    if (context.Options.UseConsoleActivity && context.BindingVersion == _bindingVersion)
                        _waitingForConsoleActivity = true;
                    if (context.BindingVersion == _bindingVersion && observation != null)
                        _transcriptAtLastAction = observation.LatestWriteTicks;
                    _snapshot.SendCount = _sendCount;
                    _snapshot.LastSendLocal = _lastSendUtc.HasValue ? _lastSendUtc.Value.ToLocalTime() : (DateTime?)null;
                }
            }
            if (recorded) RaiseChanged();
            return recorded;
        }

        private void SetStatus(RunContext context, string code, string status, double? quiet)
        {
            bool log;
            lock (_gate)
            {
                if (!IsCurrentLocked(context)) return;
                _snapshot.Status = status;
                _snapshot.QuietSeconds = quiet;
                log = code != _lastStatusCode || ElapsedSeconds(_lastStatusLogStamp) >= 120;
                if (log) { _lastStatusCode = code; _lastStatusLogStamp = NowStamp(); }
            }
            RaiseChanged();
            if (log) WriteLog(status + "。");
        }

        private void UpdateCountdown(RunContext context, int seconds)
        {
            bool changed;
            lock (_gate)
            {
                if (!IsCurrentLocked(context)) return;
                changed = _snapshot.NextCheckSeconds != seconds;
                _snapshot.NextCheckSeconds = seconds;
            }
            if (changed) RaiseChanged();
        }

        private void AutoPause(RunContext context, string reason)
        {
            lock (_gate)
            {
                if (!Object.ReferenceEquals(_run, context) || _disposed) return;
                StopLocked(reason);
            }
            SignalWake();
            RaiseChanged();
            WriteLog(reason + "。");
        }

        private bool StopLocked(string reason)
        {
            if (_run == null) return false;
            // This happens synchronously on the caller's thread. The helper checks
            // the same named event immediately before committing console events.
            _run.Cancel.Set();
            if (_activeCancellation != null) _activeCancellation.Set();
            _retired.Add(_run);
            _run = null;
            _generation++;
            _snapshot.Running = false;
            _snapshot.Status = reason;
            _snapshot.NextCheckSeconds = 0;
            return true;
        }

        private bool IsCurrent(RunContext context) { lock (_gate) return IsCurrentLocked(context); }
        private bool IsCurrentLocked(RunContext context)
        {
            return !_disposed && Object.ReferenceEquals(_run, context) && context.Generation == _generation && !context.Cancel.WaitOne(0);
        }

        private void DrainRetired()
        {
            RunContext[] retired;
            lock (_gate) { retired = _retired.ToArray(); _retired.Clear(); }
            foreach (RunContext context in retired) context.Cancel.Dispose();
        }

        private void DisposeTranscriptMonitor()
        {
            if (_transcripts != null) { _transcripts.Dispose(); _transcripts = null; }
        }

        public void Dispose()
        {
            RequestShutdown();
            // Keep ProcessExit attached until worker cleanup finishes. If the GUI
            // closes immediately, ProcessExit provides the bounded cleanup join.
        }

        internal bool WaitForShutdown(int milliseconds) { return _worker.Join(milliseconds); }

        private void OnProcessExit(object sender, EventArgs e)
        {
            RequestShutdown();
            if (Thread.CurrentThread != _worker) _worker.Join(1500);
        }

        private void RequestShutdown()
        {
            Process helper;
            lock (_gate)
            {
                if (_disposed) return;
                StopLocked("已退出");
                _disposed = true;
                helper = _activeHelper;
            }
            SignalWake();
            // Kill is an additional exit-time guard, not the normal pause mechanism.
            // The worker alone owns disposal and temporary-file cleanup.
            if (helper != null) { try { if (!helper.HasExited) helper.Kill(); } catch { } }
        }

        private void ThrowIfDisposed() { if (_disposed) throw new ObjectDisposedException("ContinueEngine"); }
        private void SignalWake() { try { _wake.Set(); } catch (ObjectDisposedException) { } }
        private void RaiseChanged()
        {
            Action<EngineSnapshot> handler = Changed;
            if (handler == null) return;
            EngineSnapshot snapshot = Snapshot;
            foreach (Action<EngineSnapshot> subscriber in handler.GetInvocationList())
                try { subscriber(CopySnapshot(snapshot)); } catch { }
        }
        private void WriteLog(string message)
        {
            Action<string> handler = Log;
            if (handler == null) return;
            foreach (Action<string> subscriber in handler.GetInvocationList())
                try { subscriber(message); } catch { }
        }
        private static EngineSnapshot CopySnapshot(EngineSnapshot s)
        {
            return new EngineSnapshot
            {
                Running = s.Running, Status = s.Status, TargetPid = s.TargetPid, TargetTitle = s.TargetTitle,
                TargetTitleKnown = s.TargetTitleKnown,
                SendCount = s.SendCount, LastSendLocal = s.LastSendLocal, QuietSeconds = s.QuietSeconds,
                NextCheckSeconds = s.NextCheckSeconds
            };
        }
        private static string CleanTitle(string value)
        {
            if (String.IsNullOrEmpty(value)) return "";
            var result = new StringBuilder();
            foreach (char c in value) { if (!Char.IsControl(c)) result.Append(c); if (result.Length >= 240) break; }
            return result.ToString();
        }
        private void UpdateTargetTitleLocked(string title)
        {
            // null means this response did not read a title. An empty title is
            // an actual observation and must not resurrect the saved caption.
            if (title == null) return;
            string cleaned = CleanTitle(title);
            _snapshot.TargetTitle = cleaned;
            _snapshot.TargetTitleKnown = true;
            if (_boundTarget != null) _boundTarget.Title = cleaned;
        }
        private static long NowStamp() { return Stopwatch.GetTimestamp(); }
        private static long AddSeconds(long stamp, double seconds) { return stamp + (long)(seconds * Stopwatch.Frequency); }
        private static double ElapsedSeconds(long stamp) { return Math.Max(0, (NowStamp() - stamp) / (double)Stopwatch.Frequency); }
        private static double SecondsUntil(long stamp) { return (stamp - NowStamp()) / (double)Stopwatch.Frequency; }
        private static string QuoteArgument(string argument)
        {
            // JSON paths contain no quotes; doubling trailing slashes is still
            // required by Windows' command-line parsing rules.
            var result = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in argument)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') { result.Append('\\', slashes * 2 + 1); result.Append(c); }
                else { result.Append('\\', slashes); result.Append(c); }
                slashes = 0;
            }
            result.Append('\\', slashes * 2);
            result.Append('"');
            return result.ToString();
        }
        private static void TryDeleteFile(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
        private static void KillAndWait(Process process)
        {
            try { if (!process.HasExited) { process.Kill(); process.WaitForExit(1000); } } catch { }
        }
        private static string HelperStatus(string code)
        {
            switch (code)
            {
                case "canceled": return "操作已取消";
                case "attach-failed": return "控制台暂未连接，请确认 Claude 在兼容的 Windows 控制台中运行";
                case "console-unreadable": return "控制台内容尚未读取，暂缓发送";
                case "title-busy": return "Claude 标题显示忙碌，等待任务结束";
                case "title-unknown": return "窗口标题尚未确认，暂缓发送";
                case "dialog": return "疑似确认或选择界面，等待手动处理";
                case "busy-screen": return "控制台显示正在工作，暂缓发送";
                case "input-unrecognized": return "输入区域尚未识别，暂缓发送";
                case "editor-not-insert": return "当前为编辑器命令模式，等待文字输入模式";
                case "draft-present": return "输入框已有草稿，保留内容并等待";
                case "input-pending": return "检测到待处理输入，等待输入队列清空";
                case "console-changed": return "检查期间控制台状态变化，等待下一次检查";
                case "open-input-failed": return "控制台输入连接暂未就绪，暂缓发送";
                case "write-failed": return "按键写入结果未确认，请检查目标窗口";
                case "timeout": return "控制台助手响应超时";
                case "start-failed": return "控制台助手启动失败，请检查程序文件";
                case "invalid-response": return "发送回执未完整确认，请查看日志中的助手回执诊断";
                case "cancel-unavailable": return "暂停信号连接异常";
                case "invalid-request": return "控制台助手参数校验失败";
                case "helper-error": return "控制台助手出现异常";
                default: return "控制台状态尚未满足发送条件";
            }
        }

        private static bool KnownResponseCode(string code)
        {
            switch (code)
            {
                case "ready": case "sent": case "canceled": case "cancel-unavailable": case "invalid-request":
                case "target-changed": case "target-unavailable": case "attach-failed": case "console-unreadable":
                case "title-busy": case "title-unknown": case "dialog": case "busy-screen": case "input-unrecognized":
                case "draft-present": case "input-pending": case "console-changed": case "open-input-failed": case "editor-not-insert":
                case "write-failed": case "write-partial": case "input-clear-pending": case "input-mode-pending": case "input-submit-pending": case "helper-error":
                case "retry-ready": case "recovery-settled": return true;
                default: return false;
            }
        }

        private sealed class PendingInput
        {
            public string Message, Stage, ActivitySignature;
            public TranscriptObservation Observation;
            public long NextAttemptStamp;
        }

        private sealed class RunContext
        {
            public readonly int Generation;
            public readonly int StatisticsVersion;
            public readonly int BindingVersion;
            public readonly AppSettings Options;
            public readonly string CancelName;
            public readonly EventWaitHandle Cancel;
            public readonly long ReadyStamp;
            public long NextCheckStamp;
            public bool Checking;
            public bool ConsoleNeedsBaseline;
            public RunContext(int generation, int statisticsVersion, int bindingVersion, AppSettings options)
            {
                Generation = generation;
                StatisticsVersion = statisticsVersion;
                BindingVersion = bindingVersion;
                Options = options;
                CancelName = "Local\\AutoContinue.Cancel." + Guid.NewGuid().ToString("N");
                Cancel = new EventWaitHandle(false, EventResetMode.ManualReset, CancelName);
                NextCheckStamp = NowStamp();
                ReadyStamp = AddSeconds(NextCheckStamp, options.StartupDelaySeconds);
            }
        }
    }

    internal sealed class EngineHelperResult
    {
        public HelperResponse Response;
        public bool Started;
        public string FailureCode;
        public string ResponseReadIssue;
        public int? ExitCode;
        public bool NoInputAttemptConfirmed;
    }

    internal sealed class TranscriptObservation
    {
        public bool Available;
        public string Code;
        public string Status;
        public long LatestWriteTicks;
        public long EventVersion;
        public long Length;
        public double QuietSeconds;
    }

    /// <summary>
    /// Incremental directory index: watcher events update only changed files. A
    /// bounded, unsorted recovery scan runs initially, after overflow, and every
    /// minute. An incomplete scan is never interpreted as an idle transcript.
    /// </summary>
    internal sealed class TranscriptMonitor : IDisposable
    {
        private const int MaximumFiles = 25000;
        private const int MaximumDirectories = 4096;
        private const int MaximumPendingPaths = 2048;
        private const int ScanBudgetMilliseconds = 2500;
        private readonly object _events = new object();
        private readonly HashSet<string> _pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, FileStamp> _files = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);
        private FileStamp _newest;
        private FileSystemWatcher _watcher;
        private bool _needsScan = true;
        private bool _watcherFault;
        private bool _reliable;
        private bool _hasCompleteScan;
        private bool _exactInitialized;
        private bool _disposed;
        private long _eventVersion;
        private long _lastActivityStamp;
        private long _lastScanStamp;
        private long _lastWatcherAttempt;
        private long _rootCreationTicks;
        private TranscriptObservation _scanFailure;
        private FileStamp _exactStamp;
        public string PathName { get; private set; }
        public bool IsExactFile { get; private set; }

        public TranscriptMonitor(string path)
        {
            PathName = Path.GetFullPath(path);
            IsExactFile = !Directory.Exists(PathName) && String.Equals(Path.GetExtension(PathName), ".jsonl", StringComparison.OrdinalIgnoreCase);
        }

        public TranscriptObservation Observe(EventWaitHandle cancel)
        {
            if (cancel.WaitOne(0)) return Failure("canceled", "检查已取消");
            if (IsExactFile)
            {
                try
                {
                    FileStamp exact = ReadStamp(PathName, true);
                    if (_exactInitialized && !SameStamp(_exactStamp, exact)) MarkObservedActivity();
                    _exactInitialized = true;
                    _exactStamp = exact;
                    return exact == null ? Failure("transcript-missing", "会话 JSONL 文件尚未就绪，等待日志出现") : ToObservation(exact, 0);
                }
                catch { return Failure("transcript-unreadable", "会话 JSONL 文件暂未读取，等待恢复"); }
            }
            if (!Directory.Exists(PathName))
            {
                _reliable = false;
                CloseWatcher();
                return Failure("transcript-missing", "会话日志目录尚未就绪，等待目录出现");
            }
            try
            {
                long rootCreated = Directory.GetCreationTimeUtc(PathName).Ticks;
                if (_watcher != null && rootCreated != _rootCreationTicks)
                {
                    CloseWatcher();
                    lock (_events) { _needsScan = true; _eventVersion++; }
                }
                bool fault;
                lock (_events) fault = _watcherFault;
                if (fault) CloseWatcher();
                if (_watcher == null && !OpenWatcher(rootCreated))
                    return Failure("transcript-watch", "日志活动监控暂未就绪，等待恢复");
                bool scan;
                lock (_events) scan = _needsScan || ElapsedMilliseconds(_lastScanStamp) >= 60000;
                int retryDelay = _scanFailure != null && _scanFailure.Code == "transcript-limit" ? 60000 : 5000;
                if (scan && (_reliable || _lastScanStamp == 0 || ElapsedMilliseconds(_lastScanStamp) >= retryDelay))
                {
                    TranscriptObservation failure = Scan(cancel);
                    if (failure != null) return failure;
                }
                if (!_reliable) return _scanFailure ?? Failure("transcript-scan", "正在建立会话日志索引");
                TranscriptObservation pendingFailure = ApplyPending(cancel);
                if (pendingFailure != null) return pendingFailure;
                if (_newest == null) return Failure("transcript-empty", "目录中尚无会话 JSONL 日志，等待日志出现");
                FileStamp verified = ReadStamp(_newest.Path, true);
                if (verified == null)
                {
                    _files.Remove(_newest.Path);
                    FindNewest();
                    return Failure("transcript-changing", "会话日志正在切换，等待下一次检查");
                }
                UpdateStamp(verified);
                if (_newest == null || !String.Equals(_newest.Path, verified.Path, StringComparison.OrdinalIgnoreCase))
                    return Failure("transcript-changing", "日志顺序已变化，等待下一次检查");
                long version;
                bool changedDuringCheck;
                lock (_events)
                {
                    version = _eventVersion;
                    changedDuringCheck = _pending.Count > 0 || _needsScan || _watcherFault;
                }
                if (changedDuringCheck) return Failure("transcript-changing", "刚检测到日志变化，等待索引更新");
                return ToObservation(_newest, version);
            }
            catch
            {
                _reliable = false;
                lock (_events) _needsScan = true;
                _scanFailure = Failure("transcript-unreadable", "部分会话日志暂未读取，请等待或选择具体 JSONL 文件");
                return _scanFailure;
            }
        }

        public bool IsCurrentObservation(TranscriptObservation observation)
        {
            if (observation == null || !observation.Available) return false;
            if (IsExactFile)
            {
                try
                {
                    FileStamp now = ReadStamp(PathName, true);
                    return now != null && now.Length > 0 && now.Length == observation.Length && now.WriteTicks == observation.LatestWriteTicks;
                }
                catch { return false; }
            }
            lock (_events) return !_disposed && _reliable && !_needsScan && !_watcherFault && _pending.Count == 0 && _eventVersion == observation.EventVersion;
        }

        private bool OpenWatcher(long rootCreated)
        {
            if (_lastWatcherAttempt != 0 && ElapsedMilliseconds(_lastWatcherAttempt) < 3000) return false;
            _lastWatcherAttempt = Stopwatch.GetTimestamp();
            try
            {
                var watcher = new FileSystemWatcher(PathName, "*")
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.DirectoryName,
                    InternalBufferSize = 16384
                };
                watcher.Changed += OnChange;
                watcher.Created += OnChange;
                watcher.Deleted += OnChange;
                watcher.Renamed += OnRename;
                watcher.Error += OnError;
                _watcher = watcher;
                _rootCreationTicks = rootCreated;
                lock (_events) { _watcherFault = false; _needsScan = true; }
                watcher.EnableRaisingEvents = true;
                return true;
            }
            catch { CloseWatcher(); return false; }
        }

        private TranscriptObservation Scan(EventWaitHandle cancel)
        {
            _lastScanStamp = Stopwatch.GetTimestamp();
            _reliable = false;
            lock (_events) { _needsScan = false; _pending.Clear(); }
            var fresh = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);
            var directories = new Stack<string>();
            directories.Push(PathName);
            int directoryCount = 0;
            try
            {
                while (directories.Count > 0)
                {
                    if (cancel.WaitOne(0)) return ScanFailed("canceled", "检查已取消");
                    if (++directoryCount > MaximumDirectories || ElapsedMilliseconds(_lastScanStamp) > ScanBudgetMilliseconds)
                        return ScanFailed("transcript-limit", "日志目录较大，请选择当前会话的 JSONL 文件");
                    string directory = directories.Pop();
                    foreach (string path in Directory.EnumerateFiles(directory, "*.jsonl", SearchOption.TopDirectoryOnly))
                    {
                        if (cancel.WaitOne(0)) return ScanFailed("canceled", "检查已取消");
                        if (fresh.Count >= MaximumFiles || ElapsedMilliseconds(_lastScanStamp) > ScanBudgetMilliseconds)
                            return ScanFailed("transcript-limit", "日志目录较大，请选择当前会话的 JSONL 文件");
                        FileStamp stamp = ReadStamp(path, false);
                        if (stamp != null) fresh[path] = stamp;
                    }
                    foreach (string child in Directory.EnumerateDirectories(directory))
                    {
                        if (cancel.WaitOne(0)) return ScanFailed("canceled", "检查已取消");
                        if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0)
                            return ScanFailed("transcript-link", "日志目录含链接，请选择具体 JSONL 文件以准确判断");
                        if (directories.Count + directoryCount >= MaximumDirectories)
                            return ScanFailed("transcript-limit", "日志目录较大，请选择当前会话的 JSONL 文件");
                        directories.Push(child);
                    }
                }
            }
            catch { return ScanFailed("transcript-unreadable", "部分会话日志暂未读取，请等待或选择具体 JSONL 文件"); }
            if (_hasCompleteScan)
            {
                bool changed = _files.Count != fresh.Count;
                if (!changed)
                {
                    foreach (KeyValuePair<string, FileStamp> pair in fresh)
                    {
                        FileStamp previous;
                        if (!_files.TryGetValue(pair.Key, out previous) || !SameStamp(previous, pair.Value)) { changed = true; break; }
                    }
                }
                if (changed) MarkObservedActivity();
            }
            _files = fresh;
            _hasCompleteScan = true;
            FindNewest();
            _reliable = true;
            _scanFailure = null;
            return null;
        }

        private TranscriptObservation ApplyPending(EventWaitHandle cancel)
        {
            string[] paths;
            lock (_events) { paths = new string[_pending.Count]; _pending.CopyTo(paths); _pending.Clear(); }
            foreach (string path in paths)
            {
                if (cancel.WaitOne(0)) return Failure("canceled", "检查已取消");
                FileStamp stamp = ReadStamp(path, false);
                if (stamp == null)
                {
                    bool newestRemoved = _newest != null && String.Equals(_newest.Path, path, StringComparison.OrdinalIgnoreCase);
                    _files.Remove(path);
                    if (newestRemoved) FindNewest();
                }
                else
                {
                    if (!_files.ContainsKey(path) && _files.Count >= MaximumFiles)
                        return ScanFailed("transcript-limit", "日志目录较大，请选择当前会话的 JSONL 文件");
                    UpdateStamp(stamp);
                }
            }
            return null;
        }

        private void UpdateStamp(FileStamp stamp)
        {
            FileStamp previous;
            if (_hasCompleteScan && (!_files.TryGetValue(stamp.Path, out previous) || !SameStamp(previous, stamp)))
                MarkObservedActivity();
            bool wasNewest = _newest != null && String.Equals(_newest.Path, stamp.Path, StringComparison.OrdinalIgnoreCase);
            long oldTicks = wasNewest ? _newest.WriteTicks : 0;
            _files[stamp.Path] = stamp;
            if (_newest == null || stamp.WriteTicks >= _newest.WriteTicks) _newest = stamp;
            else if (wasNewest && stamp.WriteTicks < oldTicks) FindNewest();
        }

        private void FindNewest()
        {
            _newest = null;
            foreach (FileStamp stamp in _files.Values)
                if (_newest == null || stamp.WriteTicks > _newest.WriteTicks) _newest = stamp;
        }

        private static FileStamp ReadStamp(string path, bool verifyReadable)
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.Directory) != 0) return null;
                var info = new FileInfo(path);
                info.Refresh();
                if (!info.Exists) return null;
                long length = info.Length;
                if (verifyReadable)
                {
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        length = stream.Length;
                    info.Refresh();
                    if (!info.Exists) return null;
                }
                return new FileStamp { Path = path, WriteTicks = info.LastWriteTimeUtc.Ticks, Length = length };
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        private TranscriptObservation ToObservation(FileStamp stamp, long version)
        {
            if (stamp.Length <= 0) return Failure("transcript-empty", "会话日志仍为空，等待真实会话活动");
            long activity;
            lock (_events) activity = _lastActivityStamp;
            double quiet = Math.Max(0, (DateTime.UtcNow.Ticks - stamp.WriteTicks) / (double)TimeSpan.TicksPerSecond);
            // File timestamps can be coarse, cached, or preserved by a writer.
            // Freshly observed activity must still satisfy a real quiet interval.
            if (activity > 0) quiet = Math.Min(quiet, Math.Max(0, ElapsedMilliseconds(activity) / 1000.0));
            return new TranscriptObservation
            {
                Available = true,
                LatestWriteTicks = stamp.WriteTicks,
                EventVersion = version,
                Length = stamp.Length,
                QuietSeconds = quiet
            };
        }

        private TranscriptObservation ScanFailed(string code, string status)
        {
            _reliable = false;
            lock (_events) _needsScan = true;
            _scanFailure = Failure(code, status);
            return _scanFailure;
        }

        private static TranscriptObservation Failure(string code, string status)
        {
            return new TranscriptObservation { Code = code, Status = status };
        }
        private void OnChange(object sender, FileSystemEventArgs e)
        {
            bool jsonl = String.Equals(Path.GetExtension(e.FullPath), ".jsonl", StringComparison.OrdinalIgnoreCase);
            if (!jsonl && e.ChangeType == WatcherChangeTypes.Changed) return;
            lock (_events)
            {
                if (_disposed) return;
                _eventVersion++;
                _lastActivityStamp = Stopwatch.GetTimestamp();
                if (!jsonl || _pending.Count >= MaximumPendingPaths) _needsScan = true;
                else _pending.Add(e.FullPath);
            }
        }
        private void OnRename(object sender, RenamedEventArgs e)
        {
            OnChange(sender, e);
            lock (_events)
            {
                if (_disposed) return;
                if (String.Equals(Path.GetExtension(e.OldFullPath), ".jsonl", StringComparison.OrdinalIgnoreCase) && _pending.Count < MaximumPendingPaths)
                    _pending.Add(e.OldFullPath);
                else _needsScan = true;
            }
        }
        private void OnError(object sender, ErrorEventArgs e)
        {
            lock (_events) { if (_disposed) return; _eventVersion++; _lastActivityStamp = Stopwatch.GetTimestamp(); _needsScan = true; _watcherFault = true; }
        }
        private void MarkObservedActivity() { lock (_events) _lastActivityStamp = Stopwatch.GetTimestamp(); }
        private static bool SameStamp(FileStamp a, FileStamp b)
        {
            if (a == null || b == null) return a == null && b == null;
            return a.WriteTicks == b.WriteTicks && a.Length == b.Length && String.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
        }
        private void CloseWatcher()
        {
            if (_watcher != null)
            {
                try { _watcher.EnableRaisingEvents = false; } catch { }
                _watcher.Dispose();
                _watcher = null;
            }
        }
        public void Dispose()
        {
            lock (_events) _disposed = true;
            CloseWatcher();
        }
        private static double ElapsedMilliseconds(long stamp)
        {
            return stamp == 0 ? Double.MaxValue : (Stopwatch.GetTimestamp() - stamp) * 1000.0 / Stopwatch.Frequency;
        }
        private sealed class FileStamp
        {
            public string Path;
            public long WriteTicks;
            public long Length;
        }
    }
}
