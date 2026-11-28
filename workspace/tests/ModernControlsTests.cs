using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace AutoContinueApp
{
    // Tests use isolated controls, an offscreen native form and one briefly shown menu.
    // They do not locate or operate any existing application or Claude process.
    public static class ModernControlsTests
    {
        public static int Run(string resultPath)
        {
            List<string> report = new List<string>();
            int failures = 0;
            Thread worker = new Thread(delegate()
            {
                try
                {
                    RunCase(report, "palette and bounded rounded geometry", Geometry, ref failures);
                    RunCase(report, "modern menu, horizontal stepper and multi-session selector exist", NewControlInventory, ref failures);
                    RunCase(report, "horizontal stepper bounds, typing, arrows and parent disabled state", StepperBehavior, ref failures);
                    RunCase(report, "stepper uses one continuous field surface instead of white button blocks", StepperSurface, ref failures);
                    RunCase(report, "native stepper handle never restores a spinner gutter after layout or scrolling", NativeStepperSurface, ref failures);
                    RunCase(report, "single-line fields center vertically at several heights and scale", CenteredField, ref failures);
                    RunCase(report, "buffered settings scrolling repaints descendants without changing values", BufferedScrolling, ref failures);
                    RunCase(report, "multi-session choices preserve identity and native checkbox behavior", SessionSelection, ref failures);
                    RunCase(report, "native multi-session viewport never adds horizontal scrolling", NativeSessionScrolling, ref failures);
                    RunCase(report, "title refresh preserves rows identities choices scroll and status", SessionTitleRefresh, ref failures);
                    RunCase(report, "context menu actions, shortcuts and disabled semantics", MenuBehavior, ref failures);
                    RunCase(report, "shown context menu keeps readable row geometry and bounded shortcuts", ShownMenuLayout, ref failures);
                    RunCase(report, "rounded panel preserves child controls and parent corners", PanelRendering, ref failures);
                    RunCase(report, "gradient and very small controls render", GradientRendering, ref failures);
                    RunCase(report, "button retains native click, disabled and accessibility behavior", ButtonBehavior, ref failures);
                    RunCase(report, "button paints hover, selected, disabled and RTL states", ButtonRendering, ref failures);
                    RunCase(report, "switch retains native checked, AutoCheck and accessibility behavior", SwitchBehavior, ref failures);
                    RunCase(report, "transparent nested controls compose opaque parent gradients and visible text", NestedBackgrounds, ref failures);
                    RunCase(report, "translated owner paint keeps text position and graphics state", TranslatedPainting, ref failures);
                    RunCase(report, "parent disabled state blocks native selection and button activation", ParentDisabled, ref failures);
                    RunCase(report, "dock-fill viewport scrolls to footer and synchronizes scaled minimum", ViewportScrolling, ref failures);
                    RunCase(report, "fourteen embedded icons load and preserve tinted alpha", IconResources, ref failures);
                    RunCase(report, "icon cache disposes idempotently and reloads", CacheLifetime, ref failures);
                }
                catch (Exception ex) { report.Add("FAIL worker: " + ex); failures++; }
                finally { UiIcons.DisposeCache(); }
            });
            worker.IsBackground = true;
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            if (!worker.Join(30000))
            {
                File.WriteAllText(resultPath, "FAIL isolated control rendering timed out\r\n", new UTF8Encoding(true));
                return 1;
            }
            report.Add("TOTAL groups=23; failures=" + failures + "; transient isolated menu fixtures=1; offscreen native forms=2; Claude interactions=0");
            File.WriteAllLines(resultPath, report.ToArray(), new UTF8Encoding(true));
            return failures;
        }

        private static void RunCase(List<string> report, string name, Action action, ref int failures)
        {
            try { action(); report.Add("PASS " + name); }
            catch (Exception ex) { failures++; report.Add("FAIL " + name + ": " + ex.Message); }
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void NewControlInventory()
        {
            foreach (string name in new string[] { "ModernContextMenu", "ModernStepper", "ModernSessionList" })
                Require(Assembly.GetExecutingAssembly().GetType("AutoContinueApp." + name) != null, "missing control: " + name);
        }

        private static void StepperSurface()
        {
            using (ModernStepper stepper = new ModernStepper { Size = new Size(210, 38), Minimum = 0, Maximum = 100, Value = 10 })
            {
                Require(stepper.IncreaseButton.BackColor == stepper.BackColor && stepper.DecreaseButton.BackColor == stepper.BackColor,
                    "stepper buttons introduce white block backgrounds");
                stepper.CreateControl();
                stepper.PerformLayout();
                foreach (Control child in stepper.Editor.Controls)
                    if (child is TextBox) Require(child.BackColor == stepper.BackColor, "native edit child uses a mismatched field background");
            }
        }

        private static void NativeStepperSurface()
        {
            using (Form host = new OffscreenForm { ClientSize = new Size(380, 200), BackColor = UiPalette.Canvas })
            using (BufferedScrollPanel viewport = new BufferedScrollPanel { Dock = DockStyle.Fill, AutoScroll = true })
            using (Panel content = new Panel { Size = new Size(340, 550), BackColor = UiPalette.Canvas })
            using (Font normalFont = new Font("Microsoft YaHei UI", 9.5F))
            using (Font largeFont = new Font("Microsoft YaHei UI", 13.5F))
            using (ModernStepper stepper = new ModernStepper { Bounds = new Rectangle(10, 10, 250, 38), Minimum = 0, Maximum = 100, Value = 5,
                Font = normalFont })
            {
                host.Controls.Add(viewport); viewport.Controls.Add(content); content.Controls.Add(stepper);
                host.Show(); Application.DoEvents();
                for (int pass = 0; pass < 12; pass++)
                {
                    stepper.Width = pass % 2 == 0 ? 250 : 275;
                    stepper.Height = pass % 2 == 0 ? 38 : 57;
                    stepper.Font = pass % 2 == 0 ? normalFont : largeFont;
                    stepper.RightToLeft = pass % 3 == 2 ? RightToLeft.Yes : RightToLeft.No;
                    stepper.Value = pass % 3 == 0 ? 0 : 5;
                    content.Enabled = pass % 4 != 3;
                    viewport.AutoScrollPosition = new Point(0, 120);
                    viewport.AutoScrollPosition = Point.Empty;
                    host.PerformLayout(); stepper.PerformLayout();
                    Application.DoEvents();
                    NumericUpDown editor = stepper.Editor;
                    Require(editor.IsHandleCreated, "numeric editor has no native handle");
                    TextBox input = null;
                    foreach (Control child in editor.Controls) if (child is TextBox) input = (TextBox)child;
                    Require(input != null && input.IsHandleCreated, "numeric text child has no native handle");
                    Control clip = stepper.EditorViewport;
                    Require(clip.IsHandleCreated && editor.Left + input.Left == 0 && editor.Left + input.Right >= clip.ClientSize.Width,
                        "native spinner gutter survived layout: viewport=" + clip.ClientRectangle + "; editor=" + editor.Bounds + "; input=" + input.Bounds + "; pass=" + pass);
                    using (Bitmap pixels = Render(clip))
                    {
                        Rectangle strip = new Rectangle(Math.Max(0, pixels.Width - 14), 2, Math.Min(12, pixels.Width), Math.Max(1, pixels.Height - 4));
                        int mismatch = 0;
                        for (int y = strip.Top; y < strip.Bottom; y++)
                            for (int x = strip.Left; x < strip.Right; x++)
                                if (pixels.GetPixel(x, y).ToArgb() != UiPalette.Field.ToArgb()) mismatch++;
                        Require(mismatch == 0, "native editor has an unpainted right-side block; pixels=" + mismatch + "; pass=" + pass);
                    }
                }
                content.Enabled = true;
                stepper.Value = 5;
                stepper.IncreaseButton.PerformClick();
                Require(stepper.Value == 6, "clipped native editor lost increment behavior");
                stepper.Editor.Text = "42";
                Require(stepper.Value == 42, "clipped native editor lost typed parsing");
                stepper.Editor.DownButton();
                Require(stepper.Value == 41, "clipped native editor lost arrow behavior");
                host.Close();
            }
        }

        private sealed class OffscreenForm : Form
        {
            public OffscreenForm() { StartPosition = FormStartPosition.Manual; Location = new Point(-30000, -30000); ShowInTaskbar = false; FormBorderStyle = FormBorderStyle.None; }
            protected override bool ShowWithoutActivation { get { return true; } }
        }

        private static void CenteredField()
        {
            Type type = Assembly.GetExecutingAssembly().GetType("AutoContinueApp.ModernFieldFrame");
            Require(type != null, "single-line field has no centered layout host");
            using (TextBox input = new TextBox { BorderStyle = BorderStyle.None, Text = "relative/session.jsonl", Font = new Font("Microsoft YaHei UI", 9.5F) })
            using (Control frame = (Control)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null, new object[] { input }, null))
            {
                foreach (int height in new int[] { 33, 37, 48, 60 })
                {
                    frame.Size = new Size(320, height);
                    frame.CreateControl(); frame.PerformLayout();
                    Require(Math.Abs(input.Top * 2 + input.Height - frame.ClientSize.Height) <= 1,
                        "single-line input is top-aligned: height=" + height + "; input=" + input.Bounds);
                    Require(input.Height >= input.PreferredHeight && frame.ClientRectangle.Contains(input.Bounds), "centered input clips native text");
                }
                frame.Scale(new SizeF(1.5F, 1.5F));
                frame.PerformLayout();
                Require(Math.Abs(input.Top * 2 + input.Height - frame.ClientSize.Height) <= 1, "scaled field lost vertical centering");
            }
        }

        private static void BufferedScrolling()
        {
            Type type = Assembly.GetExecutingAssembly().GetType("AutoContinueApp.BufferedScrollPanel");
            Require(type != null, "settings scroll surface is not buffered");
            using (Panel viewport = (Panel)Activator.CreateInstance(type, true))
            using (Panel content = new Panel { Size = new Size(320, 1000), BackColor = UiPalette.Canvas })
            using (ModernStepper stepper = new ModernStepper { Bounds = new Rectangle(10, 10, 200, 38), Minimum = 0, Maximum = 100, Value = 42 })
            {
                viewport.Size = new Size(350, 240); viewport.AutoScroll = true;
                viewport.Controls.Add(content); content.Controls.Add(stepper);
                viewport.CreateControl(); viewport.PerformLayout();
                Require((bool)typeof(Control).GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(viewport, null),
                    "settings viewport still uses unbuffered painting");
                int invalidations = 0;
                viewport.Invalidated += delegate { invalidations++; };
                MethodInfo wheel = typeof(Control).GetMethod("OnMouseWheel", BindingFlags.Instance | BindingFlags.NonPublic);
                for (int repeat = 0; repeat < 20; repeat++)
                    wheel.Invoke(viewport, new object[] { new MouseEventArgs(MouseButtons.None, 0, 30, 30, -120) });
                Require(viewport.AutoScrollPosition.Y < 0 && invalidations > 0, "wheel scroll did not repaint native child surfaces; Y=" + viewport.AutoScrollPosition.Y + "; invalidations=" + invalidations);
                decimal before = stepper.Value;
                wheel.Invoke(stepper.Editor, new object[] { new MouseEventArgs(MouseButtons.None, 0, 5, 5, 120) });
                Require(stepper.Value == before, "scrolling over an unfocused numeric editor changed its value");
                for (int repeat = 0; repeat < 20; repeat++)
                    wheel.Invoke(viewport, new object[] { new MouseEventArgs(MouseButtons.None, 0, 30, 30, 120) });
                Require(viewport.AutoScrollPosition.Y == 0, "rapid reverse scroll did not return to top");
                using (Bitmap initial = Render(viewport))
                {
                    for (int repeat = 0; repeat < 12; repeat++)
                    {
                        wheel.Invoke(viewport, new object[] { new MouseEventArgs(MouseButtons.None, 0, 30, 30, -120) });
                        wheel.Invoke(viewport, new object[] { new MouseEventArgs(MouseButtons.None, 0, 30, 30, 120) });
                    }
                    using (Bitmap returned = Render(viewport))
                    {
                        Require(returned.Size == initial.Size, "scroll round trip resized viewport");
                        for (int y = 0; y < initial.Height; y += 5)
                            for (int x = 0; x < initial.Width; x += 5)
                                Require(initial.GetPixel(x, y).ToArgb() == returned.GetPixel(x, y).ToArgb(), "scroll round trip left stale pixels");
                    }
                }
            }
        }

        private static void StepperBehavior()
        {
            using (Panel host = new Panel { Size = new Size(300, 90) })
            using (ModernStepper stepper = new ModernStepper { Size = new Size(210, 38), Minimum = 1, Maximum = 3,
                Value = 1, AccessibleName = "静默秒数" })
            {
                host.Controls.Add(stepper);
                stepper.CreateControl();
                stepper.PerformLayout();
                Require(!stepper.DecreaseButton.Enabled && stepper.IncreaseButton.Enabled, "minimum button state is wrong");
                int changes = 0;
                stepper.ValueChanged += delegate { changes++; };
                stepper.IncreaseButton.PerformClick();
                Require(stepper.Value == 2 && changes == 1, "increment did not change exactly once");
                stepper.IncreaseButton.PerformClick();
                stepper.IncreaseButton.PerformClick();
                Require(stepper.Value == 3 && changes == 2 && !stepper.IncreaseButton.Enabled, "maximum was exceeded");
                stepper.Editor.DownButton();
                Require(stepper.Value == 2, "native down-arrow operation was lost");
                stepper.Editor.Text = "1";
                Require(stepper.Value == 1, "typed value was not parsed by native editor");
                Require(stepper.Editor.AccessibilityObject.Role == AccessibleRole.SpinButton, "native spin accessibility was lost");
                Require(stepper.Editor.AccessibleName == "静默秒数", "editor lost its accessible label");
                stepper.Value = 2;
                using (Bitmap minus = Render(stepper.DecreaseButton))
                using (Bitmap plus = Render(stepper.IncreaseButton))
                {
                    Color ink = SystemInformation.HighContrast ? SystemColors.ControlText : UiPalette.Accent;
                    Rectangle minusInk = BoundsOfColor(minus, new Rectangle(5, 5, minus.Width - 10, minus.Height - 10), ink);
                    Rectangle plusInk = BoundsOfColor(plus, new Rectangle(5, 5, plus.Width - 10, plus.Height - 10), ink);
                    Require(minusInk.Width >= 7, "minus symbol was clipped into a tiny dot");
                    Require(plusInk.Width >= 7 && plusInk.Height >= 7, "plus symbol was clipped into a tiny dot: " + plusInk);
                }
                stepper.Value = 1;
                foreach (Control child in stepper.Editor.Controls)
                    if (!(child is TextBox)) Require(!child.Visible, "legacy vertical arrows are still visible");
                host.Enabled = false;
                stepper.IncreaseButton.PerformClick();
                Require(stepper.Value == 1 && !stepper.Editor.Enabled, "disabled parent allowed a value change");
                host.Enabled = true;
                using (Bitmap rendered = Render(stepper))
                    Require(rendered.Width == 210 && rendered.Height == 38, "stepper did not render at its assigned size");
                stepper.Scale(new SizeF(1.5F, 1.5F));
                stepper.PerformLayout();
                Require(stepper.Width == 315 && stepper.Height == 57, "150 percent stepper layout did not scale");
                foreach (Control child in stepper.Editor.Controls)
                    if (!(child is TextBox)) Require(!child.Visible, "150 percent layout restored legacy vertical arrows");
                using (Bitmap scaled = Render(stepper)) Require(scaled.Width == 315 && scaled.Height == 57, "scaled stepper render failed");
            }
        }

        private static void SessionSelection()
        {
            TargetProcess first = new TargetProcess { Id = 11, StartTimeUtcTicks = 111, Title = "项目 Alpha" };
            TargetProcess second = new TargetProcess { Id = 22, StartTimeUtcTicks = 222, Title = "项目 Beta" };
            using (ModernSessionList list = new ModernSessionList { Size = new Size(450, 180) })
            {
                int changes = 0;
                list.SelectionChanged += delegate { changes++; };
                list.SetTargets(new TargetProcess[] { first, second }, new TargetProcess[] { first });
                Require(list.TargetCount == 2 && list.SelectedTargets.Count == 1 && list.SelectedTargets[0].Id == 11,
                    "initial multiselect state is wrong");
                Require(changes == 0, "refresh generated a user selection change");
                List<TargetProcess> clone = list.SelectedTargets;
                clone[0].Id = 999;
                Require(list.SelectedTargets[0].Id == 11, "selected identity leaked a mutable row reference");
                list.SelectAll(true);
                Require(changes == 1 && list.SelectedTargets.Count == 2, "select-all did not raise one change");
                TargetProcess recycled = new TargetProcess { Id = 11, StartTimeUtcTicks = 333, Title = "重用 PID" };
                list.SetTargets(new TargetProcess[] { recycled, second }, list.SelectedTargets);
                Require(list.SelectedTargets.Count == 1 && list.SelectedTargets[0].Id == 22, "PID reuse incorrectly inherited selection");
                list.ApplySnapshot(new SessionSnapshot[] { new SessionSnapshot { TargetPid = 22, TargetStartTimeUtcTicks = 222,
                    Running = true, Status = "等待冷却", SendCount = 2 } });
                Panel viewport = list.Controls[0] as Panel;
                Require(viewport != null && viewport.AutoScroll, "sessions are not scrollable");
                CheckBox row = null;
                foreach (Control child in viewport.Controls) if (child is CheckBox) { row = (CheckBox)child; break; }
                Require(row != null && row.AccessibilityObject.Role == AccessibleRole.CheckButton, "session row lacks native checkbox accessibility");
                list.Enabled = false;
                Require(!row.Enabled && !row.CanSelect, "running-disabled session list remains editable");
                list.Enabled = true;
                using (Bitmap rendered = Render(list)) Require(rendered.Height == 180, "session list render failed");
                list.SelectAll(false);
                Require(list.SelectedTargets.Count == 0 && changes == 2, "clear selection did not work");
                typeof(CheckBox).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(row, new object[] { EventArgs.Empty });
                Require(list.SelectedTargets.Count == 1 && changes == 3, "native row click did not toggle one selection");
                list.SelectionEnabled = false;
                typeof(CheckBox).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(row, new object[] { EventArgs.Empty });
                list.SelectAll(false);
                Require(list.SelectedTargets.Count == 1 && changes == 3 && list.Enabled && viewport.Enabled,
                    "running selection lock changed choices or disabled status scrolling");
                Button show = row.Controls["ShowTargetWindowButton"] as Button;
                Require(show != null && show.Enabled && show.AccessibilityObject.Role == AccessibleRole.PushButton,
                    "running session row has no accessible show-window action");
                TargetProcess shown = null;
                list.ShowWindowRequested += delegate(TargetProcess target) { shown = target; };
                typeof(Button).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(show, new object[] { EventArgs.Empty });
                Require(shown != null && shown.Id == recycled.Id && shown.StartTimeUtcTicks == recycled.StartTimeUtcTicks && changes == 3,
                    "show-window click changed selection or lost exact identity");
                list.SetWindowRequestPending(shown, true);
                Require(!show.Enabled && list.SelectedTargets.Count == 1, "window request did not isolate its own button");
                list.SetWindowRequestPending(shown, false);
                shown.Id = 999;
                Require(show.Enabled && list.SelectedTargets[0].Id == recycled.Id, "window action leaked mutable row identity");
                row.PerformLayout();
                Require(show.Left >= 0 && show.Right <= row.Width && show.Top >= 0 && show.Bottom <= row.Height,
                    "show-window action extends beyond the row");
                list.SelectionEnabled = true;
                List<TargetProcess> many = new List<TargetProcess>();
                for (int index = 0; index < 14; index++) many.Add(new TargetProcess { Id = index + 100, StartTimeUtcTicks = index + 1000, Title = "会话 " + index });
                list.SetTargets(many, new TargetProcess[0]);
                list.CreateControl();
                list.PerformLayout();
                viewport.PerformLayout();
                Require(viewport.VerticalScroll.Visible, "long session list has no vertical scrollbar");
                viewport.AutoScrollPosition = new Point(0, 10000);
                Control last = viewport.Controls[viewport.Controls.Count - 1];
                Require(viewport.ClientRectangle.Contains(last.Bounds), "last session is not reachable by scrolling");
                list.Width += 70;
                list.PerformLayout();
                viewport.PerformLayout();
                Require(last.Width <= viewport.ClientSize.Width && !viewport.HorizontalScroll.Visible, "session rows overflow after resize");
                list.SetTargets(new TargetProcess[0], new TargetProcess[0]);
                Require(list.TargetCount == 0 && list.SelectedTargets.Count == 0, "empty list retained stale choices");
            }
        }

        private static void NativeSessionScrolling()
        {
            using (Form host = new OffscreenForm { ClientSize = new Size(410, 145) })
            using (ModernSessionList list = new ModernSessionList { Dock = DockStyle.Fill })
            {
                host.Controls.Add(list); host.Show(); Application.DoEvents();
                Panel viewport = (Panel)list.Controls[0];
                foreach (int count in new int[] { 2, 3, 8, 3, 2 })
                {
                    List<TargetProcess> targets = new List<TargetProcess>();
                    for (int index = 0; index < count; index++) targets.Add(new TargetProcess { Id = 100 + index, StartTimeUtcTicks = 1000 + index, Title = "测试会话 " + index });
                    list.SetTargets(targets, new TargetProcess[] { targets[0] });
                    foreach (int width in new int[] { 410, 270, 450 })
                    {
                        host.ClientSize = new Size(width, 145);
                        host.PerformLayout(); Application.DoEvents();
                        Require(viewport.IsHandleCreated, "session viewport has no native handle");
                        Require(!viewport.HorizontalScroll.Visible,
                            "native session viewport added horizontal scrolling; count=" + count + "; client=" + viewport.ClientSize + "; display=" + viewport.DisplayRectangle);
                        if (count >= 3) Require(viewport.VerticalScroll.Visible, "overflowing sessions lack vertical scrolling");
                        viewport.AutoScrollPosition = new Point(0, 10000); Application.DoEvents();
                        Control last = viewport.Controls[viewport.Controls.Count - 1];
                        Require(viewport.ClientRectangle.Contains(last.Bounds), "last native session row remains clipped: " + last.Bounds);
                        Require(!viewport.HorizontalScroll.Visible && viewport.AutoScrollPosition.X == 0, "scrolling introduced horizontal movement");
                        Require(list.SelectedTargets.Count == 1 && list.SelectedTargets[0].Id == 100, "native scrolling changed selection");
                        viewport.AutoScrollPosition = Point.Empty;
                    }
                }
                host.Close();
            }
        }

        private static void SessionTitleRefresh()
        {
            MethodInfo refresh = typeof(ModernSessionList).GetMethod("RefreshTitles", BindingFlags.Instance | BindingFlags.NonPublic);
            Require(refresh != null, "session title refresh API is missing");
            using (ModernSessionList list = new ModernSessionList { Size = new Size(450, 130) })
            {
                List<TargetProcess> targets = new List<TargetProcess>();
                for (int index = 0; index < 8; index++) targets.Add(new TargetProcess { Id = index + 20, StartTimeUtcTicks = 200 + index, Title = "old " + index });
                list.SetTargets(targets, new TargetProcess[] { targets[0], targets[1] });
                list.ApplySnapshot(new SessionSnapshot[] { new SessionSnapshot { TargetPid = 20, TargetStartTimeUtcTicks = 200, Running = true, SendCount = 7, Status = "正在等待" } });
                Panel viewport = (Panel)list.Controls[0];
                list.CreateControl(); viewport.PerformLayout();
                List<Control> original = new List<Control>();
                foreach (Control child in viewport.Controls) if (child is CheckBox) original.Add(child);
                viewport.AutoScrollPosition = new Point(0, 140);
                Point beforeScroll = viewport.AutoScrollPosition;
                int changes = 0; list.SelectionChanged += delegate { changes++; };
                refresh.Invoke(list, new object[] { new List<TargetProcess> {
                    new TargetProcess { Id = 20, StartTimeUtcTicks = 999, Title = "wrong reused PID" },
                    new TargetProcess { Id = 20, StartTimeUtcTicks = 200, Title = "current live title" },
                    new TargetProcess { Id = 21, StartTimeUtcTicks = 201, Title = "", TitleKnown = true, TitleRefreshStatus = "updated" }
                } });
                Require(original[0].Text == "current live title" && original[0].AccessibleName.Contains("current live title"), "live title did not update by full identity");
                Require(original[1].Text.Contains("21") && original[2].Text.Contains("已退出"), "empty or missing identity has no stable display label");
                Require(list.SelectedTargets.Count == 2 && changes == 0 && viewport.AutoScrollPosition == beforeScroll, "title refresh changed selection or scroll");
                for (int index = 0; index < original.Count; index++) Require(Object.ReferenceEquals(original[index], viewport.Controls[index + 1]), "title refresh rebuilt rows");
                Type rowType = original[0].GetType();
                Require((int)rowType.GetField("sendCount", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(original[0]) == 7 &&
                    (bool)rowType.GetField("running", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(original[0]), "title refresh reset runtime status");
                list.ApplySnapshot(new SessionSnapshot[] { new SessionSnapshot { TargetPid = 20, TargetStartTimeUtcTicks = 200, TargetTitle = "stale snapshot", Running = true, SendCount = 7, Status = "正在等待" } });
                Require(original[0].Text == "current live title", "snapshot overwrote a refreshed title");
                refresh.Invoke(list, new object[] { new List<TargetProcess> {
                    new TargetProcess { Id = 20, StartTimeUtcTicks = 200, Title = "stale service cache", TitleKnown = false, TitleRefreshStatus = "timeout" }
                } });
                Require(original[0].Text == "current live title", "unavailable title response replaced existing live title");
                ToolTip tooltip = (ToolTip)typeof(ModernSessionList).GetField("tips", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(list);
                Require(tooltip.GetToolTip(original[0]).Contains("标题待刷新") && tooltip.GetToolTip(original[0]).Contains("正在等待"),
                    "title refresh notice or runtime status is absent from tooltip");
                refresh.Invoke(list, new object[] { new List<TargetProcess> { new TargetProcess { Id = 20, StartTimeUtcTicks = 999, Title = "wrong reused PID" } } });
                Require(original[0].Text.Contains("已退出") && !original[0].Text.Contains("wrong"), "reused PID inherited the new process title");
            }
        }

        private static void MenuBehavior()
        {
            using (ModernContextMenu menu = new ModernContextMenu())
            {
                int actions = 0;
                ToolStripMenuItem item = menu.AddAction("开始运行", UiGlyph.Play, "Ctrl+Alt+P", delegate { actions++; });
                Require(menu.Renderer.GetType() != typeof(ToolStripProfessionalRenderer), "menu retained default renderer");
                Require(item.Height >= 38 && item.Width >= 250, "menu hit target is cramped");
                Require(item.Text == "开始运行" && item.ShortcutKeyDisplayString == "Ctrl+Alt+P", "shortcut was concatenated into caption");
                item.PerformClick();
                Require(actions == 1, "menu command did not fire");
                item.Enabled = false;
                item.PerformClick();
                Require(actions == 1, "disabled menu command fired");
                using (Bitmap rendered = Render(menu)) Require(rendered.Width > 0, "menu did not render");
                item.Enabled = true;
                menu.Items.Remove(item);
                item.Font = new Font(item.Font.FontFamily, item.Font.Size * 1.5F);
                item.Size = new Size(390, 58);
                using (Bitmap menuPixels = new Bitmap(390, 58, PixelFormat.Format32bppArgb))
                {
                    menuPixels.SetResolution(144F, 144F);
                    using (Graphics graphics = Graphics.FromImage(menuPixels))
                    {
                    Require(Math.Abs(graphics.DpiX - 144F) < .1F, "menu surface did not use 150 percent DPI");
                    graphics.Clear(Color.White);
                    menu.Renderer.DrawItemText(new ToolStripItemTextRenderEventArgs(graphics, item, item.Text,
                        new Rectangle(0, 0, 390, 58), UiPalette.Ink, item.Font, TextFormatFlags.Default));
                    Color ink = SystemInformation.HighContrast ? SystemColors.MenuText : UiPalette.Ink;
                    Require(CountColor(menuPixels, new Rectangle(8, 5, 37, 48), ink) > 5, "150 percent menu icon did not render");
                    Require(CountColor(menuPixels, new Rectangle(48, 5, 165, 48), ink) > 20, "150 percent menu caption did not render");
                    Color shortcut = SystemInformation.HighContrast ? ink : UiPalette.Muted;
                    Require(CountColor(menuPixels, new Rectangle(245, 5, 135, 48), shortcut) > 10, "150 percent menu shortcut did not render");
                    }
                }
                item.Dispose();
            }
        }

        private static void ShownMenuLayout()
        {
            using (ModernContextMenu menu = new ModernContextMenu())
            {
                ToolStripMenuItem first = menu.AddAction("打开运行面板", UiGlyph.Dashboard, null, delegate { });
                menu.Items.Add(new ToolStripSeparator());
                ToolStripMenuItem start = menu.AddAction("开始运行", UiGlyph.Play, "Ctrl+Alt+P", delegate { });
                menu.AddAction("立即暂停", UiGlyph.Pause, "Ctrl+Alt+Q", delegate { });
                menu.AddAction("运行设置", UiGlyph.Settings, null, delegate { });
                menu.Items.Add(new ToolStripSeparator());
                menu.AddAction("退出软件", UiGlyph.Link, null, delegate { });
                try
                {
                    menu.Show(new Point(Screen.PrimaryScreen.WorkingArea.Left + 16, Screen.PrimaryScreen.WorkingArea.Top + 16));
                    Application.DoEvents();
                    Require(menu.Visible && menu.IsHandleCreated, "isolated menu did not create a shown dropdown");
                    AssertNoMenuScrollButtons(menu);
                    Require(menu.Width >= 286 && first.Width >= 272 && start.Height >= 36,
                        "shown menu ignored requested geometry: menu=" + menu.Size + "; row=" + start.Bounds);
                    foreach (ToolStripItem item in menu.Items)
                    {
                        Require(menu.ClientRectangle.Contains(item.Bounds), "shown menu item extends past actual window bounds: " + item.Bounds);
                        ToolStripMenuItem action = item as ToolStripMenuItem;
                        if (action == null) continue;
                        int caption = TextRenderer.MeasureText(action.Text, action.Font).Width;
                        int shortcut = TextRenderer.MeasureText(action.ShortcutKeyDisplayString, action.Font).Width;
                        Require(action.Width >= caption + shortcut + 72, "shown caption and shortcut overlap: " + action.Text);
                    }
                    using (Bitmap pixels = Render(menu))
                    {
                        Color ink = SystemInformation.HighContrast ? SystemColors.MenuText : UiPalette.Ink;
                        Require(CountColor(pixels, new Rectangle(first.Bounds.Left + 45, first.Bounds.Top + 2, 120, first.Height - 4), ink) > 20,
                            "shown menu caption disappeared inside actual item bounds");
                    }
                    menu.Close();
                    menu.Font = new Font(menu.Font.FontFamily, 13.5F);
                    menu.Show(new Point(Screen.PrimaryScreen.WorkingArea.Left + 16, Screen.PrimaryScreen.WorkingArea.Top + 16));
                    Application.DoEvents();
                    Require(menu.Width >= 429 && start.Height >= 54,
                        "scaled shown menu kept 96-DPI geometry: menu=" + menu.Size + "; row=" + start.Bounds);
                    Require(menu.ClientRectangle.Contains(start.Bounds), "scaled shown row was clipped");
                    AssertNoMenuScrollButtons(menu);
                    foreach (ToolStripItem action in menu.Items)
                        Require(menu.ClientRectangle.Contains(action.Bounds), "scaled shown menu lost its last rows");
                    menu.Close();
                    menu.Font = new Font(menu.Font.FontFamily, 9F);
                    for (int repeat = 0; repeat < 3; repeat++)
                    {
                        menu.Show(new Point(Screen.PrimaryScreen.WorkingArea.Right - 18, Screen.PrimaryScreen.WorkingArea.Bottom - 18));
                        Application.DoEvents();
                        AssertNoMenuScrollButtons(menu);
                        Require(menu.Width >= 286 && menu.ClientRectangle.Contains(start.Bounds), "reopened edge menu lost bounds");
                        Require(Screen.PrimaryScreen.WorkingArea.Contains(menu.Bounds), "edge popup is outside the monitor work area");
                        menu.Close();
                    }
                }
                finally { menu.Close(); Application.DoEvents(); }
            }
        }

        private static void AssertNoMenuScrollButtons(ContextMenuStrip menu)
        {
            int contentHeight = 0;
            foreach (ToolStripItem item in menu.Items) if (item.Available) contentHeight += item.Height;
            Require(menu.DisplayRectangle.Height >= contentHeight, "native menu display area is shorter than its rows");
            foreach (Control child in menu.Controls)
                Require(!child.Visible || child.GetType().Name.IndexOf("Scroll", StringComparison.OrdinalIgnoreCase) < 0,
                    "unexpected visible scroll control: " + child.GetType().Name);
            foreach (string name in new string[] { "UpScrollButton", "DownScrollButton" })
            {
                PropertyInfo property = typeof(ToolStripDropDownMenu).GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic);
                Require(property != null, "native menu scroll property missing from fixture: " + name);
                ToolStripItem button = property.GetValue(menu, null) as ToolStripItem;
                Require(button == null || !button.Visible,
                    "unnecessary native " + name + "; size=" + menu.Size + "; preferred=" + menu.GetPreferredSize(Size.Empty) +
                    "; display=" + menu.DisplayRectangle + "; padding=" + menu.Padding);
            }
        }

        private static void Geometry()
        {
            Require(UiPalette.Ink.ToArgb() == Color.FromArgb(0x1D, 0x2D, 0x4D).ToArgb(), "ink palette changed");
            Require(UiPalette.Accent.ToArgb() == Color.FromArgb(0x2F, 0x6F, 0xE4).ToArgb(), "accent palette changed");
            using (GraphicsPath path = UiDrawing.RoundedRectangle(new RectangleF(0F, 0F, 12F, 8F), 200F))
            {
                RectangleF bounds = path.GetBounds();
                Require(bounds.Left >= -0.1F && bounds.Top >= -0.1F && bounds.Right <= 12.1F && bounds.Bottom <= 8.1F,
                    "corner radius overflowed bounds");
            }
            using (GraphicsPath empty = UiDrawing.RoundedRectangle(new RectangleF(0F, 0F, 0F, 8F), 2F))
                Require(empty.PointCount == 0, "empty bounds should create an empty path");
            using (ModernPanel panel = new ModernPanel())
            using (ModernButton button = new ModernButton())
            {
                panel.CornerRadius = -1;
                button.CornerRadius = -10;
                Require(panel.CornerRadius == 0 && button.CornerRadius == 0, "negative radii should be clamped");
            }
        }

        private static void PanelRendering()
        {
            using (Panel parent = new Panel { Size = new Size(160, 100), BackColor = UiPalette.Canvas })
            using (ModernPanel panel = new ModernPanel { Bounds = new Rectangle(10, 10, 140, 80), BackColor = Color.White })
            using (Label label = new Label { Text = "Child", Bounds = new Rectangle(22, 20, 60, 22), BackColor = Color.Transparent })
            {
                parent.Controls.Add(panel);
                panel.Controls.Add(label);
                using (Bitmap bitmap = Render(panel))
                {
                    Require(panel.Region == null, "panel clips children with a Region");
                    Require(label.Parent == panel && label.Text == "Child", "child control changed");
                    Require(bitmap.GetPixel(0, 0).ToArgb() == UiPalette.Canvas.ToArgb(), "round corner does not show parent background");
                    Color expected = SystemInformation.HighContrast ? SystemColors.Window : Color.White;
                    Require(bitmap.GetPixel(100, 45).ToArgb() == expected.ToArgb(), "panel center was not filled");
                }
            }
        }

        private static void GradientRendering()
        {
            using (ModernPanel panel = new ModernPanel { Size = new Size(160, 70), DrawBorder = false, BackColor = Color.White, GradientEndColor = UiPalette.Accent })
            using (Bitmap bitmap = Render(panel))
            {
                if (!SystemInformation.HighContrast)
                    Require(bitmap.GetPixel(15, 35).R > bitmap.GetPixel(145, 35).R + 80, "horizontal gradient did not render");
            }
            using (ModernPanel panel = new ModernPanel { Size = new Size(1, 1) })
            using (ModernButton button = new ModernButton { Size = new Size(1, 1) })
            using (Bitmap smallPanel = Render(panel))
            using (Bitmap smallButton = Render(button))
                Require(smallPanel.Width == 1 && smallButton.Height == 1, "small-control render size changed");
        }

        private static void ButtonBehavior()
        {
            using (ModernButton button = new ModernButton { Text = "&Start", Glyph = UiGlyph.Play, AccessibleName = "Start continuation" })
            {
                int clicks = 0;
                button.Click += delegate { clicks++; };
                button.PerformClick();
                Require(clicks == 1, "PerformClick should invoke native Click once");
                button.Enabled = false;
                button.PerformClick();
                Require(clicks == 1, "disabled button should not invoke Click");
                Require(button.TabStop, "button lost keyboard tab access");
                Require(button.AccessibilityObject.Role == AccessibleRole.PushButton, "native button accessibility role changed");
                Require(button.AccessibilityObject.Name == "Start continuation", "accessible name was not preserved");
                Require(button.Region == null, "button should not use a clipping Region");
            }
        }

        private static void ButtonRendering()
        {
            using (PaintButton button = new PaintButton { Text = "Settings", Size = new Size(190, 44), Glyph = UiGlyph.Settings,
                NavigationStyle = true, BackColor = UiPalette.Sidebar, ForeColor = Color.White })
            {
                button.FlatAppearance.CheckedBackColor = Color.FromArgb(0x26, 0x3C, 0x62);
                button.FlatAppearance.MouseOverBackColor = Color.FromArgb(0x2F, 0x47, 0x70);
                using (Bitmap idle = Render(button))
                {
                    button.Selected = true;
                    using (Bitmap selected = Render(button))
                        Require(idle.GetPixel(150, 10).ToArgb() != selected.GetPixel(150, 10).ToArgb(), "selected background did not change");
                    button.Hover(true);
                    using (Bitmap hover = Render(button))
                        if (!SystemInformation.HighContrast)
                            Require(hover.GetPixel(150, 10).ToArgb() == button.FlatAppearance.MouseOverBackColor.ToArgb(), "FlatAppearance hover color ignored");
                    button.Enabled = false;
                    button.RightToLeft = RightToLeft.Yes;
                    using (Bitmap disabled = Render(button)) Require(disabled.Width == 190, "disabled RTL render failed");
                }
            }
        }

        private static void SwitchBehavior()
        {
            using (ModernSwitch toggle = new ModernSwitch { Text = "Input protection", AccessibleName = "Input protection" })
            {
                int changes = 0, clicks = 0;
                toggle.CheckedChanged += delegate { changes++; };
                toggle.Click += delegate { clicks++; };
                MethodInfo nativeClick = typeof(CheckBox).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance);
                nativeClick.Invoke(toggle, new object[] { EventArgs.Empty });
                Require(toggle.Checked && changes == 1 && clicks == 1, "native checkbox click should toggle exactly once");
                Require(toggle.AccessibilityObject.Role == AccessibleRole.CheckButton, "native checkbox accessibility role changed");
                Require((toggle.AccessibilityObject.State & AccessibleStates.Checked) != 0, "checked state is absent from accessibility");
                toggle.AutoCheck = false;
                nativeClick.Invoke(toggle, new object[] { EventArgs.Empty });
                Require(toggle.Checked && changes == 1 && clicks == 2, "AutoCheck=false semantics changed");
                toggle.CheckState = CheckState.Indeterminate;
                using (Bitmap indeterminate = Render(toggle)) Require(indeterminate.Height == 34, "indeterminate render failed");
                toggle.Enabled = false;
                toggle.RightToLeft = RightToLeft.Yes;
                using (Bitmap disabled = Render(toggle)) Require(disabled.Width == 320, "disabled RTL switch render failed");
                Require(toggle.TabStop && !toggle.AutoSize && toggle.Region == null, "switch layout or keyboard defaults changed");
            }
        }

        private static void IconResources()
        {
            UiGlyph[] glyphs = { UiGlyph.Play, UiGlyph.Pause, UiGlyph.Dashboard, UiGlyph.Settings, UiGlyph.Info,
                UiGlyph.Refresh, UiGlyph.Folder, UiGlyph.Check, UiGlyph.Clock, UiGlyph.Shield, UiGlyph.Terminal,
                UiGlyph.Tray, UiGlyph.Pin, UiGlyph.Link };
            string[] names = { "play", "pause", "layout-dashboard", "settings", "info", "refresh-cw", "folder-open",
                "circle-check", "clock", "shield-check", "terminal", "panel-bottom-close", "pin", "external-link" };
            Color tint = Color.FromArgb(37, 113, 205);
            for (int index = 0; index < glyphs.Length; index++)
            {
                using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("AutoContinue.UiIcons." + names[index] + ".png"))
                {
                    Require(stream != null, "missing embedded icon: " + names[index]);
                    using (Image image = Image.FromStream(stream))
                        Require(image.Width == 96 && image.Height == 96, "unexpected icon dimensions: " + names[index]);
                }
                using (Bitmap bitmap = new Bitmap(96, 96, PixelFormat.Format32bppArgb))
                using (Graphics graphics = Graphics.FromImage(bitmap))
                {
                    graphics.Clear(Color.Transparent);
                    UiIcons.Draw(graphics, glyphs[index], new Rectangle(0, 0, 96, 96), tint);
                    int opaque = 0;
                    for (int y = 0; y < 96; y++)
                        for (int x = 0; x < 96; x++)
                        {
                            Color pixel = bitmap.GetPixel(x, y);
                            if (pixel.A < 240) continue;
                            opaque++;
                            Require(Math.Abs(pixel.R - tint.R) <= 2 && Math.Abs(pixel.G - tint.G) <= 2 && Math.Abs(pixel.B - tint.B) <= 2,
                                "icon tint changed: " + names[index]);
                        }
                    Require(opaque > 10, "icon contains no visible strokes: " + names[index]);
                    Require(bitmap.GetPixel(0, 0).A == 0, "icon background lost transparency: " + names[index]);
                }
            }
        }

        private static void NestedBackgrounds()
        {
            using (Panel root = new Panel { Size = new Size(700, 300), BackColor = UiPalette.Canvas })
            using (Panel sidebar = new Panel { Bounds = new Rectangle(0, 0, 150, 300), BackColor = UiPalette.Sidebar })
            using (Label unrelated = new Label { Text = "UNRELATED SIDEBAR TEXT", ForeColor = Color.White, Bounds = new Rectangle(0, 230, 150, 24) })
            using (ModernPanel card = new ModernPanel { Bounds = new Rectangle(170, 12, 500, 260), BackColor = Color.White,
                GradientEndColor = Color.FromArgb(218, 231, 252) })
            using (TableLayoutPanel outer = new TableLayoutPanel { Bounds = new Rectangle(18, 20, 454, 210), BackColor = Color.Transparent,
                ColumnCount = 1, RowCount = 1, Padding = new Padding(9) })
            using (TableLayoutPanel inner = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Color.Transparent,
                ColumnCount = 1, RowCount = 3 })
            using (ModernSwitch toggle = new ModernSwitch { Text = "Input protection", Dock = DockStyle.Fill, Margin = new Padding(5) })
            using (ModernButton button = new ModernButton { Text = "Continue", BackColor = UiPalette.Accent, ForeColor = Color.White,
                Width = 180, Height = 42, Glyph = UiGlyph.Play, Anchor = AnchorStyles.Left, Margin = new Padding(5) })
            using (GlyphView glyph = new GlyphView { Glyph = UiGlyph.Shield, GlyphColor = UiPalette.Accent,
                Width = 40, Height = 40, Anchor = AnchorStyles.Left, Margin = new Padding(5) })
            {
                sidebar.Controls.Add(unrelated);
                root.Controls.Add(sidebar);
                root.Controls.Add(card);
                using (Bitmap expected = Render(card))
                {
                    outer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
                    outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
                    inner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
                    for (int index = 0; index < 3; index++) inner.RowStyles.Add(new RowStyle(SizeType.Absolute, 60F));
                    card.Controls.Add(outer);
                    outer.Controls.Add(inner, 0, 0);
                    inner.Controls.Add(toggle, 0, 0);
                    inner.Controls.Add(button, 0, 1);
                    inner.Controls.Add(glyph, 0, 2);
                    outer.PerformLayout();
                    inner.PerformLayout();
                    foreach (Control control in new Control[] { toggle, button, glyph })
                    {
                        Point offset = OffsetWithin(control, card);
                        using (Bitmap actual = Render(control))
                        {
                            Color corner = actual.GetPixel(0, 0);
                            Color expectedCorner = expected.GetPixel(offset.X, offset.Y);
                            Require(corner.A == 255, control.GetType().Name + " left background is not opaque");
                            Require(actual.GetPixel(actual.Width - 1, 0).A == 255, control.GetType().Name + " right background is not opaque");
                            if (!SystemInformation.HighContrast)
                                Require(corner.ToArgb() == expectedCorner.ToArgb(), control.GetType().Name + " lost the positioned parent gradient");
                            if (control == toggle)
                                Require(CountColor(actual, new Rectangle(50, 5, actual.Width - 55, actual.Height - 10),
                                    SystemInformation.HighContrast ? SystemColors.WindowText : UiPalette.Ink) > 10, "switch text did not render");
                            if (control == button)
                                Require(CountColor(actual, new Rectangle(actual.Width / 2, 7, actual.Width / 2 - 10, actual.Height - 14),
                                    SystemInformation.HighContrast ? SystemColors.ControlText : Color.White) > 10, "button text did not render");
                        }
                    }
                }
            }
        }

        private static void TranslatedPainting()
        {
            using (PaintButton button = new PaintButton { Size = new Size(180, 44), Text = "Continue", BackColor = UiPalette.Accent,
                ForeColor = Color.White, FlatStyle = FlatStyle.Flat })
            using (Bitmap normal = new Bitmap(230, 90, PixelFormat.Format32bppArgb))
            using (Bitmap translated = new Bitmap(230, 90, PixelFormat.Format32bppArgb))
            using (Graphics normalGraphics = Graphics.FromImage(normal))
            using (Graphics translatedGraphics = Graphics.FromImage(translated))
            {
                Color sentinel = Color.Magenta;
                normalGraphics.Clear(sentinel);
                translatedGraphics.Clear(sentinel);
                button.PaintInto(normalGraphics);
                translatedGraphics.TranslateTransform(21F, 13F);
                translatedGraphics.SetClip(button.ClientRectangle);
                float[] before = translatedGraphics.Transform.Elements;
                RectangleF beforeClip = translatedGraphics.ClipBounds;
                button.PaintInto(translatedGraphics);
                float[] after = translatedGraphics.Transform.Elements;
                for (int index = 0; index < before.Length; index++) Require(Math.Abs(before[index] - after[index]) < 0.001F, "paint changed Graphics.Transform");
                Require(translatedGraphics.ClipBounds == beforeClip, "paint changed the caller's clip");
                Require(translated.GetPixel(1, 1).ToArgb() == sentinel.ToArgb(), "paint leaked outside translated clip");
                Color text = SystemInformation.HighContrast ? SystemColors.ControlText : Color.White;
                Rectangle firstInk = BoundsOfColor(normal, new Rectangle(30, 10, 120, 24), text);
                Rectangle shiftedInk = BoundsOfColor(translated, new Rectangle(51, 23, 120, 24), text);
                Require(!firstInk.IsEmpty, "reference button text is absent");
                firstInk.Offset(21, 13);
                Require(firstInk == shiftedInk, "TextRenderer did not preserve integer translation; expected=" + firstInk + "; actual=" + shiftedInk);
            }
        }

        private static void ParentDisabled()
        {
            using (Panel parent = new Panel())
            using (ModernButton button = new ModernButton { Text = "Preset" })
            using (ModernSwitch toggle = new ModernSwitch { Text = "Input protection" })
            {
                parent.Controls.Add(button);
                parent.Controls.Add(toggle);
                int clicks = 0, changes = 0;
                button.Click += delegate { clicks++; };
                toggle.CheckedChanged += delegate { changes++; };
                button.PerformClick();
                Require(clicks == 1, "enabled child button did not activate");
                parent.Enabled = false;
                Require(!button.Enabled && !toggle.Enabled, "parent Enabled=false did not propagate");
                Require(!button.CanSelect && !toggle.CanSelect, "disabled descendants remain keyboard-selectable");
                button.PerformClick();
                Require(clicks == 1 && changes == 0 && !toggle.Checked, "parent-disabled controls changed state");
                button.Enabled = true;
                toggle.Enabled = true;
                Require(!button.Enabled && !toggle.Enabled, "child local Enabled=true bypassed disabled parent");
                Require((button.AccessibilityObject.State & AccessibleStates.Unavailable) != 0 &&
                    (toggle.AccessibilityObject.State & AccessibleStates.Unavailable) != 0, "disabled state is absent from accessibility");
                parent.Enabled = true;
                Require(button.Enabled && toggle.Enabled && button.CanSelect && toggle.CanSelect, "re-enabled parent did not restore descendants");
                button.PerformClick();
                Require(clicks == 2, "re-enabled button did not activate exactly once");
            }
        }

        private static Point OffsetWithin(Control control, Control ancestor)
        {
            Point offset = Point.Empty;
            for (Control current = control; current != ancestor; current = current.Parent)
            {
                Require(current != null, "control is not a descendant of expected ancestor");
                offset.Offset(current.Left, current.Top);
            }
            return offset;
        }

        private static void ViewportScrolling()
        {
            using (Panel viewport = new Panel { Size = new Size(913, 684), AutoScroll = true })
            using (TableLayoutPanel shell = new TableLayoutPanel { Dock = DockStyle.Fill, MinimumSize = new Size(920, 718),
                ColumnCount = 2, RowCount = 2, Margin = Padding.Empty })
            using (Label version = new Label { Text = "WINDOWS / 2.1", Dock = DockStyle.Fill, Margin = Padding.Empty })
            using (Label hotkeys = new Label { Text = "Ctrl + Alt + Q", Dock = DockStyle.Fill, Margin = Padding.Empty })
            {
                int layouts = 0;
                shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 184F));
                shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
                shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
                shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 29F));
                shell.Controls.Add(version, 0, 1);
                shell.Controls.Add(hotkeys, 1, 1);
                viewport.Controls.Add(shell);
                viewport.CreateControl();
                viewport.PerformLayout();
                // Dock.Fill is ignored by automatic scroll-extent discovery. This
                // explicitly verifies the original failing layout before the fix.
                Require(!viewport.HorizontalScroll.Visible && !viewport.VerticalScroll.Visible && shell.Height > viewport.ClientSize.Height,
                    "original dock-fill clipping fixture did not reproduce");

                viewport.AutoScrollMinSize = shell.MinimumSize;
                viewport.Layout += delegate
                {
                    layouts++;
                    // AutoScrollMinSize does not follow the child's DPI scaling.
                    // Synchronize on Layout; the equality guard bounds re-entry.
                    if (viewport.AutoScrollMinSize != shell.MinimumSize)
                        viewport.AutoScrollMinSize = shell.MinimumSize;
                };
                viewport.PerformLayout();
                Require(viewport.HorizontalScroll.Visible && viewport.VerticalScroll.Visible, "small viewport did not expose scrollbars");
                ScrollFooterIntoView(viewport, shell, hotkeys);
                viewport.AutoScrollPosition = new Point(0, 10000);
                viewport.PerformLayout();
                Rectangle versionBounds = version.Bounds;
                versionBounds.Offset(shell.Location);
                Require(viewport.ClientRectangle.Contains(versionBounds), "sidebar version is not reachable at the left bottom");
                ExpandViewport(viewport, new Size(1150, 900));

                // Scale() exercises WinForms' logical dimension scaling without
                // changing the user's monitors or this process's DPI awareness.
                viewport.Scale(new SizeF(1.5F, 1.5F));
                viewport.PerformLayout();
                Require(shell.MinimumSize == new Size(1380, 1077) && viewport.AutoScrollMinSize == shell.MinimumSize,
                    "150 percent minimum extent did not synchronize");
                viewport.Size = new Size(1300, 990);
                viewport.PerformLayout();
                Require(viewport.HorizontalScroll.Visible && viewport.VerticalScroll.Visible, "scaled small viewport lost scrollbars");
                ScrollFooterIntoView(viewport, shell, hotkeys);
                ExpandViewport(viewport, new Size(1700, 1350));

                for (int index = 0; index < 8; index++)
                {
                    viewport.Size = new Size(1300, 990);
                    viewport.PerformLayout();
                    ScrollFooterIntoView(viewport, shell, hotkeys);
                    ExpandViewport(viewport, new Size(1700, 1350));
                }
                Require(layouts < 200, "viewport extent synchronization produced excessive layout re-entry");
            }
        }

        private static void ScrollFooterIntoView(Panel viewport, Control shell, Control footer)
        {
            viewport.AutoScrollPosition = new Point(10000, 10000);
            viewport.PerformLayout();
            Rectangle visible = footer.Bounds;
            visible.Offset(shell.Location);
            Require(viewport.ClientRectangle.Contains(visible), "footer remains outside the viewport after maximum scroll");
            Require(shell.Location == viewport.AutoScrollPosition, "Dock.Fill content did not move with scroll position");
        }

        private static void ExpandViewport(Panel viewport, Size size)
        {
            viewport.Size = size;
            viewport.PerformLayout();
            Require(!viewport.HorizontalScroll.Visible && !viewport.VerticalScroll.Visible && viewport.AutoScrollPosition == Point.Empty,
                "expanded viewport retained scrollbars or an old scroll offset");
        }

        private static int CountColor(Bitmap bitmap, Rectangle bounds, Color color)
        {
            int count = 0;
            bounds.Intersect(new Rectangle(0, 0, bitmap.Width, bitmap.Height));
            for (int y = bounds.Top; y < bounds.Bottom; y++)
                for (int x = bounds.Left; x < bounds.Right; x++)
                {
                    Color pixel = bitmap.GetPixel(x, y);
                    if (pixel.A > 240 && Math.Abs(pixel.R - color.R) <= 3 && Math.Abs(pixel.G - color.G) <= 3 && Math.Abs(pixel.B - color.B) <= 3) count++;
                }
            return count;
        }

        private static Rectangle BoundsOfColor(Bitmap bitmap, Rectangle bounds, Color color)
        {
            int left = Int32.MaxValue, top = Int32.MaxValue, right = -1, bottom = -1;
            bounds.Intersect(new Rectangle(0, 0, bitmap.Width, bitmap.Height));
            for (int y = bounds.Top; y < bounds.Bottom; y++)
                for (int x = bounds.Left; x < bounds.Right; x++)
                {
                    Color pixel = bitmap.GetPixel(x, y);
                    if (pixel.A <= 240 || Math.Abs(pixel.R - color.R) > 3 || Math.Abs(pixel.G - color.G) > 3 || Math.Abs(pixel.B - color.B) > 3) continue;
                    left = Math.Min(left, x); top = Math.Min(top, y); right = Math.Max(right, x); bottom = Math.Max(bottom, y);
                }
            return right < left ? Rectangle.Empty : Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
        }

        private static void CacheLifetime()
        {
            using (Bitmap bitmap = new Bitmap(48, 48, PixelFormat.Format32bppArgb))
            using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                UiIcons.Draw(graphics, UiGlyph.Play, new Rectangle(0, 0, 48, 48), UiPalette.Accent);
                UiIcons.DisposeCache();
                UiIcons.DisposeCache();
                graphics.Clear(Color.Transparent);
                UiIcons.Draw(graphics, UiGlyph.Play, new Rectangle(0, 0, 48, 48), UiPalette.Accent);
                int count = 0;
                for (int y = 0; y < 48; y++)
                    for (int x = 0; x < 48; x++) if (bitmap.GetPixel(x, y).A > 0) count++;
                Require(count > 10, "disposed icon cache did not reload");
                graphics.Clear(Color.Transparent);
                UiIcons.Draw(graphics, UiGlyph.None, new Rectangle(0, 0, 48, 48), UiPalette.Accent);
                UiIcons.Draw(graphics, (UiGlyph)999, new Rectangle(0, 0, 48, 48), UiPalette.Accent);
                UiIcons.Draw(graphics, UiGlyph.Play, Rectangle.Empty, UiPalette.Accent);
                Require(bitmap.GetPixel(24, 24).A == 0, "empty or unknown glyph should not draw");
            }
        }

        private static Bitmap Render(Control control)
        {
            Bitmap bitmap = new Bitmap(Math.Max(1, control.Width), Math.Max(1, control.Height), PixelFormat.Format32bppArgb);
            try { control.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height)); return bitmap; }
            catch { bitmap.Dispose(); throw; }
        }

        private sealed class PaintButton : ModernButton
        {
            internal void PaintInto(Graphics graphics)
            {
                OnPaint(new PaintEventArgs(graphics, ClientRectangle));
            }

            internal void Hover(bool value)
            {
                if (value) OnMouseEnter(EventArgs.Empty);
                else OnMouseLeave(EventArgs.Empty);
            }
        }
    }
}
