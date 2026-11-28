using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace AutoContinueApp
{
    public static class MainFormTests
    {
        public static int Run(string resultPath)
        {
            var lines = new List<string>();
            int failures = 0;
            Thread worker = new Thread(delegate()
            {
                string directory = Path.Combine(Path.GetTempPath(), "AutoContinue-Form-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(directory);
                try
                {
                    string path = Path.Combine(directory, "settings.json");
                    SettingsStore store = new SettingsStore(path);
                    AppLogger logger = new AppLogger(Path.Combine(directory, "app.log"));
                    using (MainForm form = new MainForm(null, logger, false, false, store))
                    {
                        Require(Field<Control>(form, "brandMark").ContextMenuStrip == null, "brand mark must not own a menu");
                        Require(Field<NotifyIcon>(form, "tray").ContextMenuStrip.Items.Count == 7, "tray menu missing actions");
                        lines.Add("PASS main brand has no menu while tray keeps seven menu entries");
                        Require(!Field<NotifyIcon>(form, "tray").Visible, "isolated form test exposed a tray icon");
                        int[] expected = { 5, 5, 1, 0, 0 };
                        string[] names = { "idleInput", "cooldownInput", "intervalInput", "delayInput", "maxInput" };
                        for (int i = 0; i < names.Length; i++) Require(Field<ModernStepper>(form, names[i]).Value == expected[i], "wrong new-machine value: " + names[i]);
                        lines.Add("PASS new form loads shared cadence defaults 5/5/1/0/0");
                        Button preset = FindButton(form, "默认  5 / 5 秒");
                        Require(preset != null, "default cadence preset is missing");
                        for (int i = 0; i < names.Length; i++) Field<ModernStepper>(form, names[i]).Value = 20;
                        typeof(Button).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(preset, new object[] { EventArgs.Empty });
                        for (int i = 0; i < names.Length; i++) Require(Field<ModernStepper>(form, names[i]).Value == expected[i], "default preset differs from new-machine cadence: " + names[i]);
                        lines.Add("PASS cadence preset restores all five requested default values");
                        typeof(MainForm).GetField("refreshing", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(form, true);
                        Invoke(form, "UpdateSnapshot", Field<MultiSessionEngine>(form, "engine").Snapshot);
                        Require(Field<Button>(form, "refreshButton").Enabled, "background title refresh made manual discovery flicker disabled");
                        typeof(MainForm).GetField("refreshing", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(form, false);
                        lines.Add("PASS background title refresh keeps the manual discovery button available");
                        CheckBox force = Field<CheckBox>(form, "forceInputCheck");
                        CheckBox replace = Field<CheckBox>(form, "replaceInputCheck");
                        CheckBox title = Field<CheckBox>(form, "idleTitleCheck");
                        Require(!force.Checked && !replace.Checked, "replacement must start opt-in");
                        force.Checked = true;
                        Require(!replace.Enabled && force.Enabled, "force option should take precedence without disabling itself");
                        Require(!title.Enabled && title.Checked, "force mode must disable idle-title filtering while retaining its value");
                        Require(Field<Label>(form, "titleGuardLabel").Text.Contains("忙碌") && !Field<Label>(form, "titleGuardLabel").Text.Contains("确认界面等待"),
                            "force summary still describes ordinary confirmation waiting");
                        Require(Field<Label>(form, "logGuardLabel").Text.Contains("控制台"), "force summary does not show independent console activity");
                        string forceTip = Field<ToolTip>(form, "tips").GetToolTip(force);
                        Require(forceTip.Split('\n').Length == 3 && forceTip.Contains("静默"), "force tooltip lost its short three-line explanation");
                        force.Checked = false;
                        Require(title.Enabled && title.Checked, "force off must restore prior idle-title setting");
                        title.Checked = false;
                        force.Checked = true;
                        Require(!title.Enabled && !title.Checked, "force mode changed an originally disabled title setting");
                        force.Checked = false;
                        Require(title.Enabled && !title.Checked, "force off changed the disabled title preference");
                        title.Checked = true;
                        force.Checked = true;
                        lines.Add("PASS force mode preserves both title preferences and shows console-based short guidance");
                        replace.Checked = true;
                        Field<TextBox>(form, "messageBox").Text = "测试继续";
                        Invoke(form, "SaveValues", false);
                        force.Checked = false;
                        Require(replace.Enabled && replace.Checked, "turning force off lost previous replacement preference");
                        lines.Add("PASS force switch precedence and retained ordinary replacement choice");
                    }
                    string notice;
                    AppSettings saved = store.Load(out notice);
                    Require(notice == null && saved.ForceReplaceInput && saved.ReplaceExistingInput && saved.Message == "测试继续", "force setting was not persisted");
                    using (MainForm reopened = new MainForm(null, logger, false, false, store))
                    {
                        Invoke(reopened, "UpdateSnapshot", Field<MultiSessionEngine>(reopened, "engine").Snapshot);
                        Require(Field<CheckBox>(reopened, "forceInputCheck").Checked, "reopen lost force option");
                        Require(!Field<CheckBox>(reopened, "replaceInputCheck").Enabled, "reopen lost force precedence");
                        Require(!Field<CheckBox>(reopened, "idleTitleCheck").Enabled && Field<CheckBox>(reopened, "idleTitleCheck").Checked,
                            "reopen lost preserved idle-title preference or force disabling");
                        Require(Field<TextBox>(reopened, "messageBox").Text == "测试继续", "reopen lost message");
                        Require(!Field<MultiSessionEngine>(reopened, "engine").IsRunning, "reopen started monitoring");
                        lines.Add("PASS isolated edit-save-reopen preserves inputs and stays paused");
                        reopened.Dispose();
                        Require(Field<MultiSessionEngine>(reopened, "engine").WaitForShutdown(3000), "form left worker running");
                    }
                    lines.Add("PASS unshown form disposes workers and timers without production settings or targets");
                }
                catch (Exception error) { failures++; lines.Add("FAIL " + error); }
                finally
                {
                    UiIcons.DisposeCache();
                    foreach (string file in Directory.GetFiles(directory)) File.Delete(file);
                    Directory.Delete(directory);
                }
            });
            worker.IsBackground = true;
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            if (!worker.Join(30000)) { failures++; lines.Add("FAIL isolated main form tests timed out"); }
            lines.Add("TOTAL main form groups=8; failures=" + failures + "; production UI=0; Claude interactions=0");
            File.WriteAllLines(resultPath, lines.ToArray(), new UTF8Encoding(false));
            return failures;
        }
        private static T Field<T>(object target, string name)
        {
            return (T)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(target);
        }
        private static Button FindButton(Control parent, string text)
        {
            foreach (Control child in parent.Controls)
            {
                if (child is Button && child.Text == text) return (Button)child;
                Button found = FindButton(child, text);
                if (found != null) return found;
            }
            return null;
        }
        private static object Invoke(object target, string name, params object[] values)
        {
            return target.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(target, values);
        }
        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
