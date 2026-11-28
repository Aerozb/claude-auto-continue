using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AutoContinueApp
{
    internal sealed partial class MainForm : Form
    {
        private static readonly Color Ink = UiPalette.Ink;
        private static readonly Color Muted = UiPalette.Muted;
        private static readonly Color Blue = UiPalette.Accent;
        private static readonly Color Green = UiPalette.Green;
        private static readonly Color Edge = UiPalette.Edge;
        private readonly InstanceChannel channel;
        private readonly AppLogger logger;
        private readonly MultiSessionEngine engine;
        private readonly SettingsStore settingsStore;
        private readonly LiveTargetService liveTargets;
        private readonly System.Threading.CancellationTokenSource titleCancellation = new System.Threading.CancellationTokenSource();
        private AppSettings settings;
        private readonly bool startHidden;
        private bool pendingStart;
        private bool loading = true, refreshing, exiting, firstTrayNotice, initialized;
        private bool pendingDiscovery, discovering;
        private readonly Timer ipcTimer = new Timer();
        private readonly Timer snapshotTimer = new Timer();
        private readonly Timer saveTimer = new Timer();
        private readonly Timer titleTimer = new Timer();
        private int snapshotPosted;
        private bool runtimeDisposed;
        private readonly ToolTip tips = new ToolTip();
        private NotifyIcon tray;
        // Form and NotifyIcon do not own the Icon objects assigned to them.
        private Icon applicationIcon, trayIcon;
        private ToolStripMenuItem trayToggle, trayPause;
        private Label stateLabel, detailLabel, countLabel, lastLabel, connectionLabel, hotkeyLabel, modeLabel, timingLabel;
        private Button startButton, checkButton, resetButton, refreshButton, selectAllButton;
        private ModernSessionList targetList;
        private Label targetSelectionLabel, inputPolicyLabel;
        private TextBox messageBox, transcriptBox;
        private RichTextBox logBox;
        private Panel inputPanel, settingsPanel;
        private ModernStepper idleInput, cooldownInput, intervalInput, delayInput, maxInput;
        private CheckBox idleTitleCheck, replaceInputCheck, forceInputCheck, previewCheck, ignoreTranscriptCheck, closeToTrayCheck, startupCheck;

        private readonly string executable = Assembly.GetExecutingAssembly().Location;
        private string loadNotice;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint key);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        public MainForm(InstanceChannel channel, AppLogger logger, bool startHidden, bool startRequested)
            : this(channel, logger, startHidden, startRequested, new SettingsStore(AppPaths.SettingsFile))
        {
        }

        // 回归使用独立配置存储；生产入口仍只使用本机 AppPaths。
        internal MainForm(InstanceChannel channel, AppLogger logger, bool startHidden, bool startRequested, SettingsStore store)
        {
            SuspendLayout();
            this.channel = channel;
            this.logger = logger;
            settingsStore = store;
            this.startHidden = startHidden;
            pendingStart = startRequested;
            settings = settingsStore.Load(out loadNotice);
            engine = new MultiSessionEngine(executable);
            liveTargets = new LiveTargetService(executable);
            Text = "AutoContinue · Claude 自动继续";
            Name = "AutoContinueMainWindow";
            Font = new Font("Microsoft YaHei UI", 9F);
            ClientSize = new Size(1140, 810);
            MinimumSize = new Size(1000, 740);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = UiPalette.Canvas;
            ForeColor = Ink;
            DoubleBuffered = true;
            try
            {
                using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("AutoContinue.ico"))
                {
                    if (stream != null)
                    {
                        // Icon copies the complete ICO data; later size selections
                        // retain access to all frames after the resource stream closes.
                        applicationIcon = new Icon(stream);
                        Icon = applicationIcon;
                    }
                }
                BuildInterface();
                targetList.ShowWindowRequested += async delegate(TargetProcess target) { await ShowTargetWindow(target); };
                LoadValues();
                BuildTray();
                engine.Log += OnEngineLog;
                engine.Changed += OnEngineChanged;
                ipcTimer.Interval = 150;
                ipcTimer.Tick += delegate { if (channel != null) { string command = channel.Read(); if (command != null) HandleCommand(command); } };
                snapshotTimer.Interval = 1000;
                snapshotTimer.Tick += delegate { UpdateSnapshot(engine.Snapshot); };
                titleTimer.Interval = 2000;
                titleTimer.Tick += async delegate { await RefreshTargetTitles(); };
                saveTimer.Interval = 600;
                saveTimer.Tick += delegate { saveTimer.Stop(); SaveValues(false); };
                Shown += OnShown;
                FormClosing += OnClosing;
                Resize += delegate { if (initialized && WindowState == FormWindowState.Minimized && closeToTrayCheck.Checked) HideToTray(); };
                // Apply scaling after the complete 96-DPI layout exists. Doing it earlier
                // updates the baseline before children are added and clips text at 150%.
                AutoScaleDimensions = new SizeF(96F, 96F);
                AutoScaleMode = AutoScaleMode.Dpi;
                loading = false;
                ResumeLayout(false);
                PerformLayout();
            }
            catch
            {
                // Construction failures never reach OnFormClosed. Dispose also
                // releases a partially created tray and any owned brand bitmap.
                Dispose();
                throw;
            }
        }

        private void LoadValues()
        {
            messageBox.Text = settings.Message;
            idleInput.Value = settings.IdleSeconds;
            cooldownInput.Value = settings.CooldownSeconds;
            intervalInput.Value = settings.CheckIntervalSeconds;
            delayInput.Value = settings.StartupDelaySeconds;
            maxInput.Value = settings.MaxSends;
            transcriptBox.Text = settings.TranscriptPath;
            idleTitleCheck.Checked = settings.RequireIdleTitle;
            replaceInputCheck.Checked = settings.ReplaceExistingInput;
            forceInputCheck.Checked = settings.ForceReplaceInput;
            previewCheck.Checked = settings.DryRun;
            ignoreTranscriptCheck.Checked = settings.IgnoreTranscript;
            closeToTrayCheck.Checked = settings.CloseToTray;
            try { startupCheck.Checked = StartupRegistration.IsEnabled(); }
            catch { startupCheck.Checked = false; }
            List<TargetProcess> initial = new List<TargetProcess>();
            if (settings.SelectedTargets != null) initial.AddRange(settings.SelectedTargets);
            if (initial.Count == 0 && settings.PinnedPid > 0)
                initial.Add(new TargetProcess { Id = settings.PinnedPid, StartTimeUtcTicks = settings.PinnedStartTimeUtcTicks, Title = "上次选择 · 待刷新" });
            targetList.SetTargets(initial, initial);
            UpdateTargetSelection();
            UpdateProtectionSummary();
        }

        private void BuildTray()
        {
            // Assign components to fields before populating them so a failed
            // constructor still has an explicit cleanup owner.
            tray = new NotifyIcon();
            ModernContextMenu menu = new ModernContextMenu();
            tray.ContextMenuStrip = menu;
            menu.AddAction("打开运行面板", UiGlyph.Dashboard, null, delegate { ShowWindow(); SelectPage(0); });
            menu.Items.Add(new ToolStripSeparator());
            trayToggle = menu.AddAction("开始运行", UiGlyph.Play, "Ctrl+Alt+P", delegate { ToggleRunning(); });
            trayPause = menu.AddAction("立即暂停", UiGlyph.Pause, "Ctrl+Alt+Q", delegate { PauseRunning(); });
            menu.AddAction("运行设置", UiGlyph.Settings, null, delegate { ShowWindow(); SelectPage(1); });
            menu.Items.Add(new ToolStripSeparator());
            menu.AddAction("退出软件", UiGlyph.Link, null, delegate { ExitApplication(); });
            // NotifyIcon sends a single HICON to the shell; it does not choose
            // the small frame from the Form's multi-frame Icon automatically.
            // This is a system-size baseline, not per-taskbar-monitor DPI tracking.
            trayIcon = new Icon(applicationIcon ?? Icon ?? SystemIcons.Application, SystemInformation.SmallIconSize);
            tray.Icon = trayIcon;
            tray.Text = "AutoContinue · 已暂停";
            tray.DoubleClick += delegate { ShowWindow(); };
            tray.BalloonTipClicked += delegate { ShowWindow(); };
            tray.Visible = channel != null;
        }

        private async void OnShown(object sender, EventArgs e)
        {
            initialized = true;
            Rectangle work = Screen.FromControl(this).WorkingArea;
            Size fitted = new Size(Math.Min(Width, work.Width - 24), Math.Min(Height, work.Height - 24));
            if (fitted != Size)
            {
                MinimumSize = new Size(Math.Min(MinimumSize.Width, fitted.Width), Math.Min(MinimumSize.Height, fitted.Height));
                Size = fitted;
                Location = new Point(work.Left + (work.Width - Width) / 2, work.Top + (work.Height - Height) / 2);
            }
            if (channel != null) ipcTimer.Start();
            snapshotTimer.Start();
            titleTimer.Start();
            bool toggleRegistered = channel == null || RegisterHotKey(Handle, 1, 0x4003, (uint)Keys.P);
            bool pauseRegistered = channel == null || RegisterHotKey(Handle, 2, 0x4003, (uint)Keys.Q);
            AppendLog("软件已打开，当前暂停。开始后只续发消息，不暂停或终止 Claude 本身。");
            if (!toggleRegistered) AppendLog("Ctrl+Alt+P 已被其他程序占用，可使用主按钮或托盘菜单。");
            if (!pauseRegistered) AppendLog("Ctrl+Alt+Q 已被其他程序占用，可使用主按钮或托盘菜单暂停。");
            if (loadNotice != null) AppendLog(loadNotice);
            UpdateSnapshot(engine.Snapshot);
            if (startHidden) { firstTrayNotice = true; Hide(); }
            await RefreshTargets();
            if (pendingStart && !exiting) { pendingStart = false; StartRunning(); }
        }

        private async Task RefreshTargets()
        {
            if (engine.IsRunning || exiting || IsDisposed) return;
            if (refreshing) { pendingDiscovery = true; return; }
            pendingDiscovery = false;
            refreshing = true;
            discovering = true;
            refreshButton.Enabled = false;
            try
            {
                List<TargetProcess> targets = await liveTargets.GetTargetsAsync(titleCancellation.Token);
                if (IsDisposed || exiting || engine.IsRunning) return;
                List<TargetProcess> previous = targetList.SelectedTargets;
                int discoveredCount = targets.Count;
                bool wasLoading = loading;
                loading = true;
                try
                {
                    foreach (TargetProcess old in previous)
                    {
                        bool found = targets.Exists(delegate(TargetProcess target) { return target.Id == old.Id && target.StartTimeUtcTicks == old.StartTimeUtcTicks; });
                        if (!found) targets.Add(new TargetProcess { Id = old.Id, StartTimeUtcTicks = old.StartTimeUtcTicks, Title = "此会话已退出 · 可取消选择" });
                    }
                    targetList.SetTargets(targets, previous);
                    UpdateTargetSelection();
                }
                finally { loading = wasLoading; }
                AppendLog(discoveredCount == 0 ? "当前未发现 Claude 会话，打开 Claude 后点击刷新。" : "已发现 " + discoveredCount + " 个 Claude 会话" + (discoveredCount > 1 ? "，可勾选多个会话同时运行。" : "。"));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!exiting && !IsDisposed) AppendLog("刷新会话遇到问题：" + ex.Message); }
            finally
            {
                refreshing = false;
                discovering = false;
                if (!IsDisposed && !exiting) refreshButton.Enabled = !engine.IsRunning;
            }
            if (pendingDiscovery && !exiting && !IsDisposed) await RefreshTargets();
        }

        private async Task RefreshTargetTitles()
        {
            // 与手动发现共用单轮门闩；仅原位刷新身份相同的行，不改勾选或滚动位置。
            if (refreshing || exiting || IsDisposed || !initialized || !Visible) return;
            refreshing = true;
            try
            {
                List<TargetProcess> targets = await liveTargets.GetTargetsAsync(titleCancellation.Token);
                if (!exiting && !IsDisposed) targetList.RefreshTitles(targets);
            }
            catch (OperationCanceledException) { }
            catch (Exception)
            {
                // 单次发现失败不清掉已有标题，更不影响发送 worker；下一轮继续。
            }
            finally { refreshing = false; }
            if (pendingDiscovery && !exiting && !IsDisposed) await RefreshTargets();
        }

        private async Task ShowTargetWindow(TargetProcess target)
        {
            if (exiting || IsDisposed) return;
            targetList.SetWindowRequestPending(target, true);
            try
            {
                HelperResponse response = await liveTargets.ReadWindowAsync(target, titleCancellation.Token);
                if (exiting || IsDisposed || titleCancellation.IsCancellationRequested) return;
                AppendLog("[PID " + target.Id + "] " + TargetWindowActivation.Activate(target, response));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!exiting && !IsDisposed) AppendLog("窗口定位暂未完成：" + ex.Message); }
            finally { if (!exiting && !IsDisposed) targetList.SetWindowRequestPending(target, false); }
        }

        private AppSettings ReadValues()
        {
            List<TargetProcess> selected = targetList.SelectedTargets;
            TargetProcess target = selected.Count == 1 ? selected[0] : null;
            return new AppSettings
            {
                Message = messageBox.Text,
                IdleSeconds = (int)idleInput.Value,
                CooldownSeconds = (int)cooldownInput.Value,
                CheckIntervalSeconds = (int)intervalInput.Value,
                StartupDelaySeconds = (int)delayInput.Value,
                MaxSends = (int)maxInput.Value,
                SelectedTargets = selected,
                PinnedPid = target == null ? 0 : target.Id,
                PinnedStartTimeUtcTicks = target == null ? 0 : target.StartTimeUtcTicks,
                TranscriptPath = transcriptBox.Text.Trim(),
                RequireIdleTitle = idleTitleCheck.Checked,
                RequireVimInsert = false,
                ReplaceExistingInput = replaceInputCheck.Checked,
                ForceReplaceInput = forceInputCheck.Checked,
                DryRun = previewCheck.Checked,
                IgnoreTranscript = ignoreTranscriptCheck.Checked,
                CloseToTray = closeToTrayCheck.Checked
            };
        }

        private bool SaveValues(bool showError)
        {
            if (loading) return false;
            AppSettings current = ReadValues();
            string validation = current.Validate();
            if (validation != null)
            {
                if (showError) MessageBox.Show(this, validation, "检查设置", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            try { settingsStore.Save(current); settings = current; return true; }
            catch (Exception ex)
            {
                AppendLog("设置保存失败：" + ex.Message);
                if (showError) MessageBox.Show(this, "设置保存失败，请检查数据目录的写入权限。", "AutoContinue", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }

        private void OnSettingChanged(object sender, EventArgs e)
        {
            if (loading || exiting) return;
            saveTimer.Stop();
            saveTimer.Start();
            if (previewCheck != null && modeLabel != null) modeLabel.Text = previewCheck.Checked ? "预演模式 · 不发送" : "暂停只停止续发，不打断 Claude 当前任务";
            UpdateProtectionSummary();
            replaceInputCheck.Enabled = !engine.IsRunning && !forceInputCheck.Checked;
        }

        private void OnStartupChanged(object sender, EventArgs e)
        {
            if (loading) return;
            try
            {
                StartupRegistration.SetEnabled(startupCheck.Checked, AppPaths.LauncherPath);
                AppendLog(startupCheck.Checked ? "已启用登录后打开到托盘；启动后仍保持暂停。" : "已关闭登录启动。");
            }
            catch (Exception ex)
            {
                loading = true;
                startupCheck.Checked = !startupCheck.Checked;
                loading = false;
                AppendLog("登录启动设置失败：" + ex.Message);
            }
        }

        private void ToggleRunning() { pendingStart = false; if (engine.IsRunning) PauseRunning(); else StartRunning(); }

        private void PauseRunning() { pendingStart = false; engine.Pause(); UpdateSnapshot(engine.Snapshot); }

        private void StartRunning()
        {
            if (engine.IsRunning || exiting) return;
            if (!SaveValues(true)) { ShowWindow(); return; }
            try { engine.Start(settings.Clone()); UpdateSnapshot(engine.Snapshot); }
            catch (Exception ex) { AppendLog("启动监控遇到问题：" + ex.Message); }
        }

        public void PauseForError() { pendingStart = false; engine.Pause(); if (!IsDisposed) UpdateSnapshot(engine.Snapshot); }

        private void OnEngineLog(string message)
        {
            string line = logger.Write(message);
            Post(delegate { AddLogLine(line); });
        }

        private void AppendLog(string message) { AddLogLine(logger.Write(message)); }

        private void AddLogLine(string line)
        {
            if (IsDisposed || logBox.IsDisposed) return;
            if (logBox.TextLength > 60000)
            {
                int boundary = logBox.Text.IndexOf('\n', Math.Min(16000, logBox.TextLength - 1));
                if (boundary >= 0) { logBox.Select(0, boundary + 1); logBox.SelectedText = String.Empty; }
            }
            logBox.SelectionStart = logBox.TextLength;
            logBox.SelectionColor = line.Contains("已发送") || line.Contains("模拟") ? Green : line.Contains("失败") || line.Contains("异常") ? Color.FromArgb(184, 82, 49) : Muted;
            logBox.AppendText(line + Environment.NewLine);
            logBox.ScrollToCaret();
        }

        private void OnEngineChanged(EngineSnapshot snapshot)
        {
            // 合并高频多会话通知，避免 UI 消息队列挤占滚轮绘制。
            if (System.Threading.Interlocked.Exchange(ref snapshotPosted, 1) != 0) return;
            Post(delegate { System.Threading.Interlocked.Exchange(ref snapshotPosted, 0); UpdateSnapshot(engine.Snapshot); });
        }

        private void Post(Action action)
        {
            if (IsDisposed || Disposing || !IsHandleCreated || exiting) return;
            try { BeginInvoke(action); }
            catch (InvalidOperationException) { }
        }

        private void UpdateSnapshot(EngineSnapshot snapshot)
        {
            if (snapshot == null || IsDisposed) return;
            bool running = snapshot.Running;
            stateLabel.Text = running ? (previewCheck.Checked ? "预演监控中" : "自动续发已开启") : "已暂停";
            stateLabel.ForeColor = running ? Green : Ink;
            detailLabel.Text = String.IsNullOrWhiteSpace(snapshot.Status) || snapshot.Status == "已暂停" ? "自动续发已暂停，Claude 当前任务照常运行。" : snapshot.Status;
            tips.SetToolTip(detailLabel, detailLabel.Text);
            countLabel.Text = snapshot.SendCount + " 次";
            lastLabel.Text = snapshot.LastSendLocal.HasValue ? snapshot.LastSendLocal.Value.ToString("HH:mm:ss") : "—";
            int sessionCount = snapshot.Sessions == null ? 0 : snapshot.Sessions.Count;
            connectionLabel.Text = running && sessionCount > 0 ? sessionCount + " 个会话" : targetList.SelectedTargets.Count > 0 ? targetList.SelectedTargets.Count + " 个已选" : "自动识别";
            targetList.ApplySnapshot(snapshot.Sessions);
            tips.SetToolTip(connectionLabel, snapshot.TargetTitle ?? "");
            timingLabel.Text = running ? Math.Max(0, snapshot.NextCheckSeconds) + " 秒" : "—";
            if (running && snapshot.QuietSeconds.HasValue) tips.SetToolTip(timingLabel, "会话活动静默 " + Math.Max(0, snapshot.QuietSeconds.Value).ToString("0") + " 秒");
            startButton.Text = running ? "暂停运行" : "开始运行";
            ((ModernButton)startButton).Glyph = running ? UiGlyph.Pause : UiGlyph.Play;
            heroGlyph.Glyph = running ? UiGlyph.Play : UiGlyph.Pause;
            heroGlyph.GlyphColor = running ? Green : Blue;
            startButton.BackColor = running ? UiPalette.AccentSoft : Blue;
            startButton.ForeColor = running ? Blue : Color.White;
            startButton.FlatAppearance.MouseOverBackColor = running ? UiPalette.SoftPressed : UiPalette.AccentHover;
            startButton.FlatAppearance.MouseDownBackColor = running ? UiPalette.SoftPressed : UiPalette.AccentPressed;
            targetList.SelectionEnabled = !running;
            selectAllButton.Enabled = !running;
            messageBox.Enabled = !running;
            replaceInputCheck.Enabled = !running && !forceInputCheck.Checked;
            forceInputCheck.Enabled = !running;
            settingsPanel.Enabled = !running;
            // 标题轮询是后台只读操作，不让每两秒的刷新把按钮闪成禁用。
            // 若用户在轮询中点击，pendingDiscovery 会在本轮结束后执行发现。
            refreshButton.Enabled = !running && !discovering;
            checkButton.Enabled = running;
            resetButton.Enabled = !running;
            trayToggle.Text = running ? "暂停运行" : "开始运行";
            trayToggle.Tag = running ? UiGlyph.Pause : UiGlyph.Play;
            trayPause.Enabled = running;
            tray.Text = running ? (previewCheck.Checked ? "AutoContinue · 预演监控中" : "AutoContinue · 自动续发已开启") : "AutoContinue · 已暂停";
            modeLabel.Text = previewCheck.Checked ? "预演模式 · 不发送文字，模拟也计入次数" : "暂停只停止续发，不打断 Claude 当前任务";
            UpdateProtectionSummary();
        }

        protected override void WndProc(ref System.Windows.Forms.Message m)
        {
            if (m.Msg == 0x0312)
            {
                if (m.WParam.ToInt32() == 1) ToggleRunning();
                else if (m.WParam.ToInt32() == 2) PauseRunning();
            }
            base.WndProc(ref m);
        }

        private void HandleCommand(string command)
        {
            if (command == "show") ShowWindow();
            else if (command == "pause") PauseRunning();
            else if (command == "start") StartRunning();
            else if (command == "toggle") ToggleRunning();
            else if (command == "check") engine.CheckNow();
            else if (command == "exit") ExitApplication();
        }

        private async void ShowWindow()
        {
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            if (initialized) await RefreshTargetTitles();
        }

        private void HideToTray()
        {
            Hide();
            if (!firstTrayNotice)
            {
                firstTrayNotice = true;
                tray.ShowBalloonTip(2500, "AutoContinue 已收起", engine.IsRunning ? "自动续发继续运行。右键托盘或按 Ctrl+Alt+Q 暂停。" : "当前保持暂停。双击托盘图标可打开窗口。", ToolTipIcon.Info);
            }
        }

        private void OpenPath(string path)
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception ex) { AppendLog("打开文件遇到问题：" + ex.Message); }
        }

        private void ExitApplication() { pendingStart = false; exiting = true; engine.Pause(); Close(); }

        private void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing && closeToTrayCheck.Checked)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            exiting = true;
            titleCancellation.Cancel();
            engine.Pause();
            saveTimer.Stop();
            titleTimer.Stop();
            SaveValues(false);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            ipcTimer.Stop();
            snapshotTimer.Stop();
            saveTimer.Stop();
            UnregisterHotKey(Handle, 1);
            UnregisterHotKey(Handle, 2);
            engine.Log -= OnEngineLog;
            engine.Changed -= OnEngineChanged;
            engine.Dispose();
            DisposeTrayResources();
            ipcTimer.Dispose();
            snapshotTimer.Dispose();
            saveTimer.Dispose();
            titleTimer.Dispose();
            tips.Dispose();
            UiIcons.DisposeCache();
            logger.Write("软件已退出，自动续发已停止。");
            base.OnFormClosed(e);
        }

        private void DisposeTrayResources()
        {
            NotifyIcon currentTray = tray;
            tray = null;
            try
            {
                if (currentTray != null)
                {
                    ContextMenuStrip menu = currentTray.ContextMenuStrip;
                    try
                    {
                        currentTray.Visible = false;
                        currentTray.Icon = null;
                        currentTray.ContextMenuStrip = null;
                    }
                    finally
                    {
                        try { currentTray.Dispose(); }
                        finally { if (menu != null) menu.Dispose(); }
                    }
                }
            }
            finally
            {
                Icon ownedTrayIcon = trayIcon;
                trayIcon = null;
                if (ownedTrayIcon != null) ownedTrayIcon.Dispose();
            }
        }

        protected override void Dispose(bool disposing)
        {
            Icon ownedApplicationIcon = disposing ? applicationIcon : null;
            if (disposing) applicationIcon = null;
            if (disposing && !runtimeDisposed)
            {
                runtimeDisposed = true;
                exiting = true;
                pendingStart = false;
                titleCancellation.Cancel();
                if (liveTargets != null) liveTargets.Dispose();
                if (engine != null)
                {
                    engine.Log -= OnEngineLog;
                    engine.Changed -= OnEngineChanged;
                    engine.Dispose();
                }
                titleTimer.Dispose();
                snapshotTimer.Dispose();
                saveTimer.Dispose();
                ipcTimer.Dispose();
                tips.Dispose();
                titleCancellation.Dispose();
            }
            try
            {
                try { if (disposing) DisposeTrayResources(); }
                finally
                {
                    // Detach the public property before destroying its HICON.
                    // Shared dialog references remain valid through base disposal.
                    if (ownedApplicationIcon != null && Object.ReferenceEquals(Icon, ownedApplicationIcon))
                        Icon = null;
                }
            }
            finally
            {
                try { base.Dispose(disposing); }
                finally
                {
                    // Base disposal closes owned dialogs and child controls first.
                    // The license dialog shares this Icon but never owns it.
                    if (ownedApplicationIcon != null) ownedApplicationIcon.Dispose();
                }
            }
        }
    }
}
