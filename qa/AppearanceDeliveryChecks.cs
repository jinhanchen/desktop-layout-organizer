using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal static class AppearanceDeliveryChecks
{
    private static readonly List<string> result = new List<string>();

    internal static void Run(string output)
    {
        var a = new Group { Name = "项目" };
        var b = new Group { Name = "个人空间" };
        var data = new OrganizerData { Groups = { a, b } };
        try
        {
            using (var context = new Organizer(null, data, null, true))
            using (var form = FrameQa.Create(context, data, () => new DesktopView.DesktopItem[0]))
            {
                form.Show();
                Button(form, "外观").PerformClick();
                FrameQa.Pump(140);
                InteractionChecks.Capture(form, Path.Combine(output, "appearance.png"));
                var normal = form.Size;
                form.Size = form.MinimumSize;
                FrameQa.Pump(120);
                InteractionChecks.Capture(form, Path.Combine(output, "appearance-narrow.png"));
                Assert(!FrameQa.Children(form).OfType<ScrollableControl>().Any(c => c.Visible && c.HorizontalScroll.Visible),
                    "appearance page fits horizontally at minimum width");
                form.Size = normal;
                FrameQa.Pump(60);
                var sliders = FrameQa.Children(form).OfType<TrackBar>().Where(c => c.Visible).ToArray();
                Assert(sliders.Length == 2 && sliders.All(s => s.Minimum == 0 && s.Maximum == 100), "two material sliders span 0–100%");
                var blur = sliders.Single(c => c.AccessibleName.Contains("磨砂"));
                var transparent = sliders.Single(c => c.AccessibleName.Contains("透明"));
                var before = context.Appearance;
                blur.Value = 79;
                transparent.Value = 61;
                Assert(context.Appearance.Blur == before.Blur && context.Appearance.Transparency == before.Transparency, "draft is isolated until Apply");
                Button(form, "应用").PerformClick();
                Assert(context.Appearance.Blur == 79 && context.Appearance.Transparency == 61, "Apply commits both settings");
                Button(form, "设置").PerformClick();
                Button(form, "外观").PerformClick();
                Assert(blur.Value == 79 && transparent.Value == 61, "settings survive navigation");
                Button(form, "格子管理").PerformClick();
                var gallery = FrameQa.Children(form).Single(c => c.AccessibleName == "全部格子和项目").AccessibilityObject;
                var style = Enumerable.Range(0, gallery.GetChildCount()).Select(gallery.GetChild).Single(n => n.Name == "格子外观「项目」");
                Assert(style.Bounds.Width > 0, "gallery card exposes the group style editor");
                EditDialog(form, output, false, false);
                Assert(a.Symbol == "" && a.AccentColor == "", "cancel discards group changes");
                EditDialog(form, output, true, false);
                Assert(a.Symbol == "star" && a.AccentColor.Length == 7 && b.Symbol == "" && b.AccentColor == "",
                    "save only changes the selected group");
                EditDialog(form, output, true, true);
                Assert(a.AccentColor == "" && AppearanceStyle.EffectiveColor(context.Appearance, a) == AppearanceStyle.EffectiveColor(context.Appearance, b),
                    "restoring inheritance clears the color override");
            }
        }
        finally { File.WriteAllLines(Path.Combine(output, "appearance-checks.txt"), result); }
    }

    private static void EditDialog(Form form, string output, bool save, bool inherit)
    {
        Exception error = null;
        form.BeginInvoke(new Action(delegate {
            Form modal = Application.OpenForms.Cast<Form>().LastOrDefault(f => f != form && f.Modal);
            try
            {
                if (modal == null) throw new Exception("No visible group editor");
                Assert(FrameQa.Children(modal).OfType<Button>().Count(b => b.Visible &&
                    (b.AccessibleName == "应用" || b.Text == "应用")) == 1,
                    "Apply has a unique accessible name distinct from all symbol choices");
                if (inherit) Button(modal, "跟随默认").PerformClick();
                else
                {
                    Button(modal, "星标").PerformClick();
                    Button(modal, "松绿").PerformClick();
                }
                FrameQa.Pump(80);
                if (!inherit && save) InteractionChecks.Capture(modal, Path.Combine(output, "group-style.png"));
                Button(modal, save ? "应用" : "取消").PerformClick();
            }
            catch (Exception problem) { error = problem; }
            finally { if (modal != null && !modal.IsDisposed && modal.Visible) modal.Close(); }
        }));
        var gallery = FrameQa.Children(form).Single(c => c.AccessibleName == "全部格子和项目").AccessibilityObject;
        Enumerable.Range(0, gallery.GetChildCount()).Select(gallery.GetChild).Single(n => n.Name == "格子外观「项目」").DoDefaultAction();
        if (error != null) throw error;
    }

    private static Button Button(Control parent, string name)
    {
        var buttons = FrameQa.Children(parent).OfType<Button>().Where(b => b.Visible).ToList();
        return buttons.FirstOrDefault(b => b.AccessibleName == name || b.Text == name) ??
            buttons.FirstOrDefault(b => (b.AccessibleName ?? "").Contains(name) || b.Text.Contains(name)) ??
            throwButton(name, buttons);
    }

    private static Button throwButton(string name, IEnumerable<Button> buttons)
    {
        throw new InvalidOperationException("Missing " + name + ". Visible buttons: " +
            string.Join(", ", buttons.Select(b => (b.AccessibleName ?? "") + "/" + b.Text)));
    }

    private static void Assert(bool ok, string message)
    {
        result.Add((ok ? "PASS " : "FAIL ") + message);
        if (!ok) throw new InvalidOperationException(message);
    }
}
