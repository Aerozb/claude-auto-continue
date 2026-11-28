using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace AutoContinueApp
{
    /// <summary>Each process identity owns its worker, cancellation, counters and cooldown.</summary>
    public sealed class MultiSessionEngine : IDisposable
    {
        private readonly object _gate = new object();
        private readonly Dictionary<string, SessionEntry> _sessions = new Dictionary<string, SessionEntry>(StringComparer.Ordinal);
        private readonly List<SessionEntry> _selected = new List<SessionEntry>();
        private readonly Func<ContinueEngine> _factory;
        private bool _disposed;
        private string _emptyStatus = "已暂停";
        public event Action<EngineSnapshot> Changed;
        public event Action<string> Log;

        public MultiSessionEngine(string executablePath)
            : this(delegate { return new ContinueEngine(executablePath); }) { }

        internal MultiSessionEngine(Func<ContinueEngine> factory)
        {
            if (factory == null) throw new ArgumentNullException("factory");
            _factory = factory;
        }

        public static List<TargetProcess> GetTargets() { return ContinueEngine.GetTargets(); }
        public bool IsRunning
        {
            get
            {
                lock (_gate)
                {
                    if (_disposed) return false;
                    foreach (SessionEntry entry in _selected) if (entry.Engine.IsRunning) return true;
                    return false;
                }
            }
        }
        public EngineSnapshot Snapshot
        {
            get
            {
                lock (_gate)
                {
                    var result = new EngineSnapshot { Status = _emptyStatus, TargetTitle = "" };
                    int running = 0;
                    foreach (SessionEntry entry in _selected)
                    {
                        EngineSnapshot child = entry.Engine.Snapshot;
                        TargetProcess identity = entry.Engine.BoundTarget ?? entry.Target;
                        result.Sessions.Add(new SessionSnapshot
                        {
                            TargetPid = child.TargetPid > 0 ? child.TargetPid : entry.Target.Id,
                            TargetStartTimeUtcTicks = identity.StartTimeUtcTicks,
                            TargetTitle = child.TargetTitleKnown ? child.TargetTitle : entry.Target.Title,
                            TargetTitleKnown = child.TargetTitleKnown,
                            Running = child.Running, Status = child.Status, SendCount = child.SendCount,
                            LastSendLocal = child.LastSendLocal, QuietSeconds = child.QuietSeconds,
                            NextCheckSeconds = child.NextCheckSeconds
                        });
                        if (child.Running)
                        {
                            running++;
                            result.NextCheckSeconds = running == 1 ? child.NextCheckSeconds : Math.Min(result.NextCheckSeconds, child.NextCheckSeconds);
                        }
                        result.SendCount += child.SendCount;
                        if (child.LastSendLocal.HasValue && (!result.LastSendLocal.HasValue || child.LastSendLocal > result.LastSendLocal))
                            result.LastSendLocal = child.LastSendLocal;
                    }
                    result.Running = running > 0;
                    if (result.Sessions.Count == 1)
                    {
                        SessionSnapshot only = result.Sessions[0];
                        result.Status = only.Status; result.TargetPid = only.TargetPid;
                        result.TargetTitle = only.TargetTitle; result.TargetTitleKnown = only.TargetTitleKnown; result.QuietSeconds = only.QuietSeconds;
                    }
                    else if (result.Sessions.Count > 1)
                    {
                        result.TargetTitle = result.Sessions.Count + " 个独立会话";
                        result.Status = running == 0 ? "全部会话已暂停" : "正在监控 " + running + " / " + result.Sessions.Count + " 个会话";
                        if (running > 0 && running < result.Sessions.Count) result.Status += " · 其余会话已暂停";
                    }
                    return result;
                }
            }
        }

        public void Start(AppSettings options)
        {
            if (options == null) throw new ArgumentNullException("options");
            AppSettings settings = options.Clone();
            string error = settings.Validate();
            if (error != null) throw new ArgumentException(error, "options");
            lock (_gate)
            {
                ThrowIfDisposed();
                if (IsRunning) return;
                var targets = settings.SelectedTargets ?? new List<TargetProcess>();
                if (targets.Count == 0)
                    targets = new List<TargetProcess> { new TargetProcess { Id = settings.PinnedPid, StartTimeUtcTicks = settings.PinnedStartTimeUtcTicks, Title = "" } };
                _selected.Clear();
                foreach (TargetProcess target in targets)
                {
                    string key = target.Id + ":" + target.StartTimeUtcTicks;
                    SessionEntry entry;
                    if (!_sessions.TryGetValue(key, out entry))
                    {
                        // Preserve a previously auto-bound session when it is
                        // later explicitly selected by the same process identity.
                        foreach (SessionEntry existing in _sessions.Values)
                        {
                            TargetProcess bound = existing.Engine.BoundTarget;
                            if ((bound != null && bound.Id == target.Id && bound.StartTimeUtcTicks == target.StartTimeUtcTicks) ||
                                (existing.Target.Id == target.Id && existing.Target.StartTimeUtcTicks == target.StartTimeUtcTicks)) { entry = existing; break; }
                        }
                        if (entry == null)
                        {
                            entry = new SessionEntry { Target = new TargetProcess { Id = target.Id, StartTimeUtcTicks = target.StartTimeUtcTicks, Title = target.Title }, Engine = _factory() };
                            _sessions.Add(key, entry);
                            SessionEntry captured = entry;
                            entry.Engine.Changed += delegate { RaiseChanged(); };
                            entry.Engine.Log += delegate(string message) { WriteLog((captured.Target.Id > 0 ? "[PID " + captured.Target.Id + "] " : "[自动识别] ") + message); };
                        }
                    }
                    entry.Target = target.Clone();
                    _selected.Add(entry);
                }
                foreach (SessionEntry entry in _selected)
                {
                    AppSettings child = settings.Clone();
                    child.SelectedTargets = new List<TargetProcess>();
                    child.PinnedPid = entry.Target.Id;
                    child.PinnedStartTimeUtcTicks = entry.Target.StartTimeUtcTicks;
                    // A directory/JSONL chosen for one session must never delay
                    // another session or unlock its next send. Multi-select uses
                    // independently observed output activity instead.
                    child.UseConsoleActivity = _selected.Count > 1;
                    entry.Engine.Start(child);
                }
            }
            RaiseChanged();
        }

        public void Pause()
        {
            lock (_gate)
            {
                if (_disposed) return;
                foreach (SessionEntry entry in _selected) entry.Engine.Pause();
            }
            RaiseChanged();
        }
        public void CheckNow()
        {
            lock (_gate)
            {
                if (_disposed) return;
                foreach (SessionEntry entry in _selected) entry.Engine.CheckNow();
            }
        }
        public void ResetStatistics()
        {
            lock (_gate)
            {
                ThrowIfDisposed();
                if (IsRunning) throw new InvalidOperationException("请先暂停全部会话，再重置计数。");
                foreach (SessionEntry entry in _sessions.Values) entry.Engine.ResetStatistics();
                _emptyStatus = "已重置，等待启动并重新识别";
            }
            RaiseChanged();
        }
        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                foreach (SessionEntry entry in _sessions.Values) entry.Engine.Dispose();
            }
        }
        internal bool WaitForShutdown(int milliseconds)
        {
            SessionEntry[] entries;
            lock (_gate) { entries = new List<SessionEntry>(_sessions.Values).ToArray(); }
            var watch = Stopwatch.StartNew();
            foreach (SessionEntry entry in entries)
                if (!entry.Engine.WaitForShutdown(Math.Max(0, milliseconds - (int)watch.ElapsedMilliseconds))) return false;
            return true;
        }
        private void ThrowIfDisposed() { if (_disposed) throw new ObjectDisposedException("MultiSessionEngine"); }
        private void RaiseChanged()
        {
            Action<EngineSnapshot> handler = Changed;
            if (handler == null) return;
            foreach (Action<EngineSnapshot> subscriber in handler.GetInvocationList())
                try { subscriber(Snapshot); } catch { }
        }
        private void WriteLog(string message)
        {
            Action<string> handler = Log;
            if (handler == null) return;
            foreach (Action<string> subscriber in handler.GetInvocationList()) try { subscriber(message); } catch { }
        }
        private sealed class SessionEntry
        {
            public TargetProcess Target;
            public ContinueEngine Engine;
        }
    }
}
