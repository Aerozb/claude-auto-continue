using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using AutoContinueApp;

public static class MultiSessionEngineTests
{
    private static readonly List<string> Results = new List<string>();
    public static int Run(string path)
    {
        Results.Clear();
        int failures = 0;
        Test("product scheduler sends independently to both selected identities", ParallelSessions, ref failures);
        Test("one blocked probe does not stall another session", IndependentWorkers, ref failures);
        Test("one uncertain send recovers without pausing either selected session", IsolatedFailure, ref failures);
        Test("counts and limits survive deselection and identity reuse", IdentityStatistics, ref failures);
        Test("response guard survives pause and ignores global JSONL", ResponseGuard, ref failures);
        Test("snapshot session list is detached from scheduler", SnapshotIsolation, ref failures);
        Test("draft-clear viewport reflow does not unlock another send", ReplacementReflowGuard, ref failures);
        Test("live blank title never falls back to stale saved title", LiveBlankTitle, ref failures);
        Test("force option reaches each independent probe and send", ForceAcrossSessions, ref failures);
        Test("live titles update without changing identity or counts", LiveTitleRefresh, ref failures);
        Test("forced mode transition reflow does not unlock next send", ForceModeReflowGuard, ref failures);
        Results.Add("TOTAL failures=" + failures + "; native sends=0");
        if (path != null) File.WriteAllLines(path, Results.ToArray(), new UTF8Encoding(false));
        else foreach (string line in Results) Console.WriteLine(line);
        return failures;
    }
    private static void Test(string name, Action action, ref int failures)
    {
        try { action(); Results.Add("PASS " + name); }
        catch (Exception ex) { failures++; Results.Add("FAIL " + name + ": " + ex); }
    }
    private static void ParallelSessions()
    {
        var fixture = new Fixture();
        using (MultiSessionEngine engine = fixture.Create())
        {
            try
            {
                AppSettings options = Options(101, 202); options.MaxSends = 1;
                engine.Start(options);
                Until(delegate { return !engine.IsRunning && engine.Snapshot.SendCount == 2; }, 4500, "both selected sessions did not reach their own cap");
                Assert(fixture.Sends(101) == 1 && fixture.Sends(202) == 1 && fixture.Sends(303) == 0, "selected identities were crossed or unselected session received input");
                Assert(engine.Snapshot.Sessions.Count == 2, "per-session snapshots absent");
            }
            finally { Close(engine); }
        }
    }
    private static void LiveBlankTitle()
    {
        var fixture = new Fixture(); int calls = 0;
        using (MultiSessionEngine engine = fixture.Create(delegate(HelperRequest request, EventWaitHandle cancel)
        {
            EngineHelperResult result = fixture.Reply(request);
            result.Response.ReasonCode = "draft-present"; result.Response.Title = "";
            Interlocked.Increment(ref calls); return result;
        }))
        {
            try
            {
                engine.Start(Options(101, 202));
                Until(delegate { return calls >= 2; }, 2000, "title probes never ran");
                Thread.Sleep(100);
                Assert(Session(engine, 101).TargetTitle == "" && Session(engine, 202).TargetTitle == "", "blank live titles were overwritten by saved target titles");
            }
            finally { Close(engine); }
        }
    }
    private static void ForceAcrossSessions()
    {
        var fixture = new Fixture(); int probes = 0, sends = 0;
        using (MultiSessionEngine engine = fixture.Create(delegate(HelperRequest request, EventWaitHandle cancel)
        {
            Assert(request.ForceReplaceInput, "force flag was missing from independent request");
            if (request.Operation == "probe") Interlocked.Increment(ref probes); else Interlocked.Increment(ref sends);
            return fixture.Reply(request);
        }))
        {
            try
            {
                AppSettings options = Options(101, 202); options.ForceReplaceInput = true; options.MaxSends = 1;
                engine.Start(options); options.ForceReplaceInput = false;
                Until(delegate { return !engine.IsRunning && engine.Snapshot.SendCount == 2; }, 4500, "forced sessions did not both complete");
                Assert(probes >= 4 && sends == 2, "expected probes and sends missing");
            }
            finally { Close(engine); }
        }
    }
    private static void LiveTitleRefresh()
    {
        var fixture = new Fixture(); string title = "第一标题";
        using (MultiSessionEngine engine = fixture.Create(delegate(HelperRequest request, EventWaitHandle cancel)
        {
            EngineHelperResult result = fixture.Reply(request); result.Response.Title = title; return result;
        }))
        {
            try
            {
                engine.Start(Options(101, 202));
                Until(delegate { return engine.Snapshot.SendCount == 2; }, 4500, "initial round missing");
                title = "最新标题"; engine.CheckNow();
                Until(delegate { return Session(engine, 101).TargetTitle == title && Session(engine, 202).TargetTitle == title; }, 2000, "live probe title did not refresh");
                Assert(Session(engine, 101).TargetStartTimeUtcTicks == 1010 && Session(engine, 202).TargetStartTimeUtcTicks == 2020 && engine.Snapshot.SendCount == 2, "title refresh changed identities or statistics");
                title = null; engine.CheckNow(); Thread.Sleep(150);
                Assert(Session(engine, 101).TargetTitle == "最新标题", "unread title erased last observation");
            }
            finally { Close(engine); }
        }
    }
    private static void IndependentWorkers()
    {
        var fixture = new Fixture();
        using (var entered = new ManualResetEvent(false))
        using (var release = new ManualResetEvent(false))
        using (MultiSessionEngine engine = fixture.Create(delegate(HelperRequest request, EventWaitHandle cancel)
        {
            if (request.TargetPid == 101 && request.Operation == "probe") { entered.Set(); WaitHandle.WaitAny(new WaitHandle[] { release, cancel }, 5000); }
            return fixture.Reply(request);
        }))
        {
            try
            {
                AppSettings options = Options(101, 202); options.MaxSends = 1;
                engine.Start(options);
                Assert(entered.WaitOne(1500), "blocked fixture never entered");
                Until(delegate { return fixture.Sends(202) == 1; }, 4000, "second session waited behind first worker");
                Assert(fixture.Sends(101) == 0, "blocked session sent prematurely");
            }
            finally { release.Set(); Close(engine); }
        }
    }
    private static void IsolatedFailure()
    {
        var fixture = new Fixture();
        int initialAttempts = 0, recoveryAttempts = 0;
        using (MultiSessionEngine engine = fixture.Create(delegate(HelperRequest request, EventWaitHandle cancel)
        {
            if (request.TargetPid == 101 && request.Operation == "send")
            { Interlocked.Increment(ref initialAttempts); return new EngineHelperResult { Started = true, FailureCode = "timeout" }; }
            if (request.TargetPid == 101 && request.Operation == "recover")
            {
                Interlocked.Increment(ref recoveryAttempts);
                return new EngineHelperResult { Started = true, Response = new HelperResponse { ReasonCode = "input-submit-pending", InputStage = "unknown" } };
            }
            return fixture.Reply(request);
        }))
        {
            try
            {
                engine.Start(Options(101, 202));
                Until(delegate { return fixture.Sends(202) == 1 && Session(engine, 101).Status.Contains("待核验"); }, 4500, "pending session not isolated");
                Assert(engine.IsRunning && Session(engine, 202).Running && Session(engine, 101).Running, "one timeout paused a session");
                Until(delegate { return recoveryAttempts > 0; }, 7500, "uncertain session did not recheck");
                Assert(initialAttempts == 1 && Session(engine, 101).SendCount == 0 && fixture.Sends(202) == 1 && fixture.Sends(303) == 0,
                    "recovery typed again, counted an unknown receipt, duplicated B or touched unselected C");
            }
            finally { Close(engine); }
        }
    }
    private static void IdentityStatistics()
    {
        var fixture = new Fixture();
        using (MultiSessionEngine engine = fixture.Create())
        {
            try
            {
                AppSettings first = Options(101, 202); first.MaxSends = 1;
                engine.Start(first); Until(delegate { return engine.Snapshot.SendCount == 2 && !engine.IsRunning; }, 4500, "first round failed");
                AppSettings second = Options(202, 303); second.MaxSends = 1;
                engine.Start(second); Until(delegate { return engine.Snapshot.SendCount == 2 && !engine.IsRunning; }, 4500, "new identity was incorrectly at old identity's cap");
                Assert(fixture.Sends(101) == 1 && fixture.Sends(202) == 1 && fixture.Sends(303) == 1, "deselection lost per-identity counts");
                engine.Start(first); Assert(!engine.IsRunning && engine.Snapshot.SendCount == 2, "reselection bypassed previous cap");
                engine.ResetStatistics(); Assert(engine.Snapshot.SendCount == 0, "reset did not clear selected counts");
            }
            finally { Close(engine); }
        }
    }
    private static void ResponseGuard()
    {
        var fixture = new Fixture();
        using (MultiSessionEngine engine = fixture.Create())
        {
            try
            {
                AppSettings options = Options(101, 202); options.IgnoreTranscript = false;
                options.TranscriptPath = Path.Combine(Path.GetTempPath(), "not-a-real-session-" + Guid.NewGuid().ToString("N") + ".jsonl");
                engine.Start(options); Until(delegate { return engine.Snapshot.SendCount == 2; }, 4500, "multi-select depended on unrelated JSONL");
                engine.Pause(); engine.Start(options); engine.CheckNow();
                Until(delegate { return Session(engine, 101).Status.Contains("新的响应") && Session(engine, 202).Status.Contains("新的响应"); }, 2000, "pause lost per-session response guard");
                Assert(fixture.Sends(101) == 1 && fixture.Sends(202) == 1, "unchanged response repeated send");
                fixture.SignatureA = "changed-output-a";
                Thread.Sleep(1100); engine.CheckNow(); Thread.Sleep(1100); engine.CheckNow();
                Assert(Session(engine, 202).Status.Contains("新的响应"), "A output released B response guard");
            }
            finally { Close(engine); }
        }
    }
    private static void SnapshotIsolation()
    {
        var fixture = new Fixture();
        using (MultiSessionEngine engine = fixture.Create())
        {
            try
            {
                AppSettings options = Options(101, 202); options.StartupDelaySeconds = 10;
                engine.Start(options); options.SelectedTargets[0].Id = 999;
                EngineSnapshot snapshot = engine.Snapshot; snapshot.Sessions[0].Status = "changed"; snapshot.Sessions.Clear();
                Assert(engine.Snapshot.Sessions.Count == 2 && Session(engine, 101).Status != "changed", "snapshot or selected targets escaped by reference");
                engine.Pause(); Assert(!engine.IsRunning, "global pause left a session running");
            }
            finally { Close(engine); }
        }
    }

    private static void ReplacementReflowGuard()
    {
        var fixture = new Fixture();
        using (MultiSessionEngine engine = fixture.Create(delegate(HelperRequest request, EventWaitHandle cancel)
        {
            EngineHelperResult result = fixture.Reply(request);
            if (request.Operation == "send" && request.TargetPid == 101)
            {
                fixture.SignatureA = "same-response-reflowed-after-draft-clear";
                result.Response.ActivitySignature = fixture.SignatureA;
                result.Response.ClearedExistingInput = true;
                result.Response.EventsWritten += 2;
            }
            return result;
        }))
        {
            try
            {
                AppSettings options = Options(101, 202); options.ReplaceExistingInput = true;
                engine.Start(options);
                Until(delegate { return engine.Snapshot.SendCount == 2; }, 4500, "initial replacement round did not complete");
                engine.CheckNow();
                Until(delegate { return Session(engine, 101).Status.Contains("新的响应"); }, 2500, "reflow after draft clear was incorrectly treated as new response");
                Assert(fixture.Sends(101) == 1, "draft replacement repeated before a new reply");
            }
            finally { Close(engine); }
        }
    }
    private static void ForceModeReflowGuard()
    {
        var fixture = new Fixture();
        using (MultiSessionEngine engine = fixture.Create(delegate(HelperRequest request, EventWaitHandle cancel)
        {
            EngineHelperResult result = fixture.Reply(request);
            if (request.Operation == "send" && request.TargetPid == 101)
            {
                fixture.SignatureA = "same-response-reflowed-after-mode-switch";
                result.Response.ActivitySignature = fixture.SignatureA;
                result.Response.ModeSwitchEvents = 2; result.Response.EventsWritten += 2;
            }
            return result;
        }))
        {
            try
            {
                AppSettings options = Options(101, 202); options.ForceReplaceInput = true; engine.Start(options);
                Until(delegate { return engine.Snapshot.SendCount == 2; }, 4500, "initial force mode round missing");
                engine.CheckNow();
                Until(delegate { return Session(engine, 101).Status.Contains("新的响应"); }, 2500, "mode switch reflow incorrectly unlocked next response");
                Assert(fixture.Sends(101) == 1, "mode transition retriggered send");
            }
            finally { Close(engine); }
        }
    }
    private static AppSettings Options(params int[] ids)
    {
        var result = new AppSettings { DryRun = false, IgnoreTranscript = true, StartupDelaySeconds = 0, IdleSeconds = 1, CheckIntervalSeconds = 1, CooldownSeconds = 5 };
        foreach (int id in ids) result.SelectedTargets.Add(new TargetProcess { Id = id, StartTimeUtcTicks = id * 10L, Title = "fixture " + id });
        return result;
    }
    private static SessionSnapshot Session(MultiSessionEngine engine, int id)
    {
        foreach (SessionSnapshot session in engine.Snapshot.Sessions) if (session.TargetPid == id) return session;
        throw new InvalidOperationException("Missing session " + id);
    }
    private static void Close(MultiSessionEngine engine) { engine.Dispose(); Assert(engine.WaitForShutdown(4000), "scheduler did not clean up workers"); }
    private static void Until(Func<bool> check, int timeout, string message)
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < timeout) { if (check()) return; Thread.Sleep(20); }
        Assert(check(), message);
    }
    private static void Assert(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private sealed class Fixture
    {
        private readonly object gate = new object();
        private readonly Dictionary<int, int> sends = new Dictionary<int, int>();
        public string SignatureA = "output-a";
        public int Sends(int pid) { lock (gate) { int value; return sends.TryGetValue(pid, out value) ? value : 0; } }
        public MultiSessionEngine Create(Func<HelperRequest, EventWaitHandle, EngineHelperResult> helper = null)
        {
            return new MultiSessionEngine(delegate
            {
                return new ContinueEngine(Assembly.GetExecutingAssembly().Location,
                    delegate { return new List<TargetProcess>(); },
                    delegate(TargetProcess target) { return target.Id > 0 && target.StartTimeUtcTicks == target.Id * 10L; },
                    delegate(HelperRequest request, EventWaitHandle cancel) { return helper == null ? Reply(request) : helper(request, cancel); });
            });
        }
        public EngineHelperResult Reply(HelperRequest request)
        {
            string signature = request.TargetPid == 101 ? SignatureA : "output-" + request.TargetPid;
            bool send = request.Operation == "send";
            if (send)
            {
                Assert(request.ExpectedActivitySignature == signature, "send request omitted or mixed per-session signature");
                lock (gate) { int count; sends.TryGetValue(request.TargetPid, out count); sends[request.TargetPid] = count + 1; }
            }
            return new EngineHelperResult
            {
                Started = true,
                Response = new HelperResponse { ReasonCode = send ? "sent" : "ready", Sent = send, EventsWritten = send ? (request.Message.Length + 1) * 2 : 0,
                    Attached = true, Readable = true, InputRecognized = true, IsIdle = true, Title = "fixture", ActivitySignature = signature }
            };
        }
    }
}
