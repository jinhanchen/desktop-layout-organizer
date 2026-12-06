using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

internal static class AutoSaveSettingsUiChecks
{
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint id);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetUserObjectInformation(IntPtr h, int index, StringBuilder text, int bytes, out int needed);
    private static readonly List<string> report = new List<string>();
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;

    [STAThread] private static int Main(string[] args)
    {
        try
        {
            int n;
            var desk = new StringBuilder(256);
            if (!GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, desk, 512, out n) || !desk.ToString().StartsWith("GalleryQa"))
                throw new Exception("Private test desktop required.");
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Run(new DataFile(Path.Combine(args[0], args[1] + ".xml")));
            return 0;
        }
        catch (Exception e) { report.Add(e.ToString()); return 1; }
        finally { File.WriteAllLines(Path.Combine(args[0], args[1] + ".txt"), report, Encoding.UTF8); }
    }

    private static SettingsWindow OpenSettings(Organizer organizer, OrganizerData data)
    {
        ((Timer)typeof(Organizer).GetField("timer", Fields).GetValue(organizer)).Stop();
        // A null startup value keeps this test independent of the user's startup registration.
        var form = new SettingsWindow(organizer, data.Groups, () => new DesktopView.DesktopItem[0], null, data.AdaptiveLayout, data.HideGroupedIcons);
        form.Show();
        Nav(form, "设置");
        return form;
    }

    private static void Run(DataFile file)
    {
        var data = new OrganizerData();
        file.Save(data);
        bool original;
        using (var organizer = new Organizer(null, data, null, true))
        using (var panel = OpenSettings(organizer, data))
        {
            typeof(Organizer).GetField("file", Fields).SetValue(organizer, file);
            var auto = Option(panel);
            var hide = Children(panel).OfType<CheckBox>().Single(c => c.Text == "隐藏已收纳的桌面图标");
            var save = Children(panel).OfType<Button>().Single(c => c.Text == "保存设置");
            var status = (Label)typeof(SettingsWindow).GetField("status", Fields).GetValue(panel);
            original = organizer.AutoSaveLayout;
            Check(auto.Checked == original && !string.IsNullOrWhiteSpace(auto.AccessibleDescription), "switch starts from the organizer preference and exposes its description");
            auto.Checked = !original;
            Check(organizer.AutoSaveLayout == original && status.Text == "有未保存的设置", "changing a draft leaves the saved preference untouched");
            Nav(panel, "首页"); Nav(panel, "设置");
            Check(auto.Checked != original && status.Text == "有未保存的设置", "navigating away and back preserves the draft and its status");
            hide.Checked = !hide.Checked;
            auto.Checked = original;
            Check(status.Text == "有未保存的设置", "reverting only auto-save keeps the other setting dirty");
            hide.Checked = !hide.Checked;
            Check(status.Text == "", "reverting all drafts clears the unsaved status");
            auto.Checked = !original;
            save.PerformClick();
            Application.DoEvents();
            Check(organizer.AutoSaveLayout != original && status.Text == "设置已保存", "Save applies the switch and confirms it");

            foreach (var screen in Screen.AllScreens)
            {
                panel.Location = new Point(screen.WorkingArea.Left + 30, screen.WorkingArea.Top + 30);
                Application.DoEvents();
                panel.Size = panel.MinimumSize;
                Application.DoEvents();
                int dpi = (int)GetDpiForWindow(panel.Handle);
                var viewport = (Panel)typeof(SettingsWindow).GetField("preferences", Fields).GetValue(panel);
                var description = Children(panel).OfType<Label>().Single(l => l.Text == auto.AccessibleDescription);
                var box = viewport.RectangleToClient(description.RectangleToScreen(description.ClientRectangle));
                Check(box.Left >= 0 && box.Right <= viewport.ClientSize.Width && !viewport.HorizontalScroll.Visible &&
                    description.Height >= description.GetPreferredSize(new Size(description.Width, 0)).Height,
                    "the entire explanation wraps without horizontal scrolling at " + dpi + " DPI");
                viewport.ScrollControlIntoView(save); Application.DoEvents();
                var button = viewport.RectangleToClient(save.RectangleToScreen(save.ClientRectangle));
                Check(viewport.ClientRectangle.Contains(button), "Save remains reachable at minimum window size on the " + dpi +
                    " DPI display (viewport " + viewport.ClientRectangle + ", button " + button + ", card " + auto.Parent.Parent.Bounds +
                    ", choices " + auto.Parent.Bounds + ", scroll extent " + viewport.DisplayRectangle + ")");
            }
        }
        var reloaded = file.Load();
        using (var organizer = new Organizer(null, reloaded, null, true))
        using (var panel = OpenSettings(organizer, reloaded))
        {
            var auto = Option(panel);
            Check(organizer.AutoSaveLayout != original && auto.Checked == organizer.AutoSaveLayout, "reopening from the saved XML displays the persisted preference");
            auto.Checked = original;
            Children(panel).OfType<Button>().Single(c => c.Text == "保存设置").PerformClick();
            Check(organizer.AutoSaveLayout == original, "the switch can be applied in either direction");
        }
    }

    private static CheckBox Option(Form form) { return Children(form).OfType<CheckBox>().Single(c => c.Text == "自动保存当前布局"); }
    private static void Nav(Form form, string name)
    {
        Children(form).OfType<Button>().Single(c => c.AccessibleName == name).PerformClick();
        Application.DoEvents();
    }
    private static IEnumerable<Control> Children(Control c)
    {
        foreach (Control child in c.Controls)
        {
            yield return child;
            foreach (var nested in Children(child)) yield return nested;
        }
    }
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
        report.Add("PASS " + message);
    }
}
