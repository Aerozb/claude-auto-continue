using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace AutoContinueApp
{
    internal sealed partial class MainForm
    {
        private Panel pageHost, dashboardPage, preferencesPage, methodsPage;
        private ModernButton overviewNav, settingsNav, methodsNav;
        private Label pageTitle, pageSubtitle, titleGuardLabel, logGuardLabel;
        private GlyphView heroGlyph;
        private BrandView brandMark;

        private static Label LabelOf(string text, float size, Color color, bool bold)
        {
            return new Label { Text = text, AutoSize = false, ForeColor = color, BackColor = Color.Transparent,
                Font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
                TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill, Margin = Padding.Empty };
        }

        private static ModernButton ButtonOf(string text, bool primary)
        {
            ModernButton button = new ModernButton { Text = text, Height = 36, Width = 114,
                FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
                BackColor = primary ? Blue : Color.White, ForeColor = primary ? Color.White : Ink,
                Margin = new Padding(0, 0, 8, 0), UseVisualStyleBackColor = false };
            button.FlatAppearance.BorderSize = primary ? 0 : 1;
            button.FlatAppearance.BorderColor = Edge;
            button.FlatAppearance.MouseOverBackColor = primary ? UiPalette.AccentHover : UiPalette.SoftHover;
            button.FlatAppearance.MouseDownBackColor = primary ? UiPalette.AccentPressed : UiPalette.SoftPressed;
            return button;
        }

        private static ModernPanel Card()
        {
            return new ModernPanel { Dock = DockStyle.Fill, BackColor = Color.White, BorderColor = Edge,
                CornerRadius = 16, Padding = new Padding(18), Margin = new Padding(0, 0, 0, 12) };
        }

        private static TableLayoutPanel Grid(int columns, int rows)
        {
            TableLayoutPanel grid = new BufferedTableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = columns, RowCount = rows,
                BackColor = Color.Transparent, Margin = Padding.Empty, Padding = Padding.Empty };
            // A single auto-sized row can inherit a nested panel's preferred height
            // (often 100px) and hide centered content inside a 30px header. These
            // one-dimensional containers must use the space assigned by the page.
            if (columns == 1) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            if (rows == 1) grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            return grid;
        }

        private static Control IconHeading(string title, UiGlyph glyph)
        {
            TableLayoutPanel row = Grid(2, 1);
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 28));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.Controls.Add(new GlyphView { Glyph = glyph, GlyphColor = Blue, Dock = DockStyle.Fill, Margin = new Padding(0, 5, 9, 5) }, 0, 0);
            row.Controls.Add(LabelOf(title, 10F, Ink, true), 1, 0);
            return row;
        }

        private static ModernPanel FieldFrame(Control input)
        {
            input.Font = new Font("Microsoft YaHei UI", 9.5F);
            ModernPanel frame = new ModernFieldFrame(input) { Dock = DockStyle.Fill, Margin = Padding.Empty };
            return frame;
        }

        private void BuildInterface()
        {
            Panel viewport = new BufferedScrollPanel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = UiPalette.Canvas };
            TableLayoutPanel shell = Grid(2, 1);
            shell.MinimumSize = new Size(980, 680);
            viewport.AutoScrollMinSize = shell.MinimumSize;
            viewport.Layout += delegate {
                if (viewport.AutoScrollMinSize != shell.MinimumSize)
                    viewport.AutoScrollMinSize = shell.MinimumSize;
            };
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 184));
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            viewport.Controls.Add(shell);
            Controls.Add(viewport);
            shell.Controls.Add(BuildSidebar(), 0, 0);

            TableLayoutPanel main = Grid(1, 5);
            main.Padding = new Padding(24, 12, 24, 6);
            main.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
            main.RowStyles.Add(new RowStyle(SizeType.Absolute, 98));
            main.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
            main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            main.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
            shell.Controls.Add(main, 1, 0);

            TableLayoutPanel header = Grid(2, 2);
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 116));
            header.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            header.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            pageTitle = LabelOf("运行概览", 19, Ink, true);
            pageSubtitle = LabelOf("让任务继续，把节奏留给你。", 9, Muted, false);
            header.Controls.Add(pageTitle, 0, 0);
            header.Controls.Add(pageSubtitle, 0, 1);
            ModernSwitch pin = new ModernSwitch { Text = "窗口置顶", Dock = DockStyle.Fill, Margin = Padding.Empty, AccessibleName = "窗口置顶" };
            pin.CheckedChanged += delegate { TopMost = pin.Checked; };
            header.Controls.Add(pin, 1, 0);
            Label local = LabelOf("本机独立  /  v2.3.0", 8, Muted, false);
            local.TextAlign = ContentAlignment.MiddleRight;
            header.Controls.Add(local, 1, 1);
            main.Controls.Add(header, 0, 0);

            ModernPanel hero = Card();
            hero.BackColor = UiPalette.AccentSoft;
            hero.GradientEndColor = Color.White;
            hero.BorderColor = UiPalette.Edge;
            hero.Padding = new Padding(18, 7, 18, 7);
            TableLayoutPanel heroLayout = Grid(3, 1);
            heroLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 58));
            heroLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            heroLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160));
            ModernPanel mark = new ModernPanel { BackColor = UiPalette.SoftPressed, DrawBorder = false,
                CornerRadius = 15, Width = 46, Height = 46, Anchor = AnchorStyles.Left, Margin = Padding.Empty, Padding = new Padding(11) };
            heroGlyph = new GlyphView { Dock = DockStyle.Fill, Glyph = UiGlyph.Pause, GlyphColor = Blue };
            mark.Controls.Add(heroGlyph);
            heroLayout.Controls.Add(mark, 0, 0);
            TableLayoutPanel words = Grid(1, 3);
            words.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
            words.RowStyles.Add(new RowStyle(SizeType.Absolute, 23));
            words.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            stateLabel = LabelOf("已暂停", 19, Ink, true);
            detailLabel = LabelOf("准备就绪，选择会话后开始运行。", 9, Muted, false);
            detailLabel.AutoEllipsis = true;
            modeLabel = LabelOf("暂停只停止续发，不打断 Claude 当前任务", 8.5F, Muted, false);
            modeLabel.AutoEllipsis = true;
            words.Controls.Add(stateLabel, 0, 0);
            words.Controls.Add(detailLabel, 0, 1);
            words.Controls.Add(modeLabel, 0, 2);
            heroLayout.Controls.Add(words, 1, 0);
            TableLayoutPanel primaryAction = Grid(1, 2);
            primaryAction.Padding = new Padding(12, 3, 0, 0);
            primaryAction.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            primaryAction.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            startButton = ButtonOf("开始运行", true);
            ((ModernButton)startButton).Glyph = UiGlyph.Play;
            startButton.Dock = DockStyle.Fill;
            startButton.Margin = Padding.Empty;
            startButton.Font = new Font(Font.FontFamily, 10.5F, FontStyle.Bold);
            startButton.AccessibleName = "开始或暂停自动续发";
            startButton.Click += delegate { ToggleRunning(); };
            primaryAction.Controls.Add(startButton, 0, 0);
            Label shortcut = LabelOf("Ctrl + Alt + P", 8, Muted, false);
            shortcut.TextAlign = ContentAlignment.MiddleCenter;
            primaryAction.Controls.Add(shortcut, 0, 1);
            heroLayout.Controls.Add(primaryAction, 2, 0);
            hero.Controls.Add(heroLayout);
            main.Controls.Add(hero, 0, 1);

            TableLayoutPanel metrics = Grid(4, 1);
            for (int i = 0; i < 4; i++) metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            metrics.Controls.Add(Metric("本轮触发", UiGlyph.Check, out countLabel, false), 0, 0);
            metrics.Controls.Add(Metric("最近触发", UiGlyph.Clock, out lastLabel, false), 1, 0);
            metrics.Controls.Add(Metric("目标会话", UiGlyph.Terminal, out connectionLabel, false), 2, 0);
            metrics.Controls.Add(Metric("下次检查", UiGlyph.Refresh, out timingLabel, true), 3, 0);
            tips.SetToolTip(countLabel, "实际发送与预演模拟都计入本轮触发次数。暂停后可重置。");
            main.Controls.Add(metrics, 0, 2);

            pageHost = new BufferedPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = UiPalette.Canvas };
            dashboardPage = new BufferedPanel { Dock = DockStyle.Fill, BackColor = UiPalette.Canvas, Name = "DashboardPage", AccessibleName = "运行概览页面" };
            preferencesPage = new BufferedPanel { Dock = DockStyle.Fill, BackColor = UiPalette.Canvas, Name = "PreferencesPage", AccessibleName = "运行设置页面" };
            methodsPage = new BufferedPanel { Dock = DockStyle.Fill, BackColor = UiPalette.Canvas, Name = "MethodsPage", AccessibleName = "工作原理页面" };
            BuildDashboard(dashboardPage);
            BuildSettings(preferencesPage);
            BuildMethods(methodsPage);
            pageHost.Controls.AddRange(new Control[] { dashboardPage, preferencesPage, methodsPage });
            main.Controls.Add(pageHost, 0, 3);
            hotkeyLabel = LabelOf("Ctrl + Alt + Q  立即暂停     ·     参数自动保存     ·     运行时锁定编辑", 8, Muted, false);
            main.Controls.Add(hotkeyLabel, 0, 4);
            SelectPage(0);
        }

        private Control BuildSidebar()
        {
            TableLayoutPanel rail = Grid(1, 7);
            rail.BackColor = UiPalette.Sidebar;
            rail.Padding = new Padding(16, 22, 16, 16);
            rail.RowStyles.Add(new RowStyle(SizeType.Absolute, 87));
            rail.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            rail.RowStyles.Add(new RowStyle(SizeType.Absolute, 158));
            rail.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            rail.RowStyles.Add(new RowStyle(SizeType.Absolute, 82));
            rail.RowStyles.Add(new RowStyle(SizeType.Absolute, 96));
            rail.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));

            TableLayoutPanel brand = Grid(1, 3);
            brand.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            brand.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
            brand.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
            brandMark = new BrandView { Name = "AutoContinueBrandMark", Dock = DockStyle.Left, Width = 36, Margin = Padding.Empty };
            brand.Controls.Add(brandMark, 0, 0);
            brand.Controls.Add(LabelOf("AutoContinue", 14, Blue, true), 0, 1);
            brand.Controls.Add(LabelOf("CLAUDE COMPANION", 7.2F, Muted, false), 0, 2);
            rail.Controls.Add(brand, 0, 0);
            rail.Controls.Add(LabelOf("工作空间", 8, Muted, false), 0, 1);
            TableLayoutPanel navigation = Grid(1, 3);
            for (int i = 0; i < 3; i++) navigation.RowStyles.Add(new RowStyle(SizeType.Percent, 33.333F));
            overviewNav = Navigation("运行概览", UiGlyph.Dashboard, 0);
            settingsNav = Navigation("运行设置", UiGlyph.Settings, 1);
            methodsNav = Navigation("工作原理", UiGlyph.Info, 2);
            navigation.Controls.Add(overviewNav, 0, 0);
            navigation.Controls.Add(settingsNav, 0, 1);
            navigation.Controls.Add(methodsNav, 0, 2);
            rail.Controls.Add(navigation, 0, 2);
            Label note = LabelOf("共享软件，独立运行。\n每台电脑各有自己的设置。", 8.5F, Muted, false);
            rail.Controls.Add(note, 0, 4);
            TableLayoutPanel utilities = Grid(1, 3);
            for (int i = 0; i < 3; i++) utilities.RowStyles.Add(new RowStyle(SizeType.Percent, 33.333F));
            ModernButton data = RailAction("数据目录", UiGlyph.Folder);
            data.Click += delegate { Directory.CreateDirectory(AppPaths.DataDirectory); OpenPath(AppPaths.DataDirectory); };
            ModernButton hide = RailAction("收起到托盘", UiGlyph.Tray);
            hide.Click += delegate { HideToTray(); };
            ModernButton license = RailAction("开源许可", UiGlyph.Link);
            license.Click += delegate { ShowLicenses(); };
            utilities.Controls.Add(data, 0, 0);
            utilities.Controls.Add(hide, 0, 1);
            utilities.Controls.Add(license, 0, 2);
            rail.Controls.Add(utilities, 0, 5);
            rail.Controls.Add(LabelOf("WINDOWS   /   2.3.0", 7.3F, Muted, false), 0, 6);
            return rail;
        }

        private ModernButton Navigation(string text, UiGlyph glyph, int page)
        {
            ModernButton button = RailAction(text, glyph);
            button.NavigationStyle = true;
            button.Font = new Font(Font.FontFamily, 10, FontStyle.Bold);
            button.Margin = new Padding(0, 3, 0, 5);
            button.FlatAppearance.CheckedBackColor = UiPalette.AccentSoft;
            button.Click += delegate { SelectPage(page); };
            return button;
        }

        private ModernButton RailAction(string text, UiGlyph glyph)
        {
            ModernButton button = ButtonOf(text, false);
            button.Glyph = glyph;
            button.TextAlign = ContentAlignment.MiddleLeft;
            button.Dock = DockStyle.Fill;
            button.BackColor = UiPalette.Sidebar;
            button.ForeColor = Muted;
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = UiPalette.SoftHover;
            button.FlatAppearance.MouseDownBackColor = UiPalette.AccentSoft;
            button.Margin = Padding.Empty;
            return button;
        }

        private void SelectPage(int index)
        {
            if (pageHost == null) return;
            Panel[] pages = { dashboardPage, preferencesPage, methodsPage };
            ModernButton[] navigation = { overviewNav, settingsNav, methodsNav };
            for (int i = 0; i < pages.Length; i++)
            {
                pages[i].Visible = i == index;
                navigation[i].Selected = i == index;
                navigation[i].ForeColor = i == index ? Blue : Muted;
            }
            pages[index].BringToFront();
            string[] titles = { "运行概览", "运行设置", "工作原理" };
            string[] subtitles = { "让任务继续，把节奏留给你。", "控制节奏与发送条件，修改后自动保存。", "知道为什么继续，也知道什么时候应该等待。" };
            pageTitle.Text = titles[index];
            pageSubtitle.Text = subtitles[index];
        }

        private Control Metric(string title, UiGlyph glyph, out Label value, bool last)
        {
            ModernPanel card = Card();
            card.Padding = new Padding(14, 6, 14, 6);
            card.Margin = new Padding(0, 0, last ? 0 : 10, 12);
            TableLayoutPanel content = Grid(2, 2);
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 18));
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, 23));
            content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            content.Controls.Add(LabelOf(title, 8.5F, Muted, false), 0, 0);
            content.Controls.Add(new GlyphView { Glyph = glyph, GlyphColor = Muted, Dock = DockStyle.Fill, Margin = new Padding(2, 4, 0, 4) }, 1, 0);
            value = LabelOf("—", 16, Ink, true);
            value.AccessibleName = title;
            value.AutoEllipsis = true;
            content.Controls.Add(value, 0, 1);
            content.SetColumnSpan(value, 2);
            card.Controls.Add(content);
            return card;
        }

        private void BuildDashboard(Control parent)
        {
            TableLayoutPanel body = Grid(1, 3);
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 244));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            parent.Controls.Add(body);
            inputPanel = new BufferedPanel { Dock = DockStyle.Fill, BackColor = UiPalette.Canvas, Margin = Padding.Empty };
            TableLayoutPanel setup = Grid(2, 1);
            setup.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
            setup.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
            inputPanel.Controls.Add(setup);
            body.Controls.Add(inputPanel, 0, 0);

            ModernPanel sessions = Card();
            sessions.Padding = new Padding(14, 10, 14, 10);
            sessions.Margin = new Padding(0, 0, 12, 12);
            TableLayoutPanel sessionGrid = Grid(1, 3);
            sessionGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            sessionGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            sessionGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
            TableLayoutPanel sessionHeader = Grid(3, 1);
            sessionHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            sessionHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 54));
            sessionHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76));
            sessionHeader.Controls.Add(IconHeading("目标会话", UiGlyph.Terminal), 0, 0);
            ModernButton all = ButtonOf("全选", false);
            selectAllButton = all;
            all.Dock = DockStyle.Fill;
            all.Margin = new Padding(0, 0, 5, 4);
            all.FlatAppearance.BorderSize = 0;
            all.Click += delegate { targetList.SelectAll(targetList.SelectedTargets.Count != targetList.TargetCount); };
            refreshButton = ButtonOf("刷新", false);
            ((ModernButton)refreshButton).Glyph = UiGlyph.Refresh;
            refreshButton.AccessibleName = "刷新会话";
            refreshButton.Dock = DockStyle.Fill;
            refreshButton.Margin = new Padding(0, 0, 0, 4);
            refreshButton.Click += async delegate { await RefreshTargets(); };
            sessionHeader.Controls.Add(all, 1, 0);
            sessionHeader.Controls.Add(refreshButton, 2, 0);
            sessionGrid.Controls.Add(sessionHeader, 0, 0);
            targetList = new ModernSessionList { Dock = DockStyle.Fill, Margin = Padding.Empty,
                AccessibleName = "Claude 会话多选列表", Font = new Font(Font.FontFamily, 8.8F) };
            targetList.SelectionChanged += delegate { UpdateTargetSelection(); OnSettingChanged(targetList, EventArgs.Empty); };
            sessionGrid.Controls.Add(targetList, 0, 1);
            targetSelectionLabel = LabelOf("勾选多个会话，各自独立续发", 8, Muted, false);
            targetSelectionLabel.AutoEllipsis = true;
            sessionGrid.Controls.Add(targetSelectionLabel, 0, 2);
            sessions.Controls.Add(sessionGrid);
            setup.Controls.Add(sessions, 0, 0);

            ModernPanel compose = Card();
            compose.Padding = new Padding(15, 10, 15, 10);
            TableLayoutPanel composeGrid = Grid(1, 8);
            foreach (int height in new int[] { 23, 19, 33, 29, 29, 31, 23, 23 })
                composeGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            composeGrid.Controls.Add(IconHeading("发送内容", UiGlyph.Play), 0, 0);
            composeGrid.Controls.Add(LabelOf("会话空闲时，自动发送这句话", 8.5F, Muted, false), 0, 1);
            messageBox = new TextBox { MaxLength = 500, BorderStyle = BorderStyle.None, AccessibleName = "自动发送的单行文字" };
            messageBox.TextChanged += OnSettingChanged;
            composeGrid.Controls.Add(FieldFrame(messageBox), 0, 2);
            replaceInputCheck = SettingCheck("替换现有输入");
            composeGrid.Controls.Add(replaceInputCheck, 0, 3);
            forceInputCheck = SettingCheck("强制覆盖发送");
            composeGrid.Controls.Add(forceInputCheck, 0, 4);
            inputPolicyLabel = LabelOf("关闭：保留输入内容，等待清空后发送。", 8.5F, Muted, false);
            composeGrid.Controls.Add(inputPolicyLabel, 0, 5);
            titleGuardLabel = LabelOf("空闲标题检查", 8.5F, Muted, false);
            logGuardLabel = LabelOf("会话活动检查", 8.5F, Muted, false);
            composeGrid.Controls.Add(titleGuardLabel, 0, 6);
            composeGrid.Controls.Add(logGuardLabel, 0, 7);
            compose.Controls.Add(composeGrid);
            setup.Controls.Add(compose, 1, 0);

            ModernPanel logCard = Card();
            logCard.Padding = new Padding(15, 8, 15, 12);
            logCard.Margin = new Padding(0, 0, 0, 10);
            TableLayoutPanel logLayout = Grid(1, 2);
            logLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            logLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            TableLayoutPanel logHeader = Grid(3, 1);
            logHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            logHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 91));
            logHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 89));
            logHeader.Controls.Add(IconHeading("活动记录", UiGlyph.Terminal), 0, 0);
            ModernButton open = ButtonOf("打开日志", false);
            open.Dock = DockStyle.Fill;
            open.Margin = new Padding(0, 0, 8, 5);
            open.FlatAppearance.BorderSize = 0;
            open.Click += delegate { OpenPath(AppPaths.LogFile); };
            ModernButton clear = ButtonOf("清空面板", false);
            clear.Dock = DockStyle.Fill;
            clear.Margin = new Padding(0, 0, 0, 5);
            clear.FlatAppearance.BorderSize = 0;
            clear.Click += delegate { logBox.Clear(); };
            tips.SetToolTip(clear, "仅清空界面显示；磁盘日志保持原样，超过 2 MB 自动轮转。");
            logHeader.Controls.Add(open, 1, 0);
            logHeader.Controls.Add(clear, 2, 0);
            logLayout.Controls.Add(logHeader, 0, 0);
            logBox = new RichTextBox { ReadOnly = true, BorderStyle = BorderStyle.None, Font = new Font("Microsoft YaHei UI", 8.8F),
                DetectUrls = false, HideSelection = false, WordWrap = true, AccessibleName = "自动续发活动记录" };
            ModernPanel logFrame = FieldFrame(logBox);
            logBox.Font = new Font("Microsoft YaHei UI", 8.8F);
            logBox.ForeColor = Muted;
            logFrame.Padding = new Padding(10, 7, 10, 7);
            logFrame.DrawBorder = false;
            logLayout.Controls.Add(logFrame, 0, 1);
            logCard.Controls.Add(logLayout);
            body.Controls.Add(logCard, 0, 1);

            FlowLayoutPanel actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            checkButton = ButtonOf("立即检查", false);
            ((ModernButton)checkButton).Glyph = UiGlyph.Check;
            checkButton.Width = 120;
            checkButton.Enabled = false;
            checkButton.Click += delegate { engine.CheckNow(); };
            tips.SetToolTip(checkButton, "提前检查状态，仍遵守静默、冷却、输入框和次数条件；不是强制发送。");
            resetButton = ButtonOf("重置计数", false);
            ((ModernButton)resetButton).Glyph = UiGlyph.Refresh;
            resetButton.AccessibleName = "重置计数 / 重新识别";
            resetButton.Width = 122;
            resetButton.Click += delegate { if (!engine.IsRunning) { engine.ResetStatistics(); UpdateSnapshot(engine.Snapshot); } };
            tips.SetToolTip(resetButton, "暂停时清零本轮次数、冷却和自动绑定；下次开始重新识别目标。");
            actions.Controls.Add(checkButton);
            actions.Controls.Add(resetButton);
            body.Controls.Add(actions, 0, 2);
        }

        private void BuildSettings(Control parent)
        {
            Panel scroll = new BufferedScrollPanel { Dock = DockStyle.Fill, AutoScroll = true };
            parent.Controls.Add(scroll);
            settingsPanel = new BufferedPanel { Dock = DockStyle.Top, Height = 866, BackColor = UiPalette.Canvas };
            scroll.Controls.Add(settingsPanel);
            TableLayoutPanel stack = Grid(1, 4);
            foreach (int h in new int[] { 248, 222, 206, 190 }) stack.RowStyles.Add(new RowStyle(SizeType.Absolute, h));
            settingsPanel.Controls.Add(stack);

            ModernPanel cadence = Card();
            TableLayoutPanel cadenceGrid = Grid(1, 3);
            cadenceGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            cadenceGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 126));
            cadenceGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            cadenceGrid.Controls.Add(IconHeading("节奏控制", UiGlyph.Clock), 0, 0);
            TableLayoutPanel timings = Grid(4, 3);
            timings.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 118));
            timings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            timings.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 122));
            timings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            for (int i = 0; i < 3; i++) timings.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            idleInput = AddNumber(timings, "静默判定（秒）", 0, 0, 1, 86400);
            cooldownInput = AddNumber(timings, "发送间隔（秒）", 2, 0, 5, 86400);
            intervalInput = AddNumber(timings, "检查间隔（秒）", 0, 1, 1, 3600);
            delayInput = AddNumber(timings, "启动等待（秒）", 2, 1, 0, 3600);
            maxInput = AddNumber(timings, "每会话次数上限", 0, 2, 0, 1000000);
            Label cap = LabelOf("0 = 不限；暂停 / 恢复保留计数", 8, Muted, false);
            timings.Controls.Add(cap, 2, 2);
            timings.SetColumnSpan(cap, 2);
            cadenceGrid.Controls.Add(timings, 0, 1);
            FlowLayoutPanel presets = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty, Padding = new Padding(0, 3, 0, 0) };
            ModernButton quick = ButtonOf("默认  5 / 5 秒", false);
            quick.Width = 143;
            quick.Height = 32;
            quick.Click += delegate { idleInput.Value = 5; cooldownInput.Value = 5; intervalInput.Value = 1; delayInput.Value = 0; maxInput.Value = 0; };
            ModernButton calm = ButtonOf("从容  30 / 90 秒", false);
            calm.Width = 154;
            calm.Height = 32;
            calm.Click += delegate { idleInput.Value = 30; cooldownInput.Value = 90; intervalInput.Value = 5; delayInput.Value = 15; };
            presets.Controls.AddRange(new Control[] { quick, calm });
            cadenceGrid.Controls.Add(presets, 0, 2);
            cadence.Controls.Add(cadenceGrid);
            stack.Controls.Add(cadence, 0, 0);

            ModernPanel conditions = Card();
            TableLayoutPanel conditionGrid = Grid(1, 5);
            conditionGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
            for (int i = 0; i < 3; i++) conditionGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
            conditionGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            conditionGrid.Controls.Add(IconHeading("发送条件", UiGlyph.Shield), 0, 0);
            idleTitleCheck = SettingCheck("仅在标题显示空闲时发送");
            previewCheck = SettingCheck("预演模式：仅观察和计数，不发送文字");
            ignoreTranscriptCheck = SettingCheck("忽略单会话日志：按窗口状态与间隔判断");
            conditionGrid.Controls.Add(idleTitleCheck, 0, 1);
            conditionGrid.Controls.Add(previewCheck, 0, 2);
            conditionGrid.Controls.Add(ignoreTranscriptCheck, 0, 3);
            conditionGrid.Controls.Add(LabelOf("多选或强制覆盖按各自控制台计时；输入处理在概览页设置。", 8.5F, Muted, false), 0, 4);
            tips.SetToolTip(ignoreTranscriptCheck, "仅对普通单会话生效。\n多选或强制覆盖按各自控制台计时。\n日志路径只用于普通单会话。");
            conditions.Controls.Add(conditionGrid);
            stack.Controls.Add(conditions, 0, 1);

            ModernPanel transcript = Card();
            TableLayoutPanel transcriptLayout = Grid(1, 3);
            transcriptLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            transcriptLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 37));
            transcriptLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            transcriptLayout.Controls.Add(IconHeading("会话日志来源", UiGlyph.Folder), 0, 0);
            TableLayoutPanel pathLayout = Grid(3, 1);
            pathLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pathLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84));
            pathLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 98));
            transcriptBox = new TextBox { BorderStyle = BorderStyle.None, AccessibleName = "会话日志目录或 JSONL 文件" };
            transcriptBox.TextChanged += OnSettingChanged;
            pathLayout.Controls.Add(FieldFrame(transcriptBox), 0, 0);
            ModernButton folder = ButtonOf("选目录", false);
            folder.Dock = DockStyle.Fill;
            folder.Margin = new Padding(8, 0, 0, 0);
            folder.Click += delegate { using (FolderBrowserDialog picker = new FolderBrowserDialog { Description = "选择 Claude 会话日志目录" }) { if (Directory.Exists(transcriptBox.Text)) picker.SelectedPath = transcriptBox.Text; if (picker.ShowDialog(this) == DialogResult.OK) transcriptBox.Text = picker.SelectedPath; } };
            ModernButton file = ButtonOf("指定会话", false);
            file.Dock = DockStyle.Fill;
            file.Margin = new Padding(8, 0, 0, 0);
            file.Click += delegate { using (OpenFileDialog picker = new OpenFileDialog { Title = "选择当前 Claude 会话的 JSONL 日志", Filter = "Claude 会话日志 (*.jsonl)|*.jsonl", CheckFileExists = true }) { if (Directory.Exists(transcriptBox.Text)) picker.InitialDirectory = transcriptBox.Text; if (picker.ShowDialog(this) == DialogResult.OK) transcriptBox.Text = picker.FileName; } };
            pathLayout.Controls.Add(folder, 1, 0);
            pathLayout.Controls.Add(file, 2, 0);
            transcriptLayout.Controls.Add(pathLayout, 0, 1);
            transcriptLayout.Controls.Add(LabelOf("普通单会话使用此来源；指定 JSONL 可排除其他项目活动。\n多选或强制覆盖各自跟踪控制台，不共用日志、计数和冷却。", 8.5F, Muted, false), 0, 2);
            transcript.Controls.Add(transcriptLayout);
            stack.Controls.Add(transcript, 0, 2);

            ModernPanel desktop = Card();
            TableLayoutPanel desktopLayout = Grid(1, 4);
            desktopLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            desktopLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            desktopLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            desktopLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            desktopLayout.Controls.Add(IconHeading("桌面与启动", UiGlyph.Tray), 0, 0);
            closeToTrayCheck = SettingCheck("关闭窗口时留在托盘（右键托盘可彻底退出）");
            startupCheck = new ModernSwitch { Text = "登录 Windows 后打开到托盘（保持暂停）", Dock = DockStyle.Fill, Margin = Padding.Empty };
            startupCheck.CheckedChanged += OnStartupChanged;
            desktopLayout.Controls.Add(closeToTrayCheck, 0, 1);
            desktopLayout.Controls.Add(startupCheck, 0, 2);
            desktopLayout.Controls.Add(LabelOf("设置、日志与运行实例按本机隔离，共享目录里的其他虚拟机各自运行。", 8, Muted, false), 0, 3);
            desktop.Controls.Add(desktopLayout);
            stack.Controls.Add(desktop, 0, 3);
        }

        private ModernStepper AddNumber(TableLayoutPanel parent, string title, int col, int row, int minimum, int maximum)
        {
            parent.Controls.Add(LabelOf(title, 9, Ink, false), col, row);
            ModernStepper input = new ModernStepper { Minimum = minimum, Maximum = maximum, Value = minimum,
                Dock = DockStyle.Fill, AccessibleName = title, Font = new Font("Microsoft YaHei UI", 9.5F),
                Margin = new Padding(0, 3, 16, 3) };
            input.ValueChanged += OnSettingChanged;
            parent.Controls.Add(input, col + 1, row);
            return input;
        }

        private CheckBox SettingCheck(string text)
        {
            ModernSwitch check = new ModernSwitch { Text = text, AccessibleName = text, Dock = DockStyle.Fill, Margin = Padding.Empty };
            check.CheckedChanged += OnSettingChanged;
            return check;
        }

        private void UpdateTargetSelection()
        {
            if (targetSelectionLabel == null || targetList == null) return;
            int count = targetList.SelectedTargets.Count;
            targetSelectionLabel.Text = count > 0 ? "已选 " + count + " 个会话  ·  独立计数与冷却" : "未勾选时，仅自动连接唯一的 Claude 会话";
            tips.SetToolTip(targetSelectionLabel, targetSelectionLabel.Text);
            UpdateProtectionSummary();
        }

        private void UpdateProtectionSummary()
        {
            if (titleGuardLabel == null || idleTitleCheck == null) return;
            bool force = forceInputCheck != null && forceInputCheck.Checked;
            // Force uses console activity rather than the saved title filter;
            // keep Checked intact so ordinary mode restores the user's choice.
            idleTitleCheck.Enabled = !force;
            titleGuardLabel.Text = force ? "●  忽略空闲标记  ·  忙碌仍等待" :
                (idleTitleCheck.Checked ? "●  " : "○  ") + (idleTitleCheck.Checked ? "空闲检查开启" : "标题检查关闭") + "  ·  确认界面等待";
            titleGuardLabel.ForeColor = force || idleTitleCheck.Checked ? Green : Muted;
            bool multiple = targetList != null && targetList.SelectedTargets.Count > 1;
            bool activity = force || multiple || !ignoreTranscriptCheck.Checked;
            logGuardLabel.Text = force ? "●  独立控制台静默检查" : multiple ? "●  各会话独立跟踪输出活动" :
                (activity ? "●  " : "○  ") + "会话日志检查  ·  " + (activity ? "开启" : "关闭");
            logGuardLabel.ForeColor = activity ? Green : Muted;
            inputPolicyLabel.Text = force ? "强制：静默后覆盖输入，优先发送。" :
                replaceInputCheck.Checked ? "替换：清除草稿，再发送上方内容。" : "等待：保留草稿，输入清空后发送。";
            inputPolicyLabel.ForeColor = force || replaceInputCheck.Checked ? Blue : Muted;
            if (forceInputCheck != null) tips.SetToolTip(forceInputCheck, "按本会话控制台静默后优先覆盖。\n取消当前输入或选择，再发上方文字。\n忽略空闲标题标记；明确忙碌仍等待。");
            tips.SetToolTip(idleTitleCheck, force ? "强制模式暂时忽略空闲标题标记。\n原勾选值保留，关闭强制后恢复。\n明确忙碌标题仍会等待。" : "开启：需要标题显示空闲标记。\n关闭：仅根据其他条件判断。\n明确忙碌标题仍会等待。");
            tips.SetToolTip(replaceInputCheck, "开启：清除草稿后发送。\n关闭：等待输入框清空。\n仅处理已确认的空闲输入区。");
        }

        private void BuildMethods(Control parent)
        {
            Panel scroll = new BufferedScrollPanel { Dock = DockStyle.Fill, AutoScroll = true };
            parent.Controls.Add(scroll);
            TableLayoutPanel stack = Grid(1, 5);
            stack.Dock = DockStyle.Top;
            stack.Height = 768;
            foreach (int h in new int[] { 91, 174, 184, 221, 98 }) stack.RowStyles.Add(new RowStyle(SizeType.Absolute, h));
            scroll.Controls.Add(stack);
            ModernPanel note = Card();
            note.BackColor = UiPalette.AccentSoft;
            note.BorderColor = UiPalette.Edge;
            note.Controls.Add(LabelOf("回合结束，不代表任务还没完成。\n自动续发应有明确的完成条件、次数上限和暂停入口。", 10, Ink, false));
            stack.Controls.Add(note, 0, 0);
            stack.Controls.Add(MethodCard("当前启用  ·  控制台兼容模式", UiGlyph.Terminal,
                "各会话独立检查活动、静默、冷却与次数上限，再发送文字和回车。\n普通模式保留草稿；强制模式静默后准备输入。会话旁的按钮可显示目标窗口。\n提交待核验时保持运行，优先补提交已有文字；忙碌时等待当前一轮结束。", null), 0, 1);
            stack.Controls.Add(MethodCard("可选方向  ·  官方 Stop hook", UiGlyph.Shield,
                "在 Claude 准备结束回合时给出继续理由，不依赖读屏或按键。\n适合保留现有终端、接入本地次数与暂停控制；需要单独设计和测试。\n暂停后再启用不会主动唤醒已空闲的会话。本版本尚未接入此模式。", "https://code.claude.com/docs/en/hooks#stop"), 0, 2);
            stack.Controls.Add(MethodCard("有明确目标  ·  /goal 或结构化 CLI", UiGlyph.Check,
                "官方 /goal 可按验收条件判断是否继续，具体能力取决于已安装版本。\n若由软件管理会话，可用 CLI 的 stream-json / result 事件获得明确的回合状态。\n这条路线涉及会话管理与交互重构，而不是简单替换空闲判断。\n这些是调研方向，本版本没有自动启用或修改你的 Claude 配置。", "https://code.claude.com/docs/en/goal"), 0, 3);
            ModernPanel credits = Card();
            credits.Controls.Add(LabelOf("界面：原生 WinForms + Lucide 开源图标。\n保留轻量便携与中文操作；完整第三方声明可从左侧“开源许可”查看。", 9, Muted, false));
            stack.Controls.Add(credits, 0, 4);
        }

        private Control MethodCard(string title, UiGlyph glyph, string text, string url)
        {
            ModernPanel card = Card();
            TableLayoutPanel grid = Grid(1, url == null ? 2 : 3);
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            if (url != null) grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            grid.Controls.Add(IconHeading(title, glyph), 0, 0);
            Label body = LabelOf(text, 8.8F, Muted, false);
            body.TextAlign = ContentAlignment.TopLeft;
            body.Padding = new Padding(0, 6, 0, 0);
            grid.Controls.Add(body, 0, 1);
            if (url != null)
            {
                ModernButton source = ButtonOf("查看官方说明", false);
                source.Glyph = UiGlyph.Link;
                source.Width = 139;
                source.Dock = DockStyle.Left;
                source.ForeColor = Blue;
                source.FlatAppearance.BorderSize = 0;
                source.Click += delegate { OpenPath(url); };
                grid.Controls.Add(source, 0, 2);
            }
            card.Controls.Add(grid);
            return card;
        }

        private void ShowLicenses()
        {
            string text;
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("AutoContinue.ThirdPartyNotices"))
            {
                if (stream == null) { OpenPath(Path.Combine(Path.GetDirectoryName(executable), "THIRD-PARTY-NOTICES.txt")); return; }
                using (StreamReader reader = new StreamReader(stream)) text = reader.ReadToEnd();
            }
            using (Form dialog = new Form { Text = "AutoContinue · 开源许可", StartPosition = FormStartPosition.CenterParent,
                Size = new Size(730, 520), MinimumSize = new Size(520, 360), Font = Font, Icon = this.Icon,
                ShowInTaskbar = false, BackColor = Color.White, Padding = new Padding(20) })
            {
                RichTextBox content = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None,
                    BackColor = Color.White, ForeColor = Ink, Font = new Font("Microsoft YaHei UI", 8.8F), Text = text, DetectUrls = false };
                dialog.Controls.Add(content);
                try { dialog.ShowDialog(this); }
                finally { dialog.Icon = null; } // The owner retains and disposes the shared Icon.
            }
        }
    }
}
