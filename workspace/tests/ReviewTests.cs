using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Reflection;

namespace AutoContinueApp
{
    // Model and isolated storage tests. These never locate, attach to, or send input to a process.
    public static class ReviewTests
    {
        private static readonly List<string> Results = new List<string>();
        private static int failures;

        private static void Check(string name, bool value)
        {
            Results.Add((value ? "PASS " : "FAIL ") + name);
            if (!value) failures++;
        }

        private static void ExpectValid(string name, Action<AppSettings> arrange)
        {
            AppSettings settings = new AppSettings();
            arrange(settings);
            Check(name, settings.Validate() == null);
        }

        private static void ExpectInvalid(string name, Action<AppSettings> arrange)
        {
            AppSettings settings = new AppSettings();
            arrange(settings);
            Check(name, !String.IsNullOrEmpty(settings.Validate()));
        }

        private static void CheckIsolatedStorage()
        {
            // An explicit private path prevents these tests touching the real settings or log.
            string directory = Path.Combine(Path.GetTempPath(), "AutoContinue-Review-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                string path = Path.Combine(directory, "settings.json");
                SettingsStore store = new SettingsStore(path);
                string notice;
                AppSettings loaded = store.Load(out notice);
                Check("missing settings load defaults without warning", notice == null && loaded.Validate() == null && loaded.Message == "继续");
                Check("missing settings omit obsolete Vim gate", !loaded.RequireVimInsert);
                AppSettings settings = new AppSettings();
                settings.Message = "继续：\"路径 C:\\中文 用户\" 😀";
                settings.PinnedPid = 3210;
                settings.PinnedStartTimeUtcTicks = 639247680000000001L;
                store.Save(settings);
                loaded = store.Load(out notice);
                Check("store preserves Unicode and process identity", notice == null && loaded.Message == settings.Message &&
                    loaded.PinnedStartTimeUtcTicks == settings.PinnedStartTimeUtcTicks);
                Check("store retains disabled obsolete Vim gate", !loaded.RequireVimInsert);
                settings.Message = "第二次保存";
                settings.MaxSends = 7;
                settings.RequireVimInsert = false;
                store.Save(settings);
                loaded = store.Load(out notice);
                Check("atomic overwrite publishes new values", notice == null && loaded.Message == settings.Message && loaded.MaxSends == 7);
                Check("store preserves explicitly disabled Vim INSERT gate", !loaded.RequireVimInsert);
                AppSettings reopened = new SettingsStore(path).Load(out notice);
                Check("reopened settings retain disabled Vim INSERT gate", notice == null && !reopened.RequireVimInsert);
                Check("successful save leaves no temporary files", Directory.GetFiles(directory, "*.tmp").Length == 0);
                string validJson = File.ReadAllText(path, Encoding.UTF8);
                settings.Message = "invalid\nmessage";
                bool rejected = false;
                try { store.Save(settings); }
                catch (ArgumentException) { rejected = true; }
                Check("invalid save preserves prior valid file", rejected && File.ReadAllText(path, Encoding.UTF8) == validJson);

                string legacyPath = Path.Combine(directory, "legacy-settings.json");
                File.WriteAllText(legacyPath, "{\"Message\":\"继续\"}", new UTF8Encoding(false));
                loaded = new SettingsStore(legacyPath).Load(out notice);
                Check("legacy stored settings omit obsolete Vim gate", notice == null && loaded.Validate() == null && !loaded.RequireVimInsert);

                string brokenPath = Path.Combine(directory, "broken.json");
                string brokenJson = "{\"Message\":\"truncated";
                File.WriteAllText(brokenPath, brokenJson, new UTF8Encoding(false));
                loaded = new SettingsStore(brokenPath).Load(out notice);
                string[] brokenBackups = Directory.GetFiles(directory, "broken.json.invalid-*");
                Check("malformed JSON falls back with a notice", !String.IsNullOrEmpty(notice) && loaded.Validate() == null && loaded.Message == "继续");
                Check("malformed settings omit obsolete Vim gate", !loaded.RequireVimInsert);
                Check("malformed JSON is preserved for inspection", File.ReadAllText(brokenPath, Encoding.UTF8) == brokenJson &&
                    brokenBackups.Length == 1 && File.ReadAllText(brokenBackups[0], Encoding.UTF8) == brokenJson);

                string invalidPath = Path.Combine(directory, "invalid-values.json");
                File.WriteAllText(invalidPath, "{\"Message\":\"继续\",\"CooldownSeconds\":0}", new UTF8Encoding(false));
                loaded = new SettingsStore(invalidPath).Load(out notice);
                Check("invalid numeric settings fall back with backup", !String.IsNullOrEmpty(notice) && loaded.Validate() == null &&
                    loaded.CooldownSeconds == new AppSettings().CooldownSeconds && Directory.GetFiles(directory, "invalid-values.json.invalid-*").Length == 1);

                string oversizePath = Path.Combine(directory, "oversized.json");
                File.WriteAllText(oversizePath, new string(' ', 65537), new UTF8Encoding(false));
                loaded = new SettingsStore(oversizePath).Load(out notice);
                Check("oversized settings fall back with backup", !String.IsNullOrEmpty(notice) && loaded.Validate() == null &&
                    Directory.GetFiles(directory, "oversized.json.invalid-*").Length == 1);

                string nullPath = Path.Combine(directory, "null.json");
                File.WriteAllText(nullPath, "null", new UTF8Encoding(false));
                loaded = new SettingsStore(nullPath).Load(out notice);
                Check("null settings fall back with notice", !String.IsNullOrEmpty(notice) && loaded.Validate() == null);

                string logPath = Path.Combine(directory, "fixture.log");
                File.WriteAllText(logPath, new string('x', (2 * 1024 * 1024) + 1), new UTF8Encoding(false));
                AppLogger logger = new AppLogger(logPath);
                string emitted = logger.Write("测试日志 rotation");
                Check("logger rotates oversized file", File.Exists(logPath + ".1") && new FileInfo(logPath + ".1").Length > 2 * 1024 * 1024 &&
                    new FileInfo(logPath).Length < 8192);
                Check("logger preserves UTF-8 and returns emitted line", File.ReadAllText(logPath, Encoding.UTF8).Contains(emitted) && emitted.Contains("测试日志"));
                File.WriteAllText(logPath, new string('y', (2 * 1024 * 1024) + 1), new UTF8Encoding(false));
                logger.Write("second rotation");
                Check("logger retains only newest rotated backup", Directory.GetFiles(directory, "fixture.log*").Length == 2 &&
                    File.ReadAllText(logPath + ".1", Encoding.UTF8).StartsWith("y", StringComparison.Ordinal));
            }
            finally
            {
                // Only direct files were created; never recurse into a computed path.
                foreach (string file in Directory.GetFiles(directory)) File.Delete(file);
                Directory.Delete(directory, false);
            }
        }

        public static int Run(string resultPath)
        {
            Results.Clear();
            failures = 0;
            try
            {
                AppSettings defaults = new AppSettings();
                Check("default settings validate", defaults.Validate() == null);
                Check("new machine timing matches requested 5/5/1/0/0", defaults.IdleSeconds == 5 && defaults.CooldownSeconds == 5 && defaults.CheckIntervalSeconds == 1 && defaults.StartupDelaySeconds == 0 && defaults.MaxSends == 0);
                Check("default message is Chinese continue", defaults.Message == "继续");
                Check("default transcript lives below the user profile", defaults.TranscriptPath ==
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects"));
                Check("title check enabled by default", defaults.RequireIdleTitle);
                Check("obsolete Vim gate disabled by default", !defaults.RequireVimInsert);
                Check("transcript check enabled by default", !defaults.IgnoreTranscript);
                Check("automatic target selected by default", defaults.PinnedPid == 0);
                Check("input replacement is opt-in", !defaults.ReplaceExistingInput);
                Check("force replacement is independently opt-in", !defaults.ForceReplaceInput);
                Check("default selected sessions list is independent", defaults.SelectedTargets != null && defaults.SelectedTargets.Count == 0);

                ExpectInvalid("null message", delegate(AppSettings s) { s.Message = null; });
                ExpectInvalid("empty message", delegate(AppSettings s) { s.Message = ""; });
                ExpectInvalid("blank message", delegate(AppSettings s) { s.Message = "   "; });
                ExpectInvalid("Unicode blank message", delegate(AppSettings s) { s.Message = "\u3000"; });
                ExpectValid("one character message", delegate(AppSettings s) { s.Message = "a"; });
                ExpectValid("500 character message", delegate(AppSettings s) { s.Message = new string('a', 500); });
                ExpectInvalid("501 character message", delegate(AppSettings s) { s.Message = new string('a', 501); });
                ExpectValid("Chinese punctuation and emoji", delegate(AppSettings s) { s.Message = "继续：检查文件 \"a b\" 😀"; });
                foreach (char control in new char[] { '\r', '\n', '\t', '\0', (char)0x1b, (char)0x7f })
                {
                    char candidate = control;
                    ExpectInvalid("control character U+" + ((int)control).ToString("X4"),
                        delegate(AppSettings s) { s.Message = "start" + candidate + "end"; });
                }
                ExpectInvalid("Unicode line separator is not a single line", delegate(AppSettings s) { s.Message = "start\u2028end"; });
                ExpectInvalid("Unicode paragraph separator is not a single line", delegate(AppSettings s) { s.Message = "start\u2029end"; });
                ExpectInvalid("lone high surrogate is invalid UTF-16", delegate(AppSettings s) { s.Message = "start\ud800"; });
                ExpectInvalid("lone low surrogate is invalid UTF-16", delegate(AppSettings s) { s.Message = "start\udc00"; });
                ExpectInvalid("reversed surrogate pair is invalid UTF-16", delegate(AppSettings s) { s.Message = "\udc00\ud800"; });
                ExpectValid("valid surrogate pair is supported", delegate(AppSettings s) { s.Message = "\ud83d\ude00"; });

                ExpectInvalid("idle below minimum", delegate(AppSettings s) { s.IdleSeconds = 0; });
                ExpectValid("idle at minimum", delegate(AppSettings s) { s.IdleSeconds = 1; });
                ExpectValid("idle at maximum", delegate(AppSettings s) { s.IdleSeconds = 86400; });
                ExpectInvalid("idle above maximum", delegate(AppSettings s) { s.IdleSeconds = 86401; });
                ExpectInvalid("cooldown below minimum", delegate(AppSettings s) { s.CooldownSeconds = 4; });
                ExpectValid("cooldown at minimum", delegate(AppSettings s) { s.CooldownSeconds = 5; });
                ExpectValid("cooldown at maximum", delegate(AppSettings s) { s.CooldownSeconds = 86400; });
                ExpectInvalid("cooldown above maximum", delegate(AppSettings s) { s.CooldownSeconds = 86401; });
                ExpectInvalid("check interval below minimum", delegate(AppSettings s) { s.CheckIntervalSeconds = 0; });
                ExpectValid("check interval at minimum", delegate(AppSettings s) { s.CheckIntervalSeconds = 1; });
                ExpectValid("check interval at maximum", delegate(AppSettings s) { s.CheckIntervalSeconds = 3600; });
                ExpectInvalid("check interval above maximum", delegate(AppSettings s) { s.CheckIntervalSeconds = 3601; });
                ExpectInvalid("startup below minimum", delegate(AppSettings s) { s.StartupDelaySeconds = -1; });
                ExpectValid("startup at minimum", delegate(AppSettings s) { s.StartupDelaySeconds = 0; });
                ExpectValid("startup at maximum", delegate(AppSettings s) { s.StartupDelaySeconds = 3600; });
                ExpectInvalid("startup above maximum", delegate(AppSettings s) { s.StartupDelaySeconds = 3601; });
                ExpectInvalid("send limit below minimum", delegate(AppSettings s) { s.MaxSends = -1; });
                ExpectValid("unlimited sends", delegate(AppSettings s) { s.MaxSends = 0; });
                ExpectValid("send limit at maximum", delegate(AppSettings s) { s.MaxSends = 1000000; });
                ExpectInvalid("send limit above maximum", delegate(AppSettings s) { s.MaxSends = 1000001; });
                ExpectInvalid("negative target PID", delegate(AppSettings s) { s.PinnedPid = -1; });
                ExpectInvalid("pinned PID without identity", delegate(AppSettings s) { s.PinnedPid = 1234; s.PinnedStartTimeUtcTicks = 0; });
                ExpectInvalid("pinned PID with negative identity", delegate(AppSettings s) { s.PinnedPid = 1234; s.PinnedStartTimeUtcTicks = -1; });
                ExpectInvalid("pinned identity beyond DateTime range", delegate(AppSettings s) { s.PinnedPid = 1234; s.PinnedStartTimeUtcTicks = DateTime.MaxValue.Ticks + 1; });
                ExpectValid("pinned PID with creation identity", delegate(AppSettings s) { s.PinnedPid = 1234; s.PinnedStartTimeUtcTicks = 639247680000000001L; });
                ExpectInvalid("empty transcript path while enabled", delegate(AppSettings s) { s.TranscriptPath = " "; s.IgnoreTranscript = false; });
                ExpectInvalid("null transcript path while enabled", delegate(AppSettings s) { s.TranscriptPath = null; s.IgnoreTranscript = false; });
                ExpectInvalid("NUL in transcript path while enabled", delegate(AppSettings s) { s.TranscriptPath = "invalid\0path"; s.IgnoreTranscript = false; });
                ExpectValid("empty transcript path when explicitly ignored", delegate(AppSettings s) { s.TranscriptPath = ""; s.IgnoreTranscript = true; });
                ExpectValid("null legacy selected list", delegate(AppSettings s) { s.SelectedTargets = null; });
                ExpectInvalid("null session entry", delegate(AppSettings s) { s.SelectedTargets.Add(null); });
                ExpectInvalid("session without creation identity", delegate(AppSettings s) { s.SelectedTargets.Add(new TargetProcess { Id = 10 }); });
                ExpectInvalid("repeated PID in selected list", delegate(AppSettings s)
                {
                    s.SelectedTargets.Add(new TargetProcess { Id = 10, StartTimeUtcTicks = 100 });
                    s.SelectedTargets.Add(new TargetProcess { Id = 10, StartTimeUtcTicks = 200 });
                });
                ExpectInvalid("selected list has bounded size", delegate(AppSettings s)
                {
                    for (int i = 1; i <= 65; i++) s.SelectedTargets.Add(new TargetProcess { Id = i, StartTimeUtcTicks = i });
                });

                AppSettings original = new AppSettings();
                original.Message = "保持原消息";
                original.IdleSeconds = 99;
                original.PinnedPid = 1234;
                original.PinnedStartTimeUtcTicks = 639247680000000001L;
                original.ReplaceExistingInput = true;
                original.ForceReplaceInput = true;
                original.SelectedTargets.Add(new TargetProcess { Id = 7, StartTimeUtcTicks = 700, Title = "fixture" });
                AppSettings copy = original.Clone();
                Check("clone is a separate object", !Object.ReferenceEquals(original, copy));
                Check("clone preserves target identity exactly", copy.PinnedPid == original.PinnedPid &&
                    copy.PinnedStartTimeUtcTicks == original.PinnedStartTimeUtcTicks);
                Check("clone preserves settings", copy.Message == original.Message && copy.IdleSeconds == original.IdleSeconds &&
                    copy.TranscriptPath == original.TranscriptPath && copy.RequireIdleTitle == original.RequireIdleTitle);
                Check("clone preserves disabled obsolete Vim gate", !copy.RequireVimInsert);
                copy.Message = "new value";
                copy.IdleSeconds = 10;
                copy.PinnedStartTimeUtcTicks = 123;
                copy.RequireVimInsert = false;
                Check("editing clone does not alter running snapshot", original.Message == "保持原消息" &&
                    original.IdleSeconds == 99 && original.PinnedStartTimeUtcTicks == 639247680000000001L);
                Check("editing cloned Vim INSERT gate leaves original unchanged", !original.RequireVimInsert);
                Check("clone preserves explicitly disabled Vim INSERT gate", !copy.Clone().RequireVimInsert);
                Check("replacement preference survives clone", copy.ReplaceExistingInput);
                Check("force preference survives clone", copy.ForceReplaceInput);
                copy.ForceReplaceInput = false;
                Check("editing cloned force preference leaves original unchanged", original.ForceReplaceInput);
                copy.SelectedTargets[0].Title = "edited";
                copy.SelectedTargets.Add(new TargetProcess { Id = 8, StartTimeUtcTicks = 800 });
                Check("session selection deep-clones entries and list", original.SelectedTargets.Count == 1 && original.SelectedTargets[0].Title == "fixture");

                JavaScriptSerializer json = new JavaScriptSerializer();
                original.Message = "继续：\"带空格\" .\\work\\中文 😀";
                original.TranscriptPath = ".\\测试 用户\\.claude\\projects\\session.jsonl";
                original.DryRun = true;
                original.CloseToTray = false;
                original.RequireVimInsert = false;
                string encoded = json.Serialize(original);
                string utf8RoundTrip = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(encoded));
                AppSettings decoded = json.Deserialize<AppSettings>(utf8RoundTrip);
                Check("UTF-8 JSON preserves Unicode quotes and slashes", decoded.Message == original.Message &&
                    decoded.TranscriptPath == original.TranscriptPath);
                Check("JSON preserves 64-bit process identity", decoded.PinnedStartTimeUtcTicks == original.PinnedStartTimeUtcTicks);
                Check("JSON preserves toggles", decoded.DryRun && !decoded.CloseToTray && decoded.RequireIdleTitle);
                Check("JSON preserves input replacement and selected identities", decoded.ReplaceExistingInput && decoded.SelectedTargets.Count == 1 && decoded.SelectedTargets[0].StartTimeUtcTicks == 700);
                Check("JSON preserves force replacement", decoded.ForceReplaceInput);
                Check("JSON preserves explicitly disabled Vim INSERT gate", !decoded.RequireVimInsert);
                Check("JSON round-trip settings validate", decoded.Validate() == null);
                AppSettings sparse = json.Deserialize<AppSettings>("{\"Message\":\"继续\"}");
                Check("partial settings retain defaults", sparse.Validate() == null && sparse.CooldownSeconds == defaults.CooldownSeconds &&
                    sparse.TranscriptPath == defaults.TranscriptPath);
                Check("legacy JSON without Vim option omits obsolete gate", !sparse.RequireVimInsert);
                Check("legacy JSON missing timing fields receives requested defaults", sparse.IdleSeconds == 5 && sparse.CooldownSeconds == 5 && sparse.CheckIntervalSeconds == 1 && sparse.StartupDelaySeconds == 0 && sparse.MaxSends == 0);
                Check("legacy JSON missing force option keeps it disabled", !sparse.ForceReplaceInput);
                AppSettings custom = json.Deserialize<AppSettings>("{\"IdleSeconds\":17,\"CooldownSeconds\":31,\"CheckIntervalSeconds\":9,\"StartupDelaySeconds\":8,\"MaxSends\":3}");
                Check("existing saved timing values remain unchanged", custom.IdleSeconds == 17 && custom.CooldownSeconds == 31 && custom.CheckIntervalSeconds == 9 && custom.StartupDelaySeconds == 8 && custom.MaxSends == 3);

                HelperRequest request = new HelperRequest();
                request.Operation = "probe";
                request.TargetPid = 1234;
                request.TargetStartTimeUtcTicks = 639247680000000001L;
                request.Message = original.Message;
                request.CancelEventName = "Local\\AutoContinue-Test-123";
                request.RequireIdleTitle = true;
                request.RequireVimInsert = true;
                request.ForceReplaceInput = true;
                HelperRequest requestCopy = json.Deserialize<HelperRequest>(json.Serialize(request));
                Check("helper request identity round-trip", requestCopy.TargetPid == request.TargetPid &&
                    requestCopy.TargetStartTimeUtcTicks == request.TargetStartTimeUtcTicks);
                Check("helper request cancellation channel round-trip", requestCopy.CancelEventName == request.CancelEventName);
                Check("helper request text round-trip", requestCopy.Message == request.Message && requestCopy.Operation == request.Operation);
                Check("helper request preserves enabled Vim INSERT gate", requestCopy.RequireVimInsert);
                Check("helper request preserves independent force flag", requestCopy.ForceReplaceInput && !requestCopy.ReplaceExistingInput);
                request.RequireVimInsert = false;
                requestCopy = json.Deserialize<HelperRequest>(json.Serialize(request));
                Check("helper request preserves disabled Vim INSERT gate", !requestCopy.RequireVimInsert);

                HelperResponse response = new HelperResponse();
                Check("uninitialized response is not sendable", !response.Sent && !response.Attached && !response.Readable &&
                    !response.IsIdle && !response.InputRecognized && response.EventsWritten == 0);
                HelperResponse sparseResponse = json.Deserialize<HelperResponse>("{}");
                Check("empty helper JSON is not sendable", !sparseResponse.Sent && !sparseResponse.Attached &&
                    !sparseResponse.Readable && !sparseResponse.InputRecognized);
                Check("fresh engine snapshot is paused", !new EngineSnapshot().Running);
                Check("automatic target label explains selection", new TargetProcess().ToString().Contains("仅一个"));
                Check("explicit target label contains PID", new TargetProcess { Id = 1234, Title = "Fixture title" }.ToString().Contains("1234"));
                CheckIsolatedStorage();
                CheckHelperCache();
                CheckLiveTitles();
            }
            catch (Exception ex)
            {
                failures++;
                Results.Add("FAIL unexpected exception: " + ex.ToString());
            }

            Results.Add(String.Format("ReviewTests: {0} checks, {1} failure(s)", Results.Count, failures));
            string output = String.Join(Environment.NewLine, Results.ToArray()) + Environment.NewLine;
            if (!String.IsNullOrWhiteSpace(resultPath))
                File.WriteAllText(resultPath, output, new UTF8Encoding(false));
            else
                Console.Write(output);
            return failures == 0 ? 0 : 1;
        }

        private static void CheckHelperCache()
        {
            string directory = Path.Combine(Path.GetTempPath(), "AutoContinue-Cache-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                string source = Path.Combine(directory, "Fixture.exe");
                string root = Path.Combine(directory, "runtime");
                File.WriteAllBytes(source, new byte[] { 1, 2, 3, 4 });
                File.WriteAllText(source + ".config", "fixture-config-1", new UTF8Encoding(false));
                string first = HelperRuntimeCache.GetExecutable(source, root);
                Check("helper cache copies executable and matching config", File.ReadAllBytes(first).Length == 4 && File.ReadAllText(first + ".config") == "fixture-config-1");
                string repeated = HelperRuntimeCache.GetExecutable(source, root);
                Check("helper cache content hash reuses immutable version", repeated == first);
                File.WriteAllText(source + ".config", "fixture-config-2", new UTF8Encoding(false));
                string changed = HelperRuntimeCache.GetExecutable(source, root);
                Check("helper config change creates a distinct runtime", changed != first && File.ReadAllText(first + ".config") == "fixture-config-1");
                File.WriteAllBytes(source, new byte[] { 5, 6 });
                string updated = HelperRuntimeCache.GetExecutable(source, root);
                Check("helper binary update keeps earlier runtime intact", updated != changed && File.ReadAllBytes(first)[0] == 1);
                Check("helper cache leaves no staging files", Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories).Length == 0);
                File.WriteAllBytes(updated, new byte[] { 0 });
                bool rejected = false;
                try { HelperRuntimeCache.GetExecutable(source, root); } catch (IOException) { rejected = true; }
                Check("helper cache validates existing bytes before reuse", rejected);
            }
            finally
            {
                string full = Path.GetFullPath(directory);
                if (Path.GetDirectoryName(full) == Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) &&
                    Path.GetFileName(full).StartsWith("AutoContinue-Cache-", StringComparison.Ordinal)) Directory.Delete(full, true);
            }
        }

        private static void CheckLiveTitles()
        {
            string title = "标题一";
            string code = "title-read";
            long ticks = 1001;
            bool present = true;
            using (var service = new LiveTargetService(Assembly.GetExecutingAssembly().Location,
                delegate { return present ? new List<TargetProcess> { new TargetProcess { Id = 101, StartTimeUtcTicks = ticks, Title = "" } } : new List<TargetProcess>(); },
                delegate(TargetProcess target, CancellationToken cancel) { return new HelperResponse { Attached = true, ReasonCode = code, Title = title }; }))
            {
                TargetProcess first = service.GetTargetsAsync(CancellationToken.None).Result[0];
                Check("native title discovery publishes verified current title", first.Title == title && first.TitleKnown && first.TitleRefreshStatus == "updated");
                first.Title = "external mutation";
                title = "标题二";
                TargetProcess updated = service.GetTargetsAsync(CancellationToken.None).Result[0];
                Check("title discovery updates without changing identity", updated.Title == title && updated.Id == 101 && updated.StartTimeUtcTicks == 1001);
                code = "timeout"; title = null;
                TargetProcess unavailable = service.GetTargetsAsync(CancellationToken.None).Result[0];
                Check("title timeout preserves last caption and exposes unknown state", unavailable.Title == "标题二" && !unavailable.TitleKnown && unavailable.TitleRefreshStatus == "timeout");
                ticks = 2002;
                TargetProcess recycled = service.GetTargetsAsync(CancellationToken.None).Result[0];
                Check("recycled PID does not inherit previous title cache", recycled.Title == "" && !recycled.TitleKnown);
                code = "title-read"; title = "";
                TargetProcess empty = service.GetTargetsAsync(CancellationToken.None).Result[0];
                Check("verified empty title remains known empty", empty.Title == "" && empty.TitleKnown);
                string json = new JavaScriptSerializer().Serialize(empty);
                Check("transient title discovery metadata is not persisted", !json.Contains("TitleKnown") && !json.Contains("TitleRefreshStatus"));
                present = false;
                Check("exited targets disappear from discovered identities", service.GetTargetsAsync(CancellationToken.None).Result.Count == 0);
            }
            int active = 0, maximum = 0;
            using (var service = new LiveTargetService(Assembly.GetExecutingAssembly().Location,
                delegate { var list = new List<TargetProcess>(); for (int i = 1; i <= 12; i++) list.Add(new TargetProcess { Id = i, StartTimeUtcTicks = i }); return list; },
                delegate(TargetProcess target, CancellationToken cancel)
                {
                    int now = Interlocked.Increment(ref active);
                    int prior;
                    do { prior = maximum; if (prior >= now) break; } while (Interlocked.CompareExchange(ref maximum, now, prior) != prior);
                    try { Thread.Sleep(30); return new HelperResponse { Attached = true, ReasonCode = "title-read", Title = "fixture" }; }
                    finally { Interlocked.Decrement(ref active); }
                }))
            {
                Check("title discovery bounds concurrent helpers to four", service.GetTargetsAsync(CancellationToken.None).Result.Count == 12 && maximum <= 4 && active == 0);
            }
            using (var entered = new ManualResetEvent(false))
            using (var canceled = new CancellationTokenSource())
            using (var service = new LiveTargetService(Assembly.GetExecutingAssembly().Location,
                delegate { return new List<TargetProcess> { new TargetProcess { Id = 101, StartTimeUtcTicks = 1001 } }; },
                delegate(TargetProcess target, CancellationToken cancel)
                {
                    entered.Set(); cancel.WaitHandle.WaitOne(3000); cancel.ThrowIfCancellationRequested(); return null;
                }))
            {
                Task<List<TargetProcess>> pending = service.GetTargetsAsync(canceled.Token);
                Check("asynchronous title discovery returns before helper completes", entered.WaitOne(1500) && !pending.IsCompleted);
                bool overlap = false;
                try { service.GetTargetsAsync(CancellationToken.None); } catch (InvalidOperationException) { overlap = true; }
                Check("overlapping discovery rounds are rejected", overlap);
                canceled.Cancel();
                bool stopped = false;
                try { pending.Wait(2000); } catch (AggregateException ex) { stopped = ex.Flatten().InnerExceptions[0] is OperationCanceledException; }
                Check("canceling a title refresh stops its worker", stopped && pending.IsCompleted);
            }
        }
    }
}
