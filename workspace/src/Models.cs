using System;
using System.Collections.Generic;
using System.IO;

namespace AutoContinueApp
{
    public sealed class AppSettings
    {
        public string Message { get; set; }
        public int IdleSeconds { get; set; }
        public int CooldownSeconds { get; set; }
        public int CheckIntervalSeconds { get; set; }
        public int StartupDelaySeconds { get; set; }
        public int MaxSends { get; set; }
        public int PinnedPid { get; set; }
        public long PinnedStartTimeUtcTicks { get; set; }
        public List<TargetProcess> SelectedTargets { get; set; }
        public string TranscriptPath { get; set; }
        public bool IgnoreTranscript { get; set; }
        public bool RequireIdleTitle { get; set; }
        public bool RequireVimInsert { get; set; }
        public bool ReplaceExistingInput { get; set; }
        public bool ForceReplaceInput { get; set; }
        public bool DryRun { get; set; }
        public bool CloseToTray { get; set; }
        // 仅由协调器为多选会话设置，不写入用户配置。
        [System.Web.Script.Serialization.ScriptIgnore]
        internal bool UseConsoleActivity { get; set; }

        public AppSettings()
        {
            Message = "继续";
            IdleSeconds = 5;
            CooldownSeconds = 5;
            CheckIntervalSeconds = 1;
            StartupDelaySeconds = 0;
            TranscriptPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "projects");
            RequireIdleTitle = true;
            SelectedTargets = new List<TargetProcess>();
            RequireVimInsert = false;
            CloseToTray = true;
        }

        public AppSettings Clone()
        {
            AppSettings copy = (AppSettings)MemberwiseClone();
            copy.SelectedTargets = new List<TargetProcess>();
            if (SelectedTargets != null)
                foreach (TargetProcess target in SelectedTargets)
                    copy.SelectedTargets.Add(target == null ? null : target.Clone());
            return copy;
        }

        public string Validate()
        {
            if (String.IsNullOrWhiteSpace(Message) || Message.Length > 500) return "发送内容请填写 1–500 个字符。";
            for (int i = 0; i < Message.Length; i++)
            {
                char c = Message[i];
                if (Char.IsControl(c) || c == '\u2028' || c == '\u2029') return "发送内容请使用单行文字。";
                if (Char.IsHighSurrogate(c))
                {
                    if (i + 1 >= Message.Length || !Char.IsLowSurrogate(Message[i + 1])) return "发送内容包含损坏的 Unicode 字符，请重新输入。";
                    i++;
                }
                else if (Char.IsLowSurrogate(c)) return "发送内容包含损坏的 Unicode 字符，请重新输入。";
            }
            if (IdleSeconds < 1 || IdleSeconds > 86400) return "静默时间范围为 1–86400 秒。";
            if (CooldownSeconds < 5 || CooldownSeconds > 86400) return "发送间隔范围为 5–86400 秒。";
            if (CheckIntervalSeconds < 1 || CheckIntervalSeconds > 3600) return "检查间隔范围为 1–3600 秒。";
            if (StartupDelaySeconds < 0 || StartupDelaySeconds > 3600) return "启动等待范围为 0–3600 秒。";
            if (MaxSends < 0 || MaxSends > 1000000) return "次数上限范围为 0–1000000。";
            if (SelectedTargets != null && SelectedTargets.Count > 0)
            {
                if (SelectedTargets.Count > 64) return "每轮最多选择 64 个 Claude 会话。";
                var identities = new HashSet<int>();
                foreach (TargetProcess target in SelectedTargets)
                    if (target == null || target.Id <= 0 || target.StartTimeUtcTicks <= 0 ||
                        target.StartTimeUtcTicks > DateTime.MaxValue.Ticks || !identities.Add(target.Id))
                        return "会话列表已变化，请刷新并重新选择 Claude 会话。";
            }
            else if (PinnedPid < 0 || (PinnedPid > 0 && (PinnedStartTimeUtcTicks <= 0 || PinnedStartTimeUtcTicks > DateTime.MaxValue.Ticks))) return "请刷新并重新选择 Claude 会话。";
            bool usesTranscript = !ForceReplaceInput && !IgnoreTranscript && !UseConsoleActivity && (SelectedTargets == null || SelectedTargets.Count <= 1);
            if (usesTranscript && String.IsNullOrWhiteSpace(TranscriptPath)) return "请选择会话日志目录或 JSONL 文件。";
            if (usesTranscript)
            {
                try { Path.GetFullPath(TranscriptPath); }
                catch (Exception ex)
                {
                    if (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) return "会话日志路径格式有误，请重新选择。";
                    throw;
                }
            }
            return null;
        }
    }

    public sealed class TargetProcess
    {
        public int Id { get; set; }
        public long StartTimeUtcTicks { get; set; }
        public string Title { get; set; }
        [System.Web.Script.Serialization.ScriptIgnore]
        public bool TitleKnown { get; set; }
        [System.Web.Script.Serialization.ScriptIgnore]
        public string TitleRefreshStatus { get; set; }
        public TargetProcess Clone() { return (TargetProcess)MemberwiseClone(); }
        public override string ToString() { return Id == 0 ? "自动识别（仅一个 Claude 时连接）" : "PID " + Id + (String.IsNullOrWhiteSpace(Title) ? " · Claude Code" : " · " + Title); }
    }

    public sealed class HelperRequest
    {
        public string Operation { get; set; }
        public int TargetPid { get; set; }
        public long TargetStartTimeUtcTicks { get; set; }
        public string Message { get; set; }
        public bool RequireIdleTitle { get; set; }
        public bool RequireVimInsert { get; set; }
        public bool ReplaceExistingInput { get; set; }
        public bool ForceReplaceInput { get; set; }
        public string CancelEventName { get; set; }
        public string ExpectedActivitySignature { get; set; }
        public string InputAttemptMarkerPath { get; set; }
        public string PendingInputStage { get; set; }
    }

    public sealed class HelperResponse
    {
        public bool Attached { get; set; }
        public bool Readable { get; set; }
        public bool IsIdle { get; set; }
        public bool DialogLike { get; set; }
        public bool InputRecognized { get; set; }
        public string InputText { get; set; }
        public string Title { get; set; }
        public bool Sent { get; set; }
        public int EventsWritten { get; set; }
        public int NativeError { get; set; }
        public string ReasonCode { get; set; }
        public string Detail { get; set; }
        public string ActivitySignature { get; set; }
        public bool ClearedExistingInput { get; set; }
        public int ModeSwitchEvents { get; set; }
        // prepare / partial-text / text / enter；只用于接续同一次输入，不写用户配置。
        public string InputStage { get; set; }
        public long ConsoleWindowHandle { get; set; }
    }

    public sealed class EngineSnapshot
    {
        public EngineSnapshot() { Sessions = new List<SessionSnapshot>(); }
        public bool Running { get; set; }
        public string Status { get; set; }
        public int TargetPid { get; set; }
        public string TargetTitle { get; set; }
        public bool TargetTitleKnown { get; set; }
        public int SendCount { get; set; }
        public DateTime? LastSendLocal { get; set; }
        public double? QuietSeconds { get; set; }
        public int NextCheckSeconds { get; set; }
        public List<SessionSnapshot> Sessions { get; set; }
    }

    public sealed class SessionSnapshot
    {
        public int TargetPid { get; set; }
        public long TargetStartTimeUtcTicks { get; set; }
        public string TargetTitle { get; set; }
        public bool TargetTitleKnown { get; set; }
        public bool Running { get; set; }
        public string Status { get; set; }
        public int SendCount { get; set; }
        public DateTime? LastSendLocal { get; set; }
        public double? QuietSeconds { get; set; }
        public int NextCheckSeconds { get; set; }
    }
}
