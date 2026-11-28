using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using AutoContinueApp;

// 真实子进程和文件锁，但只生成回执，绝不调用控制台输入 API。
public static class HelperTransportTests
{
    private const string Prefix = "__receipt_fixture:";
    public static bool HandleFixture(string requestPath, string responsePath)
    {
        HelperRequest request = new JavaScriptSerializer().Deserialize<HelperRequest>(File.ReadAllText(requestPath));
        if (request == null || !request.Message.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        string[] parts = request.Message.Substring(Prefix.Length).Split(new char[] { '|' }, 2);
        string mode = parts[0], state = parts[1];
        if (request.Operation == "recover")
        {
            File.WriteAllText(state + ".recovery", request.PendingInputStage);
            File.WriteAllText(responsePath, new JavaScriptSerializer().Serialize(new HelperResponse {
                ReasonCode = "input-submit-pending", InputStage = request.PendingInputStage, Attached = true, Readable = true
            }));
            return true;
        }
        if (request.Operation == "probe")
        {
            File.WriteAllText(responsePath, new JavaScriptSerializer().Serialize(new HelperResponse
            {
                ReasonCode = "ready", Attached = true, Readable = true, InputRecognized = true,
                IsIdle = true, ActivitySignature = new string('a', 64)
            }));
            return true;
        }
        int calls = File.Exists(state) ? Int32.Parse(File.ReadAllText(state)) + 1 : 1;
        File.WriteAllText(state, calls.ToString());
        string marker = responsePath + ".input-attempt";
        File.WriteAllText(marker + ".started", "v1", new UTF8Encoding(false));
        if (mode == "cancel-before-input")
        {
            using (EventWaitHandle cancel = EventWaitHandle.OpenExisting(request.CancelEventName)) cancel.WaitOne(5000);
            return true;
        }
        if ((mode == "no-input" || mode == "no-input-force") && calls == 1) return true;
        File.WriteAllText(marker, "v1", new UTF8Encoding(false));
        if (mode == "lost-after-input") return true;
        var response = new HelperResponse { Sent = true, ReasonCode = "sent", EventsWritten = (request.Message.Length + 1) * 2 };
        string json = new JavaScriptSerializer().Serialize(response);
        if (mode == "lock")
        {
            using (var held = new FileStream(responsePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                byte[] bytes = Encoding.UTF8.GetBytes(json); held.Write(bytes, 0, bytes.Length); held.Flush(true);
                Thread.Sleep(350);
            }
        }
        else if (mode == "partial")
        {
            File.WriteAllText(responsePath, "{\"Sent\":"); Thread.Sleep(200);
            File.WriteAllText(responsePath, json);
        }
        else File.WriteAllText(responsePath, json);
        return true;
    }

    public static int Run(string reportPath)
    {
        var lines = new List<string>(); int failures = 0;
        string root = Path.Combine(Path.GetTempPath(), "AutoContinue-Transport-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            foreach (string mode in new string[] { "lock", "partial", "no-input", "no-input-force", "lost-after-input" })
            {
                try { RunProcessCase(root, mode); lines.Add("PASS real helper transport " + mode); }
                catch (Exception ex) { failures++; lines.Add("FAIL real helper transport " + mode + ": " + ex); }
            }
            try { ReaderCases(root); lines.Add("PASS bounded reader handles missing, locked, malformed, oversized and valid Unicode receipts"); }
            catch (Exception ex) { failures++; lines.Add("FAIL bounded reader: " + ex); }
            try { EvidenceCases(root); lines.Add("PASS no-input proof requires started protocol and absent attempt entry"); }
            catch (Exception ex) { failures++; lines.Add("FAIL evidence: " + ex); }
            try { CancelBeforeInput(root); lines.Add("PASS cancellation never restarts a zero-input operation"); }
            catch (Exception ex) { failures++; lines.Add("FAIL cancellation: " + ex); }
        }
        finally
        {
            if (Path.GetDirectoryName(Path.GetFullPath(root)) != Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)) throw new InvalidOperationException("cleanup boundary");
            Directory.Delete(root, true);
        }
        lines.Add("TOTAL transport groups=8; failures=" + failures + "; native sends=0");
        File.WriteAllLines(reportPath, lines.ToArray(), new UTF8Encoding(false));
        return failures;
    }

    private static void RunProcessCase(string root, string mode)
    {
        string state = Path.Combine(root, mode + ".state");
        var target = new TargetProcess { Id = 123, StartTimeUtcTicks = 1234 };
        var logs = new List<string>();
        using (var engine = new ContinueEngine(Assembly.GetExecutingAssembly().Location,
            delegate { return new List<TargetProcess> { target }; }, delegate { return true; }, null))
        {
            engine.Log += delegate(string line) { lock (logs) logs.Add(line); };
            try
            {
                engine.Start(new AppSettings { Message = Prefix + mode + "|" + state, IgnoreTranscript = true,
                    DryRun = false, ForceReplaceInput = mode == "no-input-force", MaxSends = 1, IdleSeconds = 1, CooldownSeconds = 5,
                    CheckIntervalSeconds = 1, StartupDelaySeconds = 0 });
                if (mode == "lost-after-input")
                {
                    Wait(delegate { return File.Exists(state + ".recovery"); }, 11500);
                    Assert(engine.IsRunning && File.ReadAllText(state + ".recovery") == "unknown", "lost receipt did not use read-before-write recovery");
                }
                else Wait(delegate { return !engine.IsRunning; }, 9500);
                Assert(engine.Snapshot.SendCount == (mode == "lost-after-input" ? 0 : 1), "unexpected action count: " + engine.Snapshot.Status);
                Assert(Int32.Parse(File.ReadAllText(state)) == (mode.StartsWith("no-input", StringComparison.Ordinal) ? 2 : 1), "helper was duplicated or not retried");
                lock (logs)
                {
                    string all = String.Join("\n", logs.ToArray());
                    Assert(!all.Contains(state) && !all.Contains(Prefix), "request details leaked into diagnostic logs");
                    if (mode == "lost-after-input") Assert(all.Contains("助手回执诊断") && all.Contains("response-missing"), "missing categorized diagnostic");
                    if (mode.StartsWith("no-input", StringComparison.Ordinal)) Assert(all.Contains("未写入按键"), "zero-input retry was not explained");
                }
            }
            finally { engine.Dispose(); Assert(engine.WaitForShutdown(4000), "worker leaked"); }
        }
    }

    private static void ReaderCases(string root)
    {
        string path = Path.Combine(root, "reader.json"), issue;
        Assert(ContinueEngine.ReadHelperResponse(path, out issue) == null && issue == "response-missing", "missing");
        File.WriteAllText(path, "{");
        using (var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert(ContinueEngine.ReadHelperResponse(path, out issue) == null && issue == "response-io", "lock");
        Assert(ContinueEngine.ReadHelperResponse(path, out issue) == null && issue == "response-json", "malformed");
        File.WriteAllText(path, new string('a', 65537));
        Assert(ContinueEngine.ReadHelperResponse(path, out issue) == null && issue == "response-size", "oversize");
        File.WriteAllBytes(path, new byte[] { 0xff });
        Assert(ContinueEngine.ReadHelperResponse(path, out issue) == null && issue == "response-json", "UTF8");
        File.WriteAllText(path, "{\"ReasonCode\":\"ready\",\"Title\":\"继续 😀\"}", new UTF8Encoding(true));
        Assert(ContinueEngine.ReadHelperResponse(path, out issue).Title == "继续 😀" && issue == null, "unicode");
    }

    private static void CancelBeforeInput(string root)
    {
        string state = Path.Combine(root, "cancel.state");
        var target = new TargetProcess { Id = 123, StartTimeUtcTicks = 1234 };
        using (var engine = new ContinueEngine(Assembly.GetExecutingAssembly().Location,
            delegate { return new List<TargetProcess> { target }; }, delegate { return true; }, null))
        {
            try
            {
                engine.Start(new AppSettings { Message = Prefix + "cancel-before-input|" + state, IgnoreTranscript = true,
                    DryRun = false, IdleSeconds = 1, CooldownSeconds = 5, CheckIntervalSeconds = 1 });
                Wait(delegate { return File.Exists(state); }, 3000);
                engine.Pause(); Thread.Sleep(1600);
                Assert(!engine.IsRunning && engine.Snapshot.SendCount == 0 && File.ReadAllText(state) == "1", "pause retried or counted input");
            }
            finally { engine.Dispose(); Assert(engine.WaitForShutdown(4000), "worker leaked after cancel"); }
        }
    }

    private static void EvidenceCases(string root)
    {
        string marker = Path.Combine(root, "marker");
        Assert(!ContinueEngine.ConfirmNoInputAttempt(marker), "legacy helper considered zero-input");
        File.WriteAllText(marker + ".started", "wrong");
        Assert(!ContinueEngine.ConfirmNoInputAttempt(marker), "invalid protocol accepted");
        File.WriteAllText(marker + ".started", "v1", new UTF8Encoding(false));
        Assert(ContinueEngine.ConfirmNoInputAttempt(marker), "valid no-input proof rejected");
        Directory.CreateDirectory(marker);
        Assert(!ContinueEngine.ConfirmNoInputAttempt(marker), "directory attempt ignored");
        Directory.Delete(marker);
        File.WriteAllText(marker, "v1");
        Assert(!ContinueEngine.ConfirmNoInputAttempt(marker), "attempt ignored");
    }
    private static void Wait(Func<bool> condition, int milliseconds)
    {
        Stopwatch watch = Stopwatch.StartNew();
        while (!condition() && watch.ElapsedMilliseconds < milliseconds) Thread.Sleep(20);
        Assert(condition(), "wait timed out");
    }
    private static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
