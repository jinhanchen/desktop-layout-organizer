using System;
using System.Drawing;
using System.Windows.Forms;

internal static class GroupNameEditor
{
    internal static TextBox Begin(Control parent, Rectangle bounds, Font font, string name, Action<string> apply)
    {
        var editor = new NameBox {
            AccessibleName = "格子名称", Bounds = bounds, Font = font, Text = name,
            MaxLength = Math.Max(64, name.Length), BorderStyle = BorderStyle.FixedSingle,
            ForeColor = SystemColors.WindowText, BackColor = SystemColors.Window
        };
        bool finished = false;
        Action<bool> finish = delegate(bool save) {
            if (finished) return;
            finished = true;
            string value = editor.Text.Trim();
            editor.Hide();
            editor.Dispose();
            if (save && !parent.Disposing && !parent.IsDisposed && value.Length > 0 && value != name)
                apply(value);
        };
        editor.KeyDown += delegate(object sender, KeyEventArgs e) {
            if (editor.Composing || (e.KeyCode != Keys.Escape && e.KeyCode != Keys.Enter)) return;
            e.SuppressKeyPress = true;
            finish(e.KeyCode == Keys.Enter);
        };
        editor.Leave += delegate { finish(true); };
        var form = parent.FindForm();
        if (form != null)
        {
            FormClosingEventHandler close = delegate { finish(true); };
            EventHandler deactivate = delegate { if (!editor.Composing) finish(true); };
            form.FormClosing += close;
            form.Deactivate += deactivate;
            editor.Disposed += delegate {
                form.FormClosing -= close;
                form.Deactivate -= deactivate;
            };
        }
        parent.Controls.Add(editor);
        editor.BringToFront();
        editor.Focus();
        editor.SelectAll();
        return editor;
    }

    internal sealed class NameBox : TextBox
    {
        internal bool Composing;
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x010D) Composing = true; // WM_IME_STARTCOMPOSITION
            if (message.Msg == 0x010E) Composing = false; // WM_IME_ENDCOMPOSITION
            base.WndProc(ref message);
        }
    }
}
