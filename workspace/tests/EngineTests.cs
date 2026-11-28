using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using AutoContinueApp;

/// <summary>All targets and console helpers below are in-memory fixtures.</summary>
public static class EngineTests
{
    private static readonly List<string> Results = new List<string>();
    private static string _root;

    public static int Run(string resultPath)
    {
        Results.Clear();
        _root = Path.Combine(Path.GetTempPath(), "AutoContinueEngineTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        int failures = 0;
        try
        {
            Test("paused API, immutable snapshots, settings validation", PausedApi, ref failures);
            Test("startup wait, conditional CheckNow, simulation cap and reset", StartupAndCap, ref failures);
            Test("missing, empty and locked transcripts never mean idle", TranscriptAvailability, ref failures);
            Test("watcher updates, nested create/delete and error rescan", WatcherIndex, ref failures);
            Test("same transcript guard survives pause, resume and elapsed cooldown", TranscriptGuard, ref failures);
            Test("cooldown and counters survive rapid pause/resume", Cooldown, ref failures);
            Test("unique auto selection stays bound; reset deliberately rebinds", AutoBinding, ref failures);
            Test("pinned identity rejects PID reuse", PinnedIdentity, ref failures);
            Test("multiple sessions: auto ambiguity includes an unreadable identity", MultiSessionAutoAmbiguity, ref failures);
            Test("multiple sessions: explicit A or B sends only to the selected identity", MultiSessionPinnedSelection, ref failures);
            Test("multiple sessions: switching preserves global cooldown and send limit", MultiSessionSwitchStatistics, ref failures);
            Test("multiple sessions: identity is rechecked immediately before the helper", MultiSessionPreHelperIdentity, ref failures);
            Test("multiple sessions: reused bound PID never falls back to the other session", MultiSessionBoundPidReuse, ref failures);
            Test("multiple sessions: late A receipts stay isolated from the selected B epoch", MultiSessionInflightSwitch, ref failures);
            Test("multiple sessions: exact JSONL excludes another session's activity", MultiSessionTranscriptScope, ref failures);
            Test("multiple sessions: two injected engines have independent cancellation and counts", MultiSessionIndependentEngines, ref failures);
            Test("Vim INSERT option reaches probe/send helpers and uses immutable settings", VimInsertOptionForwarding, ref failures);
            Test("input replacement option reaches helpers and accepts confirmed clear events", ReplacementOptionForwarding, ref failures);
            Test("pause signals immediately; resumed helper waits for prior cleanup", CancellationSequencing, ref failures);
            Test("successful late response counts once without resuming paused state", LateSuccess, ref failures);
            Test("late partial response schedules recovery for a rapidly resumed generation", LatePartial, ref failures);
            Test("late partial warning survives manual pause; explicit reset stays isolated", PausedLatePartial, ref failures);
            Test("timeout and malformed response keep monitoring without immediate repeat writes", TerminalHelperFaults, ref failures);
            Test("confirmed helper receipt survives slow process exit without pausing", ConfirmedTimeoutReceipt, ref failures);
            Test("probe timeout retries without ending the monitoring generation", RecoverableProbeTimeout, ref failures);
            Test("draft text and helper detail never enter logs", PrivateLogs, ref failures);
            Test("latest helper title survives pause and startup delay", LatestTitleSurvivesResume, ref failures);
            Test("force replacement settings and helper protocol are available", ForceProtocolExists, ref failures);
            Test("force replacement forwards immutable option and validates mode events", ForceReplacementForwarding, ref failures);
            Test("force post-clear mode transitions accept cumulative six and eight events", ForcePostClearModeEvents, ref failures);
            Test("pending forced mode transition keeps monitoring with a recovery delay", ForceModePending, ref failures);
            Test("pending text submission does not count or immediately repeat input", SubmissionPending, ref failures);
            Test("submission log distinguishes input from model response", SubmissionLog, ref failures);
            Test("pending submission keeps monitoring and resumes without typing again", SubmissionRecovery, ref failures);
            Test("pending recovery honors manual pause and a changed message", RecoveryPauseAndMessageChange, ref failures);
            Test("confirmed zero-event write failure can prepare and retry", ZeroWriteRecovery, ref failures);
            Test("force settings do not require an unrelated transcript path", ForceTranscriptValidation, ref failures);
            Test("force unknown input and dialog diagnostics pass after real console quiet", ForceUnknownSurface, ref failures);
            Test("force busy state resets quiet and probe timeout remains recoverable", ForceBusyAndReadRetry, ref failures);
        }
        finally
        {
            // Verify the resolved absolute GUID directory before recursive cleanup.
            string absolute = Path.GetFullPath(_root);
            string temporaryRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
            string folderName = Path.GetFileName(absolute);
            Guid suffix;
            if (String.Equals(Path.GetDirectoryName(absolute), temporaryRoot, StringComparison.OrdinalIgnoreCase) &&
                folderName.StartsWith("AutoContinueEngineTests-", StringComparison.Ordinal) &&
                Guid.TryParseExact(folderName.Substring("AutoContinueEngineTests-".Length), "N", out suffix))
            {
                try { Directory.Delete(absolute, true); } catch { }
            }
        }
        Results.Add("TOTAL failures=" + failures + "; native console sends=0");
        if (!String.IsNullOrEmpty(resultPath)) File.WriteAllLines(resultPath, Results.ToArray(), new UTF8Encoding(true));
        return failures;
    }

    private static void Test(string name, Action action, ref int failures)
    {
        try { action(); Results.Add("PASS " + name); }
        catch (Exception ex) { failures++; Results.Add("FAIL " + name + ": " + ex.Message); }
    }

    private static void PausedApi()
    {
        var fixture = new Fixture();
        using (ContinueEngine engine = fixture.NewEngine())
        {
            engine.CheckNow();
            Assert(!engine.IsRunning && fixture.Calls == 0, "CheckNow while paused started work");
            EngineSnapshot snapshot = engine.Snapshot;
            snapshot.Status = "mutated";
            Assert(engine.Snapshot.Status != "mutated", "snapshot escaped by reference");
            AppSettings bad = Options(); bad.Message = "\r\n";
            bool threw = false;
            try { engine.Start(bad); } catch (ArgumentException) { threw = true; }
            Assert(threw && !engine.IsRunning, "invalid options changed state");
            Close(engine);
        }
    }

    private static void LatestTitleSurvivesResume()
    {
        var fixture = new Fixture();
        fixture.Helper = delegate(HelperRequest request, EventWaitHandle cancel, int call)
        {
            EngineHelperResult result = Response("draft-present"); result.Response.Title = "最新会话标题"; return result;
        };
        using (ContinueEngine engine = fixture.NewEngine())
        {
            try
            {
                AppSettings options = Options(); engine.Start(options);
                Until(delegate { return engine.Snapshot.TargetTitle == "最新会话标题"; }, 2000, "helper title was not published");
                engine.Pause(); options.StartupDelaySeconds = 10; engine.Start(options);
                Assert(engine.Snapshot.TargetTitle == "最新会话标题", "resume replaced the latest title with the original bound title");
            }
            finally { Close(engine); }
        }
    }

    private static void ForceProtocolExists()
    {
        Assert(typeof(AppSettings).GetProperty("ForceReplaceInput") != null, "ForceReplaceInput setting is missing");
        Assert(typeof(HelperRequest).GetProperty("ForceReplaceInput") != null, "ForceReplaceInput helper field is missing");
    }

    private static void ForceTranscriptValidation()
    {
        AppSettings options = Options(); options.IgnoreTranscript = false; options.TranscriptPath = null;
        options.ForceReplaceInput = true;
        Assert(options.Validate() == null, "force still requires transcript path");
        options.ForceReplaceInput = false;
        Assert(options.Validate() != null, "ordinary mode lost transcript validation");
    }

    private static EngineHelperResult ForceReady()
    {
        EngineHelperResult result = Response("ready");
        result.Response.InputRecognized = false;
        result.Response.DialogLike = true;
        result.Response.IsIdle = false;
        result.Response.ActivitySignature = "force-surface";
        return result;
    }

    private static void ForceUnknownSurface()
    {
        foreach (bool dry in new bool[] { false, true })
        {
            var fixture = new Fixture(); int sends = 0;
            var watch = Stopwatch.StartNew();
            fixture.Helper = delegate(HelperRequest request, EventWaitHandle cancel, int call)
            {
                Assert(request.ForceReplaceInput, "force flag missing");
                if (request.Operation == "probe") return ForceReady();
                Assert(watch.ElapsedMilliseconds >= 900, "force bypassed console quiet");
                Assert(request.ExpectedActivitySignature == "force-surface", "send lost probe activity signature");
                Interlocked.Increment(ref sends);
                return FakeSent(request, "fixture");
            };
            using (ContinueEngine engine = fixture.NewEngine())
            {
                try
                {
                    AppSettings options = Options(); options.DryRun = dry; options.MaxSends = 1;
                    options.ForceReplaceInput = true; options.IgnoreTranscript = false;
                    options.TranscriptPath = Path.Combine(_root, "unrelated-missing.jsonl");
                    engine.Start(options);
                    Until(delegate { return !engine.IsRunning && engine.Snapshot.SendCount == 1; }, 3500, "force diagnostic fields blocked completion");
                    Assert(sends == (dry ? 0 : 1) && fixture.Calls >= 3, "force skipped probe or wrote during preview");
                    Assert(watch.ElapsedMilliseconds >= 900, "preview skipped quiet");
                }
                finally { Close(engine); }
            }
        }
    }

    private static void ForceBusyAndReadRetry()
    {
        var fixture = new Fixture(); int phase = 0, sends = 0; long idleAt = 0;
        fixture.Helper = delegate(HelperRequest request, EventWaitHandle cancel, int call)
        {
            if (request.Operation == "send")
            {
                Assert(idleAt != 0 && (Stopwatch.GetTimestamp() - idleAt) >= Stopwatch.Frequency * 0.9, "busy/retry did not reset quiet");
                Interlocked.Increment(ref sends); return FakeSent(request, "fixture");
            }
            int current = Interlocked.Increment(ref phase);
            if (current == 1) { var busy = ForceReady(); busy.Response.ReasonCode = "busy-screen"; return busy; }
            if (current == 2) return new EngineHelperResult { Started = true, FailureCode = "timeout" };
            if (current == 3) idleAt = Stopwatch.GetTimestamp();
            return ForceReady();
        };
        using (ContinueEngine engine = fixture.NewEngine())
        {
            try
            {
                AppSettings options = Options(); options.ForceReplaceInput = true; options.DryRun = false; options.MaxSends = 1;
                engine.Start(options);
                Until(delegate { return !engine.IsRunning && engine.Snapshot.SendCount == 1; }, 5500, "force did not recover from read timeout");
                Assert(sends == 1 && phase >= 4, "busy state sent or retry ended monitoring");
            }
            finally { Close(engine); }
        }
    }

    private static void ForceReplacementForwarding()
    {
        foreach (bool force in new bool[] { false, true })
        foreach (bool preview in new bool[] { false, true })
        {
            bool expected = force, dry = preview;
            var fixture = new Fixture();
            fixture.Helper = delegate(HelperRequest request, EventWaitHandle cancel, int call)
            {
                Assert(request.ForceReplaceInput == expected, "force flag was not captured at Start");
                if (expected && request.Operation == "probe") return Response("ready");
                Assert(request.Operation == (dry ? "probe" : "send"), "unexpected operation for force option");
                EngineHelperResult result = dry ? Response("ready") : FakeSent(request, "fixture");
                if (!dry && expected)
                {
                    result.Response.ClearedExistingInput = true;
                    result.Response.ModeSwitchEvents = 4;
                    result.Response.EventsWritten += 6;
                }
                return result;
            };
            using (ContinueEngine engine = fixture.NewEngine())
            {
                try
                {
                    AppSettings options = Options(); options.ForceReplaceInput = expected; options.ReplaceExistingInput = false;
                    options.DryRun = dry; options.MaxSends = 1; engine.Start(options); options.ForceReplaceInput = !expected;
                    Until(delegate { return !engine.IsRunning && engine.Snapshot.SendCount == 1; }, 3500, "force receipt did not complete exactly once");
                }
                finally { Close(engine); }
            }
        }
        foreach (int events in new int[] { 2, 3, 10 })
        {
            int actual = events;
            var fixture = new Fixture(); int invalidSends = 0;
            fixture.Helper = delegate(HelperRequest request, EventWaitHandle cancel, int call)
            {
                if (request.Operation == "probe") return Response("ready");
                Interlocked.Increment(ref invalidSends);
                EngineHelperResult result = FakeSent(request, "fixture"); result.Response.ModeSwitchEvents = actual;
                result.Response.EventsWritten += actual; return result;
            };
            using (ContinueEngine engine = fixture.NewEngine())
            {
                try
                {
                    AppSettings options = Options(); options.DryRun = false; options.ForceReplaceInput = actual != 2; engine.Start(options);
                    Until(delegate { return engine.Snapshot.Status.Contains("待核验"); }, 3500, "invalid mode events were not retained for recovery");
                    Assert(engine.IsRunning && engine.Snapshot.SendCount == 0 && invalidSends == 1, "unexpected mode events were counted, paused or immediately retried");
                }
                finally { Close(engine); }
            }
        }
    }

    private static void ForcePostClearModeEvents()
    {
        foreach (int events in new int[] { 6, 8 })
        {
            int actual = events;
            var fixture = new Fixture(); int sends = 0;
            fixture.Helper = delegate(HelperRequest request, EventWaitHandle cancel, int call)
            {
                if (request.Operation == "probe") return Response("ready");
                Interlocked.Increment(ref sends);
                EngineHelperResult result = FakeSent(request, "fixture");
                result.Response.ClearedExistingInput = true;
                result.Response.ModeSwitchEvents = actual;
                result.Response.EventsWritten += 2 + actual;
                return result;
            };
            using (ContinueEngine engine = fixture.NewEngine())
            {
                try
                {
                    AppSettings options = Options(); options.DryRun = false;
                    options.ForceReplaceInput = true; options.MaxSends = 1; engine.Start(options);
                    Until(delegate { return !engine.IsRunning; }, 3500, "post-clear mode receipt did not finish");
                    Assert(engine.Snapshot.SendCount == 1 && sends == 1,
                        "valid cumulative " + actual + " mode events were rejected or retried: " + engine.Snapshot.Status);
                }
                finally { Close(engine); }
            }
        }
    }

    private static void ForceModePending()
    {
        var fixture = new Fixture(); int writes = 0;
        fixture.Helper = delegate(HelperRequest request, EventWaitHandle cancel, int call)
        {
            if (request.Operation == "probe") return Response("ready");
            Interlocked.Increment(ref writes);
            return new EngineHelperResult { Started = true, Response = new HelperResponse { ReasonCode = "input-mode-pending", EventsWritten = 2, ModeSwitchEvents = 2 } };
        };
        using (ContinueEngine engine = fixture.NewEngine())
        {
            try
            {
                AppSettings options = Options(); options.DryRun = false; options.ForceReplaceInput = true; engine.Start(options);
                Until(delegate { return engine.Snapshot.Status.Contains("待核验"); }, 3500, "pending mode transition lost recovery state");
                Assert(engine.IsRunning && engine.Snapshot.SendCount == 0 && writes == 1, "pending mode transition paused, counted or retried immediately");
            }
            finally { Close(engine); }
        }
    }

    private static void StartupAndCap()
    {
        var fixture = new Fixture();
        using (ContinueEngine engine = fixture.NewEngine())
        {
            AppSettings options = Options(); options.StartupDelaySeconds = 1; options.MaxSends = 1;
            engine.Start(options);
            engine.CheckNow();
            Thread.Sleep(100);
            Assert(fixture.Calls == 0, "manual check bypassed startup delay");
            Until(delegate { return !engine.IsRunning && engine.Snapshot.SendCount == 1; }, 3000, "cap did not pause after simulation");
            engine.Start(options);
            Assert(!engine.IsRunning, "resume bypassed max count");
            engine.ResetStatistics();
            options.StartupDelaySeconds = 0;
            engine.Start(options);
            Until(delegate { return !engine.IsRunning && fixture.Calls == 2; }, 2000, "reset did not permit deliberate next simulation");
            Close(engine);
        }
    }

    private static void SubmissionPending()
    {
        foreach (bool submittedEnter in new bool[] { false, true })
        {
            var fixture = new Fixture();
            fixture.Helper = delegate(HelperRequest request, EventWaitHandle cancel, int call)
            {
                return new EngineHelperResult { Started = true, Response = new HelperResponse {
                    ReasonCode = "input-submit-pending", EventsWritten = request.Message.Length * 2 + (submittedEnter ? 2 : 0)
                } };
            };
            using (ContinueEngine engine = fixture.NewEngine())
            {
                try
                {
                    AppSettings options = Options(); options.DryRun = false; engine.Start(options);
                    Until(delegate { return engine.Snapshot.Status.Contains("待核验"); }, 2000, "pending text submission lost recovery state");
                    engine.CheckNow(); Thread.Sleep(150);
                    Assert(engine.IsRunning && engine.Snapshot.SendCount == 0 && fixture.Calls == 1 && engine.Snapshot.Status.Contains("待核验"),
                        "pending text was paused, counted or retried before the delay");
                }
                finally { Close(engine); }
            }
        }
    }

    private static void SubmissionLog()
    {
        var fixture = new Fixture();
        fixture.Helper = delegate(HelperRequest request, EventWaitHandle cancel, int call) { return FakeSent(request, "fixture"); };
        var logs = new List<string>();
        using (ContinueEngine engine = fixture.NewEngine())
        {
            engine.Log += delegate(string line) { lock (logs) logs.Add(line); };
            try
            {
                AppSettings options = Options(); options.DryRun = false; options.MaxSends = 1; engine.Start(options);
                Until(delegate { return !engine.IsRunning; }, 2000, "submitted action did not reach cap");
                bool pendingReply = false;
                lock (logs) foreach (string line in logs)
                {
                    pendingReply |= line.Contains("模型回复待确认");
                    Assert(!line.Contains("已发送一次继续指令"), "legacy success log overstates message delivery");
                }
                Assert(pendingReply && engine.Snapshot.SendCount == 1, "submission did not retain explicit reply status and count");
            }
            finally { Close(engine); }
        }
    }

    private static void SubmissionRecovery()
    {
        foreach (bool priorEnter in new bool[] { false, true }) VerifySubmissionRecovery(priorEnter);
    }

    private static void VerifySubmissionRecovery(bool priorEnter)
    {
        var fixture = new Fixture();
        int textWrites = 0, recoveries = 0;
        fixture.Helper = delegate(HelperRequest request, EventWaitHandle cancel, int call)
        {
            if (request.Operation == "probe") return Response("ready");
            if (request.Operation == "recover")
            {
                Assert(request.PendingInputStage == (priorEnter ? "enter" : "text"), "recovery lost the previous input phase");
                Interlocked.Increment(ref recoveries);
                return new EngineHelperResult { Started = true, Response = new HelperResponse {
                    ReasonCode = "sent", Sent = true, Attached = true, Readable = true, EventsWritten = priorEnter ? 0 : 2
                } };
            }
            Interlocked.Increment(ref textWrites);
            return new EngineHelperResult { Started = true, Response = new HelperResponse {
                ReasonCode = "input-submit-pending", EventsWritten = request.Message.Length * 2 + (priorEnter ? 2 : 0)
            } };
        };
        using (ContinueEngine engine = fixture.NewEngine())
        {
            try
            {
                AppSettings options = Options(); options.DryRun = false; options.MaxSends = 1; engine.Start(options);
                Until(delegate { return Volatile.Read(ref textWrites) > 0; }, 2000, "initial text was not queued");
                Thread.Sleep(100);
                Assert(engine.IsRunning && engine.Snapshot.SendCount == 0, "pending submission paused instead of monitoring");
                Until(delegate { return engine.Snapshot.SendCount == 1; }, 8500, "pending draft was not recovered");
                Assert(textWrites == 1 && recoveries == 1 && !engine.IsRunning, "recovery typed again or ignored the explicit send cap");
            }
            finally { Close(engine); }
        }
    }

    private static void RecoveryPauseAndMessageChange()
    {
        var fixture = new Fixture();
        int originalWrites = 0, revisedWrites = 0, recoveries = 0;
        fixture.Helper = delegate(HelperRequest request, EventWaitHandle cancel, int call)
        {
            if (request.Operation == "recover")
            {
                Assert(request.Message == "continue", "old recovery used an edited message");
                Interlocked.Increment(ref recoveries);
                return new EngineHelperResult { Started = true, Response = new HelperResponse {
                    ReasonCode = "input-submit-pending", InputStage = request.PendingInputStage
                } };
            }
            if (request.Message == "revised")
            { Interlocked.Increment(ref revisedWrites); return FakeSent(request, "fixture"); }
            Interlocked.Increment(ref originalWrites);
            return new EngineHelperResult { Started = true, Response = new HelperResponse {
                ReasonCode = "input-submit-pending", InputStage = "text", EventsWritten = request.Message.Length * 2
            } };
        };
        using (ContinueEngine engine = fixture.NewEngine())
        {
            try
            {
                AppSettings options = Options(); options.DryRun = false; options.MaxSends = 1; engine.Start(options);
                Until(delegate { return engine.Snapshot.Status.Contains("待核验"); }, 2500, "missing initial recovery state");
                engine.Pause(); engine.CheckNow(); Thread.Sleep(150);
                Assert(!engine.IsRunning && originalWrites == 1 && recoveries == 0, "manual pause launched recovery");
                engine.Start(options);
                Until(delegate { return recoveries == 1; }, 8500, "resume lost pending draft");
                engine.Pause(); options.Message = "revised"; engine.Start(options);
                Until(delegate { return engine.Snapshot.SendCount == 1; }, 8500, "changed message did not leave old recovery state");
                Assert(originalWrites == 1 && revisedWrites == 1 && recoveries == 1 && !engine.IsRunning,
                    "message change repeated old input or lost its explicit limit");
            }
            finally { Close(engine); }
        }
    }

    private static void ZeroWriteRecovery()
    {
        var fixture = new Fixture(); int writes = 0, recoveries = 0;
        fixture.Helper = delegate(HelperRequest request, EventWaitHandle cancel, int call)
        {
            if (request.Operation == "recover")
            {
                Assert(request.PendingInputStage == "prepare", "definite zero write became an unresolvable unknown submission");
                Interlocked.Increment(ref recoveries);
                return new EngineHelperResult { Started = true, Response = new HelperResponse { ReasonCode = "retry-ready" } };
            }
            if (Interlocked.Increment(ref writes) == 1)
                return new EngineHelperResult { Started = true, Response = new HelperResponse { ReasonCode = "write-failed", EventsWritten = 0 } };
            return FakeSent(request, "fixture");
        };
        using (ContinueEngine engine = fixture.NewEngine())
        {
            try
            {
                AppSettings options = Options(); options.DryRun = false; options.MaxSends = 1; engine.Start(options);
                Until(delegate { return engine.Snapshot.SendCount == 1; }, 14500, "zero-input failure did not resume after recheck and cooldown");
                Assert(writes == 2 && recoveries == 1 && !engine.IsRunning, "zero-input recovery duplicated a write or ignored the limit");
            }
            finally { Close(engine); }
        }
    }

    private static void TranscriptAvailability()
    {
        string path = Path.Combine(_root, "missing.jsonl");
        using (var cancel = new EventWaitHandle(false, EventResetMode.ManualReset))
        using (var monitor = new TranscriptMonitor(path))
        {
            Assert(!monitor.Observe(cancel).Available, "missing file interpreted as idle");
            File.WriteAllText(path, "");
            Assert(!monitor.Observe(cancel).Available, "empty file interpreted as activity");
            File.WriteAllText(path, "{}\n");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(-60));
            using (var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert(!monitor.Observe(cancel).Available, "locked file interpreted as idle");
            Assert(monitor.Observe(cancel).Available, "readable transcript stayed unavailable");
        }
        var fixture = new Fixture();
        using (ContinueEngine engine = fixture.NewEngine())
        {
            AppSettings options = Options(); options.IgnoreTranscript = false; options.TranscriptPath = Path.Combine(_root, "never.jsonl");
            engine.Start(options);
            Until(delegate { return engine.Snapshot.Status.IndexOf("JSONL", StringComparison.Ordinal) >= 0; }, 2000, "missing transcript status missing");
            Assert(fixture.Calls == 0 && !engine.Snapshot.QuietSeconds.HasValue, "missing transcript reached helper");
            Close(engine);
        }
    }

    private static void WatcherIndex()
    {
        string directory = Path.Combine(_root, "watcher"); Directory.CreateDirectory(directory);
        string first = Path.Combine(directory, "first.jsonl");
        File.WriteAllText(first, "{}\n"); File.SetLastWriteTimeUtc(first, DateTime.UtcNow.AddSeconds(-120));
        using (var cancel = new EventWaitHandle(false, EventResetMode.ManualReset))
        using (var monitor = new TranscriptMonitor(directory))
        {
            TranscriptObservation initial = ObserveAvailable(monitor, cancel, 3000);
            long initialTicks = initial.LatestWriteTicks;
            File.AppendAllText(first, "{}\n"); File.SetLastWriteTimeUtc(first, DateTime.UtcNow.AddSeconds(-90));
            Until(delegate { return !monitor.IsCurrentObservation(initial); }, 2000, "write did not invalidate prior observation");
            TranscriptObservation changed = null;
            Until(delegate { changed = monitor.Observe(cancel); return changed.Available && changed.LatestWriteTicks > initialTicks; }, 3000, "incremental update missing");
            string nested = Path.Combine(directory, "new-folder"); Directory.CreateDirectory(nested);
            string second = Path.Combine(nested, "second.jsonl");
            File.WriteAllText(second, "{}\n"); File.SetLastWriteTimeUtc(second, DateTime.UtcNow.AddSeconds(-60));
            long secondTicks = File.GetLastWriteTimeUtc(second).Ticks;
            Until(delegate { TranscriptObservation o = monitor.Observe(cancel); return o.Available && o.LatestWriteTicks == secondTicks; }, 4000, "new nested file missing");
            File.Delete(second);
            Until(delegate { TranscriptObservation o = monitor.Observe(cancel); return o.Available && o.LatestWriteTicks < secondTicks; }, 3000, "deleted newest cache not repaired");
            MethodInfo onError = typeof(TranscriptMonitor).GetMethod("OnError", BindingFlags.NonPublic | BindingFlags.Instance);
            onError.Invoke(monitor, new object[] { null, new ErrorEventArgs(new InternalBufferOverflowException()) });
            File.AppendAllText(first, "{}\n"); File.SetLastWriteTimeUtc(first, DateTime.UtcNow.AddSeconds(-30));
            long finalTicks = File.GetLastWriteTimeUtc(first).Ticks;
            Until(delegate { TranscriptObservation o = monitor.Observe(cancel); return o.Available && o.LatestWriteTicks == finalTicks; }, 7000, "overflow recovery did not rescan");
        }
    }

    private static void TranscriptGuard()
    {
        string path = Path.Combine(_root, "guard.jsonl");
        File.WriteAllText(path, "{}\n"); File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(-60));
        long originalTicks = File.GetLastWriteTimeUtc(path).Ticks;
        var fixture = new Fixture();
        using (ContinueEngine engine = fixture.NewEngine())
        {
            AppSettings options = Options(); options.IgnoreTranscript = false; options.TranscriptPath = path;
            engine.Start(options);
            Until(delegate { return engine.Snapshot.SendCount == 1; }, 2000, "first idle event not simulated");
            engine.Pause(); engine.Start(options); ExpireCooldown(engine); engine.CheckNow();
            Until(delegate { return engine.Snapshot.Status.IndexOf("等待新的", StringComparison.Ordinal) >= 0; }, 2000, "pause/resume lost transcript guard");
            Assert(fixture.Calls == 1, "unchanged transcript generated duplicate send");
            File.AppendAllText(path, "{}\n"); File.SetLastWriteTimeUtc(path, new DateTime(originalTicks, DateTimeKind.Utc));
            engine.CheckNow(); Thread.Sleep(150);
            Assert(fixture.Calls == 1, "preserved mtime unlocked conservative guard");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(-5));
            engine.CheckNow();
            Until(delegate { return engine.Snapshot.SendCount == 2; }, 4000, "new timestamp did not unlock next idle event");
            Close(engine);
        }
    }

    private static void Cooldown()
    {
        var fixture = new Fixture();
        using (ContinueEngine engine = fixture.NewEngine())
        {
            AppSettings options = Options();
            engine.Start(options);
            Until(delegate { return engine.Snapshot.SendCount == 1; }, 2000, "initial simulation missing");
            DateTime? last = engine.Snapshot.LastSendLocal;
            engine.Pause(); engine.Start(options); engine.CheckNow();
            Until(delegate { return engine.Snapshot.Status.IndexOf("冷却", StringComparison.Ordinal) >= 0; }, 2000, "resume skipped cooldown");
            Assert(fixture.Calls == 1 && engine.Snapshot.SendCount == 1 && engine.Snapshot.LastSendLocal == last, "statistics reset on resume");
            bool resetRejected = false;
            try { engine.ResetStatistics(); } catch (InvalidOperationException) { resetRejected = true; }
            Assert(resetRejected, "running reset was accepted");
            ExpireCooldown(engine); engine.CheckNow();
            Until(delegate { return engine.Snapshot.SendCount == 2; }, 2000, "expired cooldown stayed blocked");
            Close(engine);
        }
    }

    private static void AutoBinding()
    {
        var fixture = new Fixture(); fixture.SetTargets(Target(101, 1001), Target(202, 2002));
        using (ContinueEngine engine = fixture.NewEngine())
        {
            AppSettings options = Options(); engine.Start(options);
            Until(delegate { return engine.Snapshot.Status.IndexOf("2 个", StringComparison.Ordinal) >= 0; }, 2000, "multiple targets were not rejected");
            Assert(fixture.Calls == 0, "ambiguous target reached helper");
            fixture.SetTargets(Target(101, 1001)); engine.CheckNow();
            Until(delegate { return engine.Snapshot.SendCount == 1; }, 2000, "unique target not selected");
            fixture.SetTargets(Target(101, 1001), Target(202, 2002)); ExpireCooldown(engine); engine.CheckNow();
            Until(delegate { return engine.Snapshot.SendCount == 2; }, 2000, "bound session lost on second process appearance");
            Assert(fixture.LastPid == 101, "auto-selected another process after binding");
            fixture.SetTargets(Target(202, 2002)); engine.CheckNow();
            Until(delegate { return !engine.IsRunning; }, 2000, "exited bound target did not pause");
            engine.Start(options);
            Until(delegate { return !engine.IsRunning; }, 2000, "resume changed auto binding");
            Assert(fixture.Calls == 2, "rebound without deliberate reset");
            engine.ResetStatistics(); engine.Start(options);
            Until(delegate { return engine.Snapshot.SendCount == 1; }, 2000, "reset did not permit rebind");
            Assert(fixture.LastPid == 202, "reset retained old identity");
            Close(engine);
        }
    }

    private static void PinnedIdentity()
    {
        var fixture = new Fixture();
        using (ContinueEngine engine = fixture.NewEngine())
        {
            AppSettings options = Options(); options.PinnedPid = 101; options.PinnedStartTimeUtcTicks = 9999;
            engine.Start(options);
            Until(delegate { return !engine.IsRunning; }, 2000, "reused pinned PID accepted");
            Assert(fixture.Calls == 0, "invalid identity reached helper");
            options.PinnedStartTimeUtcTicks = 1001; engine.Start(options);
            Until(delegate { return engine.Snapshot.SendCount == 1; }, 2000, "valid pinned identity rejected");
            Close(engine);
        }
    }

    private static void MultiSessionAutoAmbiguity()
    {
        var fixture = new Fixture();
        fixture.SetTargets(Target(101, 1001), Target(202, 0));
        fixture.Helper = delegate(HelperRequest request, EventWaitHandle cancel, int call)
        {
            Assert(request.Operation == "send" && request.TargetPid == 101 && request.TargetStartTimeUtcTicks == 1001,
                "auto selection forwarded a different identity or operation");
            return FakeSent(request, "session A");
        };
        using (ContinueEngine engine = fixture.NewEngine())
        {
            try
            {
                AppSettings options = Options(); options.DryRun = false; options.MaxSends = 1;
                engine.Start(options);
                Until(delegate { return engine.Snapshot.Status.IndexOf("2 个", StringComparison.Ordinal) >= 0; }, 2500,
                    "an unreadable second identity was discarded from ambiguity");
                Assert(fixture.Calls == 0 && engine.Snapshot.TargetPid == 0, "ambiguous auto mode invoked the send helper");
                fixture.SetTargets(Target(202, 0)); engine.CheckNow();
                Until(delegate { return engine.Snapshot.Status.IndexOf("身份暂未确认", StringComparison.Ordinal) >= 0; }, 2500,
                    "unknown creation time was treated as a usable unique session");
                Assert(fixture.Calls == 0, "unknown creation time reached the send helper");
                fixture.SetTargets(Target(101, 1001)); engine.CheckNow();
                Until(delegate { return !engine.IsRunning && engine.Snapshot.SendCount == 1; }, 2500,
                    "a later unique valid identity did not complete one fake send");
                Assert(fixture.Calls == 1 && engine.Snapshot.TargetPid == 101, "auto selection sent more than once or chose B");
            }
            finally { Close(engine); }
        }
    }

    private static void MultiSessionPinnedSelection()
    {
        foreach (TargetProcess selected in new TargetProcess[] { Target(101, 1001), Target(202, 2002) })
        {
            TargetProcess expected = selected;
            var fixture = new Fixture(); fixture.SetTargets(Target(101, 1001), Target(202, 2002));
            long receivedTicks = 0;
            fixture.Helper = delegate(HelperRequest request, EventWaitHandle cancel, int call)
            {
                Assert(request.Operation == "send", "pinned positive case only probed");
                receivedTicks = request.TargetStartTimeUtcTicks;
                return FakeSent(request, "selected session");
            };
            using (ContinueEngine engine = fixture.NewEngine())
            {
                try
                {
                    AppSettings options = PinnedOptions(expected); options.MaxSends = 1;
                    engine.Start(options);
                    Until(delegate { return !engine.IsRunning && engine.Snapshot.SendCount == 1; }, 2500,
                        "explicit selection among two sessions did not reach its cap");
                    Assert(fixture.Calls == 1 && fixture.LastPid == expected.Id && receivedTicks == expected.StartTimeUtcTicks,
                        "explicit selection reached the other session or a different creation time");
                    Assert(engine.Snapshot.TargetPid == expected.Id, "selected session snapshot points elsewhere");
                }
                finally { Close(engine); }
            }
        }
    }

    private static void MultiSessionSwitchStatistics()
    {
        var fixture = new Fixture(); fixture.SetTargets(Target(101, 1001), Target(202, 2002));
        var recipients = new List<int>();
        fixture.Helper = delegate(HelperRequest request, EventWaitHandle cancel, int call)
        {
            Assert(request.Operation == "send", "switch fixture unexpectedly probed");
            lock (recipients) recipients.Add(request.TargetPid);
            return FakeSent(request, "selected session");
        };
        using (ContinueEngine engine = fixture.NewEngine())
        {
            try
            {
                AppSettings a = PinnedOptions(Target(101, 1001));
                engine.Start(a);
                Until(delegate { return engine.Snapshot.SendCount == 1; }, 2500, "session A fake send missing");
                DateTime? last = engine.Snapshot.LastSendLocal;
                engine.Pause();
                AppSettings b = PinnedOptions(Target(202, 2002)); b.MaxSends = 2;
                engine.Start(b);
                Until(delegate { return engine.Snapshot.TargetPid == 202 && engine.Snapshot.Status.IndexOf("冷却", StringComparison.Ordinal) >= 0; },
                    2500, "switching to B lost the engine-wide cooldown");
                Assert(fixture.Calls == 1 && engine.Snapshot.SendCount == 1 && engine.Snapshot.LastSendLocal == last,
                    "switching reset statistics or sent during cooldown");
                ExpireCooldown(engine); engine.CheckNow();
                Until(delegate { return !engine.IsRunning && engine.Snapshot.SendCount == 2; }, 2500,
                    "session B did not consume the remaining global allowance");
                a.MaxSends = 2; engine.Start(a);
                Assert(!engine.IsRunning && fixture.Calls == 2 && engine.Snapshot.SendCount == 2,
                    "switching target bypassed the global send cap");
                engine.ResetStatistics(); a.MaxSends = 1; engine.Start(a);
                Until(delegate { return !engine.IsRunning && engine.Snapshot.SendCount == 1; }, 2500,
                    "deliberate reset did not permit the next pinned run");
                lock (recipients)
                    Assert(recipients.Count == 3 && recipients[0] == 101 && recipients[1] == 202 && recipients[2] == 101,
                        "A/B/A target order or send count changed");
            }
            finally { Close(engine); }
        }
    }

    private static void MultiSessionPreHelperIdentity()
    {
        int validations = 0, helperCalls = 0;
        using (var engine = new ContinueEngine(Assembly.GetExecutingAssembly().Location,
            delegate { return new List<TargetProcess> { Target(101, 1001), Target(202, 2002) }; },
            delegate(TargetProcess target)
            {
                // The pinned A identity is current at selection, then changes
                // before helper dispatch. B remains a separate valid candidate.
                return Interlocked.Increment(ref validations) == 1 && target.Id == 101 && target.StartTimeUtcTicks == 1001;
            },
            delegate(HelperRequest request, EventWaitHandle cancel)
            {
                Interlocked.Increment(ref helperCalls);
                return FakeSent(request, "unexpected helper");
            }))
        {
            try
            {
                engine.Start(PinnedOptions(Target(101, 1001)));
                Until(delegate { return !engine.IsRunning; }, 2500, "changed identity did not pause before dispatch");
                Assert(validations == 2 && helperCalls == 0 && engine.Snapshot.SendCount == 0,
                    "identity was not rechecked or B was used as an automatic fallback");
            }
            finally { Close(engine); }
        }
    }

    private static void MultiSessionBoundPidReuse()
    {
        foreach (bool initiallyPinned in new bool[] { false, true })
        {
            var fixture = new Fixture(); fixture.SetTargets(Target(101, 1001));
            var identities = new List<long>();
            fixture.Helper = delegate(HelperRequest request, EventWaitHandle cancel, int call)
            {
                Assert(request.Operation == "send" && request.TargetPid == 101, "PID reuse silently selected session B");
                lock (identities) identities.Add(request.TargetStartTimeUtcTicks);
                return FakeSent(request, "session A");
            };
            using (ContinueEngine engine = fixture.NewEngine())
            {
                try
                {
                    AppSettings options = initiallyPinned ? PinnedOptions(Target(101, 1001)) : Options();
                    options.DryRun = false; engine.Start(options);
                    Until(delegate { return engine.Snapshot.SendCount == 1; }, 2500, "original A binding was not established");
                    fixture.SetTargets(Target(101, 1002), Target(202, 2002)); engine.CheckNow();
                    Until(delegate { return !engine.IsRunning; }, 2500, "reused bound PID did not pause");
                    engine.Start(options);
                    Until(delegate { return !engine.IsRunning; }, 2500, "resume silently accepted a replacement identity");
                    Assert(fixture.Calls == 1 && engine.Snapshot.SendCount == 1, "old binding retried or failed over to B");
                    engine.ResetStatistics();
                    AppSettings replacement = PinnedOptions(Target(101, 1002)); replacement.MaxSends = 1;
                    engine.Start(replacement);
                    Until(delegate { return !engine.IsRunning && engine.Snapshot.SendCount == 1; }, 2500,
                        "deliberate selection of replacement identity failed");
                    lock (identities)
                        Assert(identities.Count == 2 && identities[0] == 1001 && identities[1] == 1002,
                            "helper request creation times did not follow explicit rebinding");
                }
                finally { Close(engine); }
            }
        }
    }

    private static void MultiSessionInflightSwitch()
    {
        foreach (string reason in new string[] { "canceled", "sent", "write-partial" })
            VerifyInflightPinnedSwitch(reason);
    }

    private static void VerifyInflightPinnedSwitch(string oldReason)
    {
        string aPath = Path.Combine(_root, "switch-" + oldReason + "-A.jsonl");
        string bPath = Path.Combine(_root, "switch-" + oldReason + "-B.jsonl");
        File.WriteAllText(aPath, "{}\n"); File.WriteAllText(bPath, "{}\n");
        File.SetLastWriteTimeUtc(aPath, DateTime.UtcNow.AddMinutes(-2));
        // B is deliberately older: a leaked A transcript guard would block B.
        File.SetLastWriteTimeUtc(bPath, DateTime.UtcNow.AddMinutes(-4));
        using (var enteredA = new ManualResetEvent(false))
        using (var canceledA = new ManualResetEvent(false))
        using (var releaseA = new ManualResetEvent(false))
        using (var enteredB = new ManualResetEvent(false))
        using (var releaseB = new ManualResetEvent(false))
        {
            var fixture = new Fixture(); fixture.SetTargets(Target(101, 1001), Target(202, 2002));
            string cancelNameA = null, cancelNameB = null;
            int active = 0, peak = 0, oldPartialWarnings = 0;
            object activityGate = new object();
            fixture.Helper = delegate(HelperRequest request, EventWaitHandle cancel, int call)
            {
                int current = Interlocked.Increment(ref active);
                lock (activityGate) peak = Math.Max(peak, current);
                try
                {
                    Assert(request.Operation == "send", "in-flight switch used only a probe");
                    if (call == 1)
                    {
                        Assert(request.TargetPid == 101 && request.TargetStartTimeUtcTicks == 1001, "first helper was not A");
                        cancelNameA = request.CancelEventName; enteredA.Set();
                        if (cancel.WaitOne(5000)) canceledA.Set();
                        Assert(releaseA.WaitOne(5000), "old A helper release timed out");
                        if (oldReason == "sent") return FakeSent(request, "late session A");
                        if (oldReason == "write-partial")
                            return new EngineHelperResult { Started = true, Response = new HelperResponse { EventsWritten = 1, ReasonCode = "write-partial", Title = "late session A" } };
                        return Response("canceled");
                    }
                    Assert(call == 2 && request.TargetPid == 202 && request.TargetStartTimeUtcTicks == 2002,
                        "new helper retried A or used an unexpected identity");
                    cancelNameB = request.CancelEventName; enteredB.Set();
                    Assert(releaseB.WaitOne(5000), "new B helper release timed out");
                    return FakeSent(request, "session B");
                }
                finally { Interlocked.Decrement(ref active); }
            };
            using (ContinueEngine engine = fixture.NewEngine())
            {
                try
                {
                    engine.Log += delegate(string line)
                    {
                        if (line.IndexOf("部分按键", StringComparison.Ordinal) >= 0) Interlocked.Increment(ref oldPartialWarnings);
                    };
                    AppSettings a = PinnedOptions(Target(101, 1001)); a.IgnoreTranscript = false; a.TranscriptPath = aPath;
                    AppSettings b = PinnedOptions(Target(202, 2002)); b.IgnoreTranscript = false; b.TranscriptPath = bPath;
                    engine.Start(a); Assert(enteredA.WaitOne(2500), "in-flight A helper did not enter");
                    engine.Start(b);
                    Assert(engine.Snapshot.TargetPid == 101 && fixture.Calls == 1,
                        "Start while running silently changed the pinned session");
                    object gate = typeof(ContinueEngine).GetField("_gate", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
                    object previousRun;
                    lock (gate) previousRun = typeof(ContinueEngine).GetField("_run", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
                    engine.Pause(); Assert(canceledA.WaitOne(1000), "pausing A did not signal its helper");
                    engine.Start(b); Thread.Sleep(80);
                    Assert(fixture.Calls == 1 && !enteredB.WaitOne(0), "B overlapped A before old helper cleanup");
                    releaseA.Set();
                    Until(delegate
                    {
                        lock (gate) return !(bool)previousRun.GetType().GetField("Checking").GetValue(previousRun);
                    }, 2500, "old A evaluation did not finish");
                    Until(delegate { return engine.IsRunning && engine.Snapshot.TargetPid == 202; }, 2500,
                        "late A result stopped or replaced the selected B binding");
                    // A real late success still belongs to the global count and
                    // cooldown. Expire only the test clock, not those semantics.
                    ExpireCooldown(engine); engine.CheckNow();
                    Assert(enteredB.WaitOne(2500), "B helper was blocked by old A transcript or result state");
                    int expectedOldCount = oldReason == "sent" ? 1 : 0;
                    Assert(engine.Snapshot.SendCount == expectedOldCount && engine.IsRunning && oldPartialWarnings == 0,
                        "late A receipt corrupted B's running state or global accounting");
                    Assert(engine.Snapshot.TargetTitle != "late session A" && cancelNameA != cancelNameB,
                        "old title or cancellation identity leaked into B");
                    releaseB.Set();
                    Until(delegate { return engine.Snapshot.SendCount == expectedOldCount + 1; }, 2500,
                        "B did not complete exactly one fake send");
                    engine.Pause();
                    lock (activityGate)
                        Assert(peak == 1 && fixture.Calls == 2 && engine.Snapshot.TargetPid == 202,
                            "single-worker dispatch or A/B target isolation changed");
                }
                finally { releaseA.Set(); releaseB.Set(); Close(engine); }
            }
        }
    }

    private static void MultiSessionTranscriptScope()
    {
        string directory = Path.Combine(_root, "multiple-session-transcripts"); Directory.CreateDirectory(directory);
        string aPath = Path.Combine(directory, "session-A.jsonl");
        string bPath = Path.Combine(directory, "session-B.jsonl");
        File.WriteAllText(aPath, "{}\n"); File.WriteAllText(bPath, "{}\n");
        File.SetLastWriteTimeUtc(aPath, DateTime.UtcNow.AddMinutes(-3));
        foreach (bool exact in new bool[] { true, false })
        {
            File.SetLastWriteTimeUtc(bPath, DateTime.UtcNow);
            var fixture = new Fixture(); fixture.SetTargets(Target(101, 1001), Target(202, 2002));
            fixture.Helper = delegate(HelperRequest request, EventWaitHandle cancel, int call)
            {
                Assert(request.Operation == "send" && request.TargetPid == 101, "transcript scope changed selected process");
                return FakeSent(request, "session A");
            };
            using (ContinueEngine engine = fixture.NewEngine())
            {
                try
                {
                    AppSettings options = PinnedOptions(Target(101, 1001));
                    options.IgnoreTranscript = false; options.TranscriptPath = exact ? aPath : directory;
                    options.IdleSeconds = 30; options.MaxSends = 1;
                    engine.Start(options);
                    if (exact)
                    {
                        Until(delegate { return !engine.IsRunning && engine.Snapshot.SendCount == 1; }, 2500,
                            "an unrelated recent B JSONL delayed exact A monitoring");
                        Assert(fixture.Calls == 1 && fixture.LastPid == 101, "exact A monitoring affected another target");
                    }
                    else
                    {
                        Until(delegate { return engine.Snapshot.Status.IndexOf("仍有活动", StringComparison.Ordinal) >= 0; }, 3000,
                            "shared directory did not conservatively include B activity");
                        Assert(fixture.Calls == 0 && engine.IsRunning && engine.Snapshot.TargetPid == 101,
                            "shared activity caused a send or selected B");
                    }
                }
                finally { Close(engine); }
            }
        }
    }

    private static void MultiSessionIndependentEngines()
    {
        // This is a component fixture, not a second production GUI. No
        // InstanceChannel, real process discovery or console helper is created.
        using (var enteredA = new ManualResetEvent(false))
        using (var enteredB = new ManualResetEvent(false))
        using (var canceledA = new ManualResetEvent(false))
        using (var canceledB = new ManualResetEvent(false))
        using (var releaseB = new ManualResetEvent(false))
        {
            var fixtureA = new Fixture(); var fixtureB = new Fixture();
            fixtureA.SetTargets(Target(101, 1001), Target(202, 2002));
            fixtureB.SetTargets(Target(101, 1001), Target(202, 2002));
            string nameA = null, nameB = null;
            fixtureA.Helper = delegate(HelperRequest request, EventWaitHandle cancel, int call)
            {
                Assert(request.Operation == "send" && request.TargetPid == 101 && request.TargetStartTimeUtcTicks == 1001,
                    "engine A request was routed elsewhere");
                nameA = request.CancelEventName; enteredA.Set();
                if (cancel.WaitOne(5000)) canceledA.Set();
                return Response("canceled");
            };
            fixtureB.Helper = delegate(HelperRequest request, EventWaitHandle cancel, int call)
            {
                Assert(request.Operation == "send" && request.TargetPid == 202 && request.TargetStartTimeUtcTicks == 2002,
                    "engine B request was routed elsewhere");
                nameB = request.CancelEventName; enteredB.Set();
                int index = WaitHandle.WaitAny(new WaitHandle[] { cancel, releaseB }, 5000);
                if (index == 0) { canceledB.Set(); return Response("canceled"); }
                Assert(index == 1, "engine B fixture release timed out");
                return FakeSent(request, "session B");
            };
            using (ContinueEngine engineA = fixtureA.NewEngine())
            using (ContinueEngine engineB = fixtureB.NewEngine())
            {
                try
                {
                    AppSettings a = PinnedOptions(Target(101, 1001)); a.MaxSends = 1;
                    AppSettings b = PinnedOptions(Target(202, 2002)); b.MaxSends = 1;
                    engineA.Start(a); engineB.Start(b);
                    Assert(enteredA.WaitOne(2500) && enteredB.WaitOne(2500), "independent injected engines did not both enter");
                    Assert(nameA != nameB && engineA.Snapshot.TargetPid == 101 && engineB.Snapshot.TargetPid == 202,
                        "engines shared a cancellation name or bound identity");
                    engineA.Pause(); Assert(canceledA.WaitOne(1000), "engine A cancellation was not observed");
                    Assert(!canceledB.WaitOne(0) && engineB.IsRunning && !engineA.IsRunning,
                        "pausing A also canceled the independent B engine");
                    releaseB.Set();
                    Until(delegate { return !engineB.IsRunning && engineB.Snapshot.SendCount == 1; }, 2500,
                        "B did not complete independently after A paused");
                    Assert(engineA.Snapshot.SendCount == 0 && fixtureA.Calls == 1 && fixtureB.Calls == 1,
                        "independent counts or one-action bounds leaked between engines");
                }
                finally
                {
                    releaseB.Set(); engineA.Pause(); engineB.Pause();
                    try { Close(engineA); } finally { Close(engineB); }
                }
            }
        }
    }

    private static void VimInsertOptionForwarding()
    {
        foreach (bool requireInsert in new bool[] { true, false })
        foreach (bool dryRun in new bool[] { true, false })
        {
            bool expectedInsert = requireInsert;
            bool expectedDryRun = dryRun;
            bool? receivedInsert = null;
            string receivedOperation = null;
            var fixture = new Fixture();
            fixture.Helper = delegate(HelperRequest request, EventWaitHandle signal, int call)
            {
                receivedInsert = request.RequireVimInsert;
                receivedOperation = request.Operation;
                if (expectedDryRun) return Response("ready");
                return new EngineHelperResult
                {
                    Started = true,
                    Response = new HelperResponse
                    {
                        Sent = true,
                        EventsWritten = (request.Message.Length + 1) * 2,
                        ReasonCode = "sent"
                    }
                };
            };
            using (ContinueEngine engine = fixture.NewEngine())
            {
                try
                {
                    AppSettings options = Options();
                    options.RequireVimInsert = expectedInsert;
                    options.DryRun = expectedDryRun;
                    options.MaxSends = 1;
                    engine.Start(options);
                    // The active run must keep the value captured by Start, not this later edit.
                    options.RequireVimInsert = !expectedInsert;
                    Until(delegate { return !engine.IsRunning && engine.Snapshot.SendCount == 1; }, 2000,
                        "Vim option fixture did not finish exactly one action");
                    string operation = expectedDryRun ? "probe" : "send";
                    Assert(fixture.Calls == 1 && receivedOperation == operation && receivedInsert == expectedInsert,
                        "Vim INSERT option lost for " + operation + " (expected " + expectedInsert + ")");
                }
                finally { Close(engine); }
            }
        }
    }

    private static void CancellationSequencing()
    {
        var entered = new ManualResetEvent(false);
        var canceled = new ManualResetEvent(false);
        var release = new ManualResetEvent(false);
        var fixture = new Fixture();
        int active = 0, maxActive = 0;
        string firstName = null, secondName = null;
        fixture.Helper = delegate(HelperRequest request, EventWaitHandle signal, int call)
        {
            int current = Interlocked.Increment(ref active);
            if (current > maxActive) maxActive = current;
            try
            {
                if (call == 1)
                {
                    firstName = request.CancelEventName; entered.Set();
                    if (signal.WaitOne(3000)) canceled.Set();
                    release.WaitOne(3000);
                    return Response("canceled");
                }
                secondName = request.CancelEventName;
                return Response("ready");
            }
            finally { Interlocked.Decrement(ref active); }
        };
        using (ContinueEngine engine = fixture.NewEngine())
        {
            try
            {
                AppSettings options = Options(); engine.Start(options);
                Assert(entered.WaitOne(2000), "first helper did not enter");
                var watch = Stopwatch.StartNew(); engine.Pause();
                Assert(watch.ElapsedMilliseconds < 250 && canceled.WaitOne(1000), "Pause did not promptly signal helper");
                engine.Start(options); Thread.Sleep(100);
                Assert(fixture.Calls == 1, "resume overlapped uncleaned helper");
                release.Set();
                Until(delegate { return engine.Snapshot.SendCount == 1; }, 3000, "resumed helper not invoked");
                Assert(maxActive == 1 && firstName != secondName, "helper overlap or cancellation name reused");
            }
            finally { release.Set(); Close(engine); entered.Dispose(); canceled.Dispose(); release.Dispose(); }
        }
    }

    private static void ReplacementOptionForwarding()
    {
        foreach (bool replace in new bool[] { false, true })
        {
            bool expected = replace;
            var fixture = new Fixture();
            fixture.Helper = delegate(HelperRequest request, EventWaitHandle signal, int call)
            {
                Assert(request.ReplaceExistingInput == expected, "replacement preference was not captured by Start");
                EngineHelperResult result = FakeSent(request, "fixture");
                result.Response.ClearedExistingInput = expected;
                if (expected) result.Response.EventsWritten += 2;
                return result;
            };
            using (ContinueEngine engine = fixture.NewEngine())
            {
                try
                {
                    AppSettings options = Options(); options.DryRun = false; options.ReplaceExistingInput = expected; options.MaxSends = 1;
                    engine.Start(options); options.ReplaceExistingInput = !expected;
                    Until(delegate { return !engine.IsRunning && engine.Snapshot.SendCount == 1; }, 2000, "confirmed replacement receipt was not counted once");
                }
                finally { Close(engine); }
            }
        }
    }

    private static void LateSuccess()
    {
        var entered = new ManualResetEvent(false);
        var fixture = new Fixture();
        fixture.Helper = delegate(HelperRequest request, EventWaitHandle signal, int call)
        {
            entered.Set(); signal.WaitOne(3000);
            return new EngineHelperResult { Started = true, Response = new HelperResponse { Sent = true, EventsWritten = (request.Message.Length + 1) * 2, ReasonCode = "sent" } };
        };
        using (ContinueEngine engine = fixture.NewEngine())
        {
            AppSettings options = Options(); options.DryRun = false;
            engine.Start(options); Assert(entered.WaitOne(2000), "helper did not enter"); engine.Pause();
            Until(delegate { return engine.Snapshot.SendCount == 1; }, 2000, "late sent receipt not counted");
            Assert(!engine.IsRunning, "late response resumed paused engine");
            engine.Start(options); engine.CheckNow();
            Until(delegate { return engine.Snapshot.Status.IndexOf("冷却", StringComparison.Ordinal) >= 0; }, 2000, "late receipt lost cooldown");
            Assert(fixture.Calls == 1, "late response duplicated action");
            Close(engine); entered.Dispose();
        }
    }

    private static void LatePartial()
    {
        var entered = new ManualResetEvent(false); var release = new ManualResetEvent(false);
        var fixture = new Fixture();
        fixture.Helper = delegate(HelperRequest request, EventWaitHandle signal, int call)
        {
            entered.Set(); signal.WaitOne(3000); release.WaitOne(3000);
            return new EngineHelperResult { Started = true, Response = new HelperResponse { EventsWritten = 1, ReasonCode = "write-partial" } };
        };
        using (ContinueEngine engine = fixture.NewEngine())
        {
            try
            {
                AppSettings options = Options(); options.DryRun = false;
                engine.Start(options); Assert(entered.WaitOne(2000), "helper did not enter");
                engine.Pause(); engine.Start(options); release.Set();
                Until(delegate { return engine.Snapshot.Status.Contains("待核验"); }, 2000, "late partial did not schedule recovery");
                Assert(engine.IsRunning && fixture.Calls == 1 && engine.Snapshot.SendCount == 0, "partial paused, counted or immediately retried");
            }
            finally { release.Set(); Close(engine); entered.Dispose(); release.Dispose(); }
        }
    }

    private static void TerminalHelperFaults()
    {
        var fixture = new Fixture();
        fixture.Helper = delegate(HelperRequest request, EventWaitHandle signal, int call)
        {
            signal.Set(); return new EngineHelperResult { Started = true, FailureCode = "timeout" };
        };
        using (ContinueEngine engine = fixture.NewEngine())
        {
            AppSettings options = Options(); options.DryRun = false; engine.Start(options);
            Until(delegate { return engine.Snapshot.Status.Contains("待核验"); }, 2000, "timed-out input lost recovery state");
            Thread.Sleep(100);
            Assert(engine.IsRunning && fixture.Calls == 1 && engine.Snapshot.SendCount == 0, "timeout paused, counted or immediately rewrote input");
            Close(engine);
        }
        fixture = new Fixture();
        fixture.Helper = delegate(HelperRequest request, EventWaitHandle signal, int call) { return Response("unexpected-structure"); };
        using (ContinueEngine engine = fixture.NewEngine())
        {
            engine.Start(Options());
            Until(delegate { return fixture.Calls > 0; }, 2000, "malformed response was not checked");
            Until(delegate { return fixture.Calls > 1; }, 2500, "read-only malformed response did not retry");
            Assert(engine.IsRunning && engine.Snapshot.SendCount == 0, "malformed response paused or counted as success");
            Close(engine);
        }
    }

    private static void ConfirmedTimeoutReceipt()
    {
        var fixture = new Fixture();
        fixture.Helper = delegate(HelperRequest request, EventWaitHandle signal, int call)
        {
            EngineHelperResult result = FakeSent(request, "fixture");
            result.FailureCode = "timeout";
            return result;
        };
        using (ContinueEngine engine = fixture.NewEngine())
        {
            try
            {
                AppSettings options = Options(); options.DryRun = false;
                engine.Start(options);
                Until(delegate { return engine.Snapshot.SendCount == 1; }, 2000, "confirmed receipt was not counted");
                Thread.Sleep(100);
                Assert(engine.IsRunning, "a confirmed send was paused only because the helper exited slowly");
                engine.CheckNow(); Thread.Sleep(100);
                Assert(fixture.Calls == 1, "confirmed timeout receipt lost its cooldown");
            }
            finally { Close(engine); }
        }
    }

    private static void RecoverableProbeTimeout()
    {
        var fixture = new Fixture();
        fixture.Helper = delegate(HelperRequest request, EventWaitHandle signal, int call)
        {
            return call == 1 ? new EngineHelperResult { Started = true, FailureCode = "timeout" } : Response("ready");
        };
        using (ContinueEngine engine = fixture.NewEngine())
        {
            try
            {
                engine.Start(Options());
                Until(delegate { return fixture.Calls == 1; }, 2000, "probe fixture never ran");
                Thread.Sleep(100);
                Assert(engine.IsRunning, "a read-only probe timeout stopped the monitoring generation");
                engine.CheckNow();
                Until(delegate { return engine.Snapshot.SendCount == 1; }, 2000, "probe did not recover on the next check");
            }
            finally { Close(engine); }
        }
    }

    private static void PausedLatePartial()
    {
        VerifyPausedPartial(false);
        VerifyPausedPartial(true);
    }

    private static void VerifyPausedPartial(bool reset)
    {
        var entered = new ManualResetEvent(false); var release = new ManualResetEvent(false);
        var fixture = new Fixture();
        int warningLogged = 0;
        fixture.Helper = delegate(HelperRequest request, EventWaitHandle signal, int call)
        {
            entered.Set(); signal.WaitOne(3000); release.WaitOne(3000);
            return new EngineHelperResult { Started = true, Response = new HelperResponse { EventsWritten = 1, ReasonCode = "write-partial" } };
        };
        using (ContinueEngine engine = fixture.NewEngine())
        {
            try
            {
                engine.Log += delegate(string line)
                {
                    if (line.IndexOf("保留上次输入", StringComparison.Ordinal) >= 0) Interlocked.Exchange(ref warningLogged, 1);
                };
                AppSettings options = Options(); options.DryRun = false;
                engine.Start(options); Assert(entered.WaitOne(2000), "helper did not enter");
                object previousRun = typeof(ContinueEngine).GetField("_run", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
                engine.Pause();
                if (reset) engine.ResetStatistics();
                release.Set();
                if (!reset)
                {
                    Until(delegate { return engine.Snapshot.Status.IndexOf("待核验", StringComparison.Ordinal) >= 0 && warningLogged == 1; }, 2000,
                        "late partial warning disappeared behind manual pause");
                    Assert(!engine.IsRunning && engine.Snapshot.SendCount == 0, "late warning changed pause or count");
                }
                if (reset)
                {
                    object gate = typeof(ContinueEngine).GetField("_gate", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
                    Until(delegate
                    {
                        lock (gate) return !(bool)previousRun.GetType().GetField("Checking").GetValue(previousRun);
                    }, 2000, "old helper did not finish after reset");
                    Assert(engine.Snapshot.Status.IndexOf("已重置", StringComparison.Ordinal) >= 0 && warningLogged == 0 && engine.Snapshot.SendCount == 0,
                        "old partial receipt crossed explicit reset epoch");
                }
                Close(engine);
                Assert(fixture.Calls == 1, "paused partial response retried");
            }
            finally { release.Set(); Close(engine); entered.Dispose(); release.Dispose(); }
        }
    }

    private static void PrivateLogs()
    {
        const string secret = "ENGINE_FIXTURE_PRIVATE_DRAFT";
        var fixture = new Fixture();
        fixture.Helper = delegate(HelperRequest request, EventWaitHandle signal, int call)
        {
            return new EngineHelperResult { Started = true, Response = new HelperResponse { ReasonCode = "draft-present", InputText = secret, Detail = secret, Title = secret } };
        };
        var logs = new List<string>();
        using (ContinueEngine engine = fixture.NewEngine())
        {
            engine.Log += delegate(string line) { lock (logs) logs.Add(line); };
            engine.Start(Options());
            Until(delegate { return engine.Snapshot.Status.IndexOf("草稿", StringComparison.Ordinal) >= 0; }, 2000, "draft status missing");
            Close(engine);
            lock (logs) foreach (string line in logs) Assert(line.IndexOf(secret, StringComparison.Ordinal) < 0, "private text appeared in log");
        }
    }

    private static AppSettings Options()
    {
        return new AppSettings { Message = "continue", IdleSeconds = 1, CooldownSeconds = 5, CheckIntervalSeconds = 1,
            StartupDelaySeconds = 0, IgnoreTranscript = true, RequireIdleTitle = true, DryRun = true };
    }
    private static AppSettings PinnedOptions(TargetProcess target)
    {
        AppSettings options = Options(); options.DryRun = false;
        options.PinnedPid = target.Id; options.PinnedStartTimeUtcTicks = target.StartTimeUtcTicks;
        return options;
    }
    private static EngineHelperResult FakeSent(HelperRequest request, string title)
    {
        // Receipt only: this delegate never submits native input events.
        return new EngineHelperResult { Started = true, Response = new HelperResponse
        {
            Sent = true, EventsWritten = (request.Message.Length + 1) * 2, ReasonCode = "sent", Title = title
        } };
    }
    private static TargetProcess Target(int id, long start) { return new TargetProcess { Id = id, StartTimeUtcTicks = start, Title = "fixture" }; }
    private static EngineHelperResult Response(string reason)
    {
        return new EngineHelperResult { Started = true, Response = new HelperResponse { ReasonCode = reason, Attached = true, Readable = true, InputRecognized = true, IsIdle = true, ActivitySignature = new string('a', 64) } };
    }
    private static TranscriptObservation ObserveAvailable(TranscriptMonitor monitor, EventWaitHandle cancel, int timeout)
    {
        TranscriptObservation result = null;
        Until(delegate { result = monitor.Observe(cancel); return result.Available; }, timeout, "transcript never became available");
        return result;
    }
    private static void ExpireCooldown(ContinueEngine engine)
    {
        object gate = typeof(ContinueEngine).GetField("_gate", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
        lock (gate)
            typeof(ContinueEngine).GetField("_cooldownStamp", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(engine, (long?)(Stopwatch.GetTimestamp() - Stopwatch.Frequency * 10L));
    }
    private static void Close(ContinueEngine engine)
    {
        engine.Dispose();
        var thread = (Thread)typeof(ContinueEngine).GetField("_worker", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(engine);
        Assert(thread.Join(4000), "engine worker did not clean up after disposal");
    }
    private static void Until(Func<bool> test, int milliseconds, string error)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < milliseconds)
        {
            if (test()) return;
            Thread.Sleep(20);
        }
        Assert(test(), error);
    }
    private static void Assert(bool condition, string error) { if (!condition) throw new InvalidOperationException(error); }

    private sealed class Fixture
    {
        private readonly object _gate = new object();
        private List<TargetProcess> _targets = new List<TargetProcess> { Target(101, 1001) };
        public int Calls;
        public int LastPid;
        public Func<HelperRequest, EventWaitHandle, int, EngineHelperResult> Helper;
        public void SetTargets(params TargetProcess[] targets) { lock (_gate) _targets = new List<TargetProcess>(targets); }
        public ContinueEngine NewEngine()
        {
            return new ContinueEngine(Assembly.GetExecutingAssembly().Location,
                delegate { lock (_gate) return new List<TargetProcess>(_targets); },
                delegate(TargetProcess target)
                {
                    lock (_gate) foreach (TargetProcess item in _targets)
                        if (item.Id == target.Id && item.StartTimeUtcTicks == target.StartTimeUtcTicks) return true;
                    return false;
                },
                delegate(HelperRequest request, EventWaitHandle cancel)
                {
                    LastPid = request.TargetPid;
                    int call = Interlocked.Increment(ref Calls);
                    return Helper == null ? Response("ready") : Helper(request, cancel, call);
                });
        }
    }
}
