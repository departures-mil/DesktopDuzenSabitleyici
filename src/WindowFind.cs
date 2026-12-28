using System.Globalization;

namespace DDS;

internal sealed class WindowFind : Form
{
    private readonly Form target;
    private readonly TextBox query = new() { Dock = DockStyle.Top };
    private readonly ListBox results = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly Label count = new() { Dock = DockStyle.Bottom, AutoSize = true };
    private readonly CompareInfo comparison;
    private readonly string empty;

    private sealed record Hit(string Text, Control Control, int Row = -1)
    {
        public override string ToString() => Text;
    }

    internal WindowFind(Form target)
    {
        this.target = target;
        empty = Lang.Current switch
        {
            "en" => "No matches",
            "ar" => "لا توجد نتائج",
            _ => "Sonuç yok"
        };
        comparison = CultureInfo.GetCultureInfo(Lang.Current).CompareInfo;
        Text = Lang.T("window_find");
        query.AccessibleName = Text;
        results.AccessibleName = Text;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        MaximizeBox = false;
        ClientSize = new Size(440, 265);
        Theme.Dialog(this);
        query.BackColor = results.BackColor = Theme.Input;
        query.ForeColor = results.ForeColor = Theme.Text;
        Theme.DarkScroll(query);
        Theme.DarkScroll(results);
        Controls.Add(results);
        Controls.Add(query);
        Controls.Add(count);
        query.TextChanged += (_, _) => Search();
        results.DoubleClick += (_, _) => Reveal();
        Shown += (_, _) => query.Focus();
    }

    private static IEnumerable<Hit> Contents(Control parent)
    {
        foreach (Control control in parent.Controls)
        {
            if (!control.Visible) continue;
            if (control is ListView list)
            {
                foreach (ListViewItem item in list.Items)
                    yield return new Hit(string.Join(" · ", item.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(s => s.Text)), list, item.Index);
            }
            else if (control is ListBox box)
            {
                for (int i = 0; i < box.Items.Count; i++)
                    yield return new Hit(box.GetItemText(box.Items[i]) ?? "", box, i);
            }
            else if (control is Label or ButtonBase or TextBoxBase or ComboBox)
            {
                if (control is TextBox secret && (secret.UseSystemPasswordChar || secret.PasswordChar != '\0')) continue;
                if (control.Text.Length > 0) yield return new Hit(control.Text, control);
            }
            foreach (Hit child in Contents(control)) yield return child;
        }
    }

    private void Search()
    {
        results.BeginUpdate();
        try
        {
            results.Items.Clear();
            if (query.Text.Length > 0)
                foreach (Hit item in Contents(target))
                    if (comparison.IndexOf(item.Text, query.Text, CompareOptions.IgnoreCase) >= 0)
                        results.Items.Add(item);
            if (results.Items.Count > 0) results.SelectedIndex = 0;
            count.Text = results.Items.Count > 0 ? results.Items.Count.ToString() : query.Text.Length > 0 ? empty : "";
        }
        finally { results.EndUpdate(); }
    }

    private void Reveal()
    {
        if (results.SelectedItem is not Hit hit) return;
        Close();
        if (hit.Control.IsDisposed) return;
        for (Control? parent = hit.Control.Parent; parent != null; parent = parent.Parent)
            if (parent is ScrollableControl scroll) scroll.ScrollControlIntoView(hit.Control);
        hit.Control.Focus();
        if (hit.Control is ListBox box && hit.Row < box.Items.Count) box.SelectedIndex = hit.Row;
        if (hit.Control is ListView list && hit.Row < list.Items.Count)
        {
            list.SelectedIndices.Clear();
            list.Items[hit.Row].Selected = true;
            list.EnsureVisible(hit.Row);
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keys)
    {
        if (keys == Keys.Escape) { Close(); return true; }
        if (keys == (Keys.Control | Keys.F)) { query.Focus(); query.SelectAll(); return true; }
        if (keys == Keys.Enter && results.Focused) { Reveal(); return true; }
        if (keys is Keys.Enter or Keys.F3 || keys == (Keys.Shift | Keys.Enter) || keys == (Keys.Shift | Keys.F3))
        {
            int n = results.Items.Count;
            if (n > 0) results.SelectedIndex = (results.SelectedIndex + (keys.HasFlag(Keys.Shift) ? n - 1 : 1)) % n;
            return true;
        }
        return base.ProcessCmdKey(ref msg, keys);
    }
}
