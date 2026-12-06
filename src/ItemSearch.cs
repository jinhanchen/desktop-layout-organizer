using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

internal sealed class ItemSearch : Form
{
    private readonly TextBox query;
    private readonly ListView results;
    private readonly IEnumerable<Group> groups;
    private readonly Action<string> openItem;
    private readonly List<Match> matches = new List<Match>();

    private struct Match
    {
        public Group Group;
        public string Path;
    }

    public ItemSearch(IEnumerable<Group> groups) : this(groups, Organizer.OpenPath) { }

    internal ItemSearch(IEnumerable<Group> groups, Action<string> openItem)
    {
        this.groups = groups;
        this.openItem = openItem;
        Text = "查找分组项目";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(680, 470);
        MinimumSize = new Size(400, 260);
        Font = new Font("Microsoft YaHei UI", 10);
        KeyPreview = true;

        query = new TextBox { Dock = DockStyle.Top, AccessibleName = "项目名、分组名或路径" };
        results = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            HideSelection = false, MultiSelect = false, VirtualMode = true, ShowItemToolTips = true, AccessibleName = "搜索结果" };
        results.RetrieveVirtualItem += delegate(object sender, RetrieveVirtualItemEventArgs e) {
            var match = matches[e.ItemIndex];
            e.Item = new ListViewItem(new[] { Organizer.ItemName(match.Path), match.Group.Name,
                Path.GetDirectoryName(match.Path) ?? match.Path }) { Tag = match.Path, ToolTipText = match.Path };
        };
        results.SearchForVirtualItem += FindRowByName;
        results.Columns.Add("项目", 270);
        results.Columns.Add("分组", 150);
        results.Columns.Add("位置", 225);
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 1,
            RowCount = 2 };
        var input = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        input.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        input.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        input.Controls.Add(new Label { Text = "搜索", Anchor = AnchorStyles.Left, AutoSize = true }, 0, 0);
        input.Controls.Add(query, 1, 0);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(input, 0, 0);
        root.Controls.Add(results, 0, 1);
        Controls.Add(root);
        query.TextChanged += delegate { RefreshResults(); };
        results.DoubleClick += delegate { OpenSelected(); };
        RefreshResults();
        Shown += delegate { SelectFirst(); query.Focus(); };
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            Close();
            e.SuppressKeyPress = true;
            return;
        }
        if (e.KeyCode == Keys.Down && query.Focused && matches.Count > 0)
        {
            results.Focus();
            if (results.SelectedIndices.Count == 0) SelectFirst();
            e.SuppressKeyPress = true;
            return;
        }
        if (e.KeyCode == Keys.Enter)
        {
            OpenSelected();
            e.SuppressKeyPress = true;
            return;
        }
        base.OnKeyDown(e);
    }

    private void RefreshResults()
    {
        var match = query.Text.Trim();
        results.BeginUpdate();
        try
        {
            results.SelectedIndices.Clear();
            matches.Clear();
            foreach (var group in groups)
            {
                bool entireGroup = match.Length == 0 || Contains(group.Name, match);
                foreach (var path in group.Paths)
                {
                    // The displayed name is the final part of the path, with the shortcut extension omitted.
                    if (entireGroup || Contains(path, match)) matches.Add(new Match { Group = group, Path = path });
                }
            }
            results.VirtualListSize = matches.Count;
            SelectFirst();
            results.Invalidate();
        }
        finally
        {
            results.EndUpdate();
        }
    }

    private void SelectFirst()
    {
        if (!results.IsHandleCreated || matches.Count == 0) return;
        results.SelectedIndices.Add(0);
        results.EnsureVisible(0);
    }

    private void FindRowByName(object sender, SearchForVirtualItemEventArgs e)
    {
        if (!e.IsTextSearch || matches.Count == 0) return;
        for (int offset = 0; offset < matches.Count; offset++)
        {
            int index = (Math.Max(0, e.StartIndex) + offset) % matches.Count;
            string name = Organizer.ItemName(matches[index].Path);
            if (e.IsPrefixSearch ? name.StartsWith(e.Text, StringComparison.CurrentCultureIgnoreCase) :
                string.Equals(name, e.Text, StringComparison.CurrentCultureIgnoreCase))
            {
                e.Index = index;
                return;
            }
        }
    }

    private static bool Contains(string value, string match)
    {
        return value.IndexOf(match, StringComparison.CurrentCultureIgnoreCase) >= 0;
    }

    private void OpenSelected()
    {
        if (results.SelectedIndices.Count == 1)
            openItem(matches[results.SelectedIndices[0]].Path);
    }
}
