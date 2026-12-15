using System.Runtime.InteropServices;

internal sealed partial class PreviewForm
{
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint process);

    private IntPtr previousWindow = GetForegroundWindow();
    private readonly Dictionary<TabPage, (IntPtr Handle, uint Process)> origins = [];
    private readonly List<(WorkspaceItem Item, Image? Pixels)> closed = [];
    private TabPage? dragTab;
    private Point dragStart;

    private void SetupCommands()
    {
        var commands = new IconButton("\uE712", "コマンドを検索 (Ctrl+K)");
        commands.Click += (_, _) => Palette();
        tools.Controls.Add(commands);
        tools.Controls.SetChildIndex(commands, 2);
        tabs.ShowToolTips = true;
        tabs.MouseDoubleClick += (_, e) =>
        {
            if (tabs.SelectedIndex >= 0 && tabs.GetTabRect(tabs.SelectedIndex).Contains(e.Location)
                && !tabs.CloseBounds(tabs.SelectedIndex).Contains(e.Location))
                RenameTab();
        };
        tabs.MouseDown += (_, e) =>
        {
            dragStart = e.Location;
            dragTab = e.Button == MouseButtons.Left && tabs.SelectedIndex >= 0 &&
                tabs.GetTabRect(tabs.SelectedIndex).Contains(e.Location) ? tabs.SelectedTab : null;
        };
        tabs.MouseUp += (_, e) =>
        {
            var page = dragTab;
            dragTab = null;
            if (page is not null && tabs.TabPages.Contains(page) && !ClientRectangle.Contains(PointToClient(tabs.PointToScreen(e.Location))))
            { Detach(page); return; }
            if (page is null || !tabs.TabPages.Contains(page) ||
                Math.Abs(e.X - dragStart.X) < SystemInformation.DragSize.Width)
                return;
            for (var i = 0; i < tabs.TabCount; i++)
                if (tabs.GetTabRect(i).Contains(e.Location))
                {
                    MoveTab(page, i);
                    break;
                }
        };
        Disposed += (_, _) => ClearClosed(false);
    }

    internal void MoveTab(TabPage page, int index)
    {
        if (index < 0 || index >= tabs.TabCount || tabs.TabPages[index] == page)
            return;
        tabs.TabPages.Remove(page);
        tabs.TabPages.Insert(index, page);
        tabs.SelectedTab = page;
        ScheduleWorkspaceSave();
    }

    private void RenameTab()
    {
        if (tabs.SelectedTab is not { } page)
            return;
        var name = QuickDialog.Input(this, "タブ名を変更", page.Text);
        if (string.IsNullOrWhiteSpace(name) || page.IsDisposed)
            return;
        page.ToolTipText = page.Text = name.Trim()[..Math.Min(name.Trim().Length, 100)];
        ScheduleWorkspaceSave();
    }

    private void Remember(TabPage page)
    {
        ForgetLinks(page);
        origins.Remove(page);
        if (Temporary(page)) return;
        var view = page.Controls.Count > 0 ? page.Controls[0] : null;
        if (view is TextItemView text)
            closed.Add((text.CaptureWorkspaceItem(page.Text), null));
        else if (view is ImageItemView image)
        {
            // Reuse the saved PNG. Transfer ownership of at most one unsaved bitmap.
            if (!savedImages.Contains(image.Id))
            {
                var old = closed.FindIndex(entry => entry.Pixels is not null);
                if (old >= 0)
                {
                    closed[old].Pixels!.Dispose();
                    closed.RemoveAt(old);
                }
                image.KeepPixels = true;
            }
            closed.Add((new WorkspaceItem(page.Text, null, "", "", false, image.Id),
                image.KeepPixels ? image.Image : null));
        }
        else if (page.Tag is WorkspaceItem item)
            closed.Add((item with { Title = page.Text }, null));
        if (closed.Count > 5)
        {
            closed[0].Pixels?.Dispose();
            closed.RemoveAt(0);
        }
    }

    internal void Reopen()
    {
        if (closed.Count == 0)
            return;
        var (item, pixels) = closed[^1];
        closed.RemoveAt(closed.Count - 1);
        if (item.ImageId is null)
            AttachItem(item.Title, new TextItemView(item.Source!, editText, item));
        else if (pixels is not null)
            AttachItem(item.Title, CreateImageView(pixels, item.ImageId));
        else
        {
            AttachItem(item.Title, null, item);
            _ = LoadSelectedImageAsync();
        }
        ScheduleWorkspaceSave();
    }

    private void ClearClosed(bool save)
    {
        foreach (var entry in closed)
            entry.Pixels?.Dispose();
        closed.Clear();
        if (save)
            ScheduleWorkspaceSave();
    }

    internal void CopyAndReturn()
    {
        if (tabs.SelectedTab is not { } tab || tab.Controls.Count == 0)
            return;
        var copied = tab.Controls[0] switch
        {
            ImageItemView image => image.CopyImage(),
            TextItemView text => text.CopyResult(),
            _ => false
        };
        if (!copied)
            return;
        if (origins.TryGetValue(tab, out var origin) &&
            GetWindowThreadProcessId(origin.Handle, out var pid) != 0 &&
            pid == origin.Process && SetForegroundWindow(origin.Handle))
            return;
        WindowState = FormWindowState.Minimized;
    }

    internal bool WorkspaceKey(Keys key)
    {
        switch (key)
        {
            case Keys.F11:
            case Keys.Escape when compact: ToggleCompact(); break;
            case Keys.Control | Keys.Shift | Keys.N: AddItem("一時", new TextItemView("", editText), temporary: true); break;
            case Keys.Control | Keys.Alt | Keys.V: ImportClipboard(true); break;
            case Keys.Control | Keys.N: NewDraft(); break;
            case Keys.Control | Keys.Shift | Keys.Q: ToggleQuick(); break;
            case Keys.Control | Keys.Alt | Keys.T: DuplicateTab(); break;
            case Keys.Control | Keys.K: Palette(); break;
            case Keys.Control | Keys.P: Palette(true); break;
            case Keys.Control | Keys.Shift | Keys.Enter: CopyAndReturn(); break;
            case Keys.Control | Keys.Shift | Keys.T: Reopen(); break;
            case Keys.F2: RenameTab(); break;
            case Keys.Control | Keys.Shift | Keys.PageUp:
            case Keys.Control | Keys.Shift | Keys.PageDown:
                if (tabs.SelectedTab is { } page)
                    MoveTab(page, tabs.SelectedIndex + ((key & Keys.KeyCode) == Keys.PageDown ? 1 : -1));
                break;
            default: return false;
        }
        return true;
    }

    private void Palette(bool onlyTabs = false)
    {
        var actions = new List<(string, Action)>();
        if (!onlyTabs)
        {
            actions.Add(("一時タブ  Ctrl+Shift+N", () => WorkspaceKey(Keys.Control | Keys.Shift | Keys.N)));
            actions.Add(("一時取り込み  Ctrl+Alt+V", () => ImportClipboard(true)));
            actions.Add(("形式を指定して取り込み", PickFormat));
            actions.Add(("クリップボードを元に戻す", RestoreClipboard));
            actions.Add(("選択タブの操作", BatchMenu));
            actions.Add(("集中表示  F11", ToggleCompact));
            if (tabs.SelectedTab is { } current)
            {
                actions.Add(("別ウィンドウへ", () => Detach(current)));
                if (View(current) is ImageItemView image) image.PictureCommands(actions);
                if (View(current) is TextItemView text)
                    actions.Add(("クリップボードを追記", () => { if (Separator() is { } s) text.Append(s); }));
            }
            actions.Add(("新規タブ  Ctrl+N", NewDraft));
            actions.Add(("タブ複製  Ctrl+Alt+T", DuplicateTab));
            actions.Add(("クイック操作切替  Ctrl+Shift+Q", ToggleQuick));
            actions.Add(("取り込み  Ctrl+Shift+V", AddClipboardItem));
            actions.Add(("コピーして戻る  Ctrl+Shift+Enter", CopyAndReturn));
            actions.Add(("タブ名を変更  F2", RenameTab));
            actions.Add(("閉じたタブを復元  Ctrl+Shift+T", Reopen));
            actions.Add(("閉じたタブの履歴を消去", () => ClearClosed(true)));
            actions.Add(("設定", ShowSettings));
            if (tabs.SelectedTab?.Controls.OfType<TextItemView>().FirstOrDefault() is { } editor)
                editor.AddCommands(actions);
        }
        foreach (TabPage page in tabs.TabPages)
            actions.Add(($"タブ {tabs.TabPages.IndexOf(page) + 1}  {page.Text}",
                () => { if (tabs.TabPages.Contains(page)) tabs.SelectedTab = page; }));
        QuickDialog.Choose(this, onlyTabs ? "タブ検索" : "コマンド検索", actions);
    }
}

internal static class QuickDialog
{
    internal static string? Input(Control owner, string title, string initial)
    {
        using var dialog = Create(owner, title, 80);
        var box = new TextBox { Dock = DockStyle.Top, Text = initial, AccessibleName = title };
        var ok = new Button { Dock = DockStyle.Bottom, Text = "OK", DialogResult = DialogResult.OK };
        dialog.Controls.AddRange([box, ok]);
        dialog.AcceptButton = ok;
        dialog.Shown += (_, _) => box.SelectAll();
        WindowAppearance.ApplyPalette(dialog, owner.FindForm() is PreviewForm { DarkMode: true });
        return dialog.ShowDialog(owner) == DialogResult.OK ? box.Text : null;
    }

    private static Form Create(Control owner, string title, int height)
    {
        var dialog = new Form { Text = title, ClientSize = new Size(470, height), Padding = new Padding(10),
            StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, KeyPreview = true,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false };
        dialog.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) dialog.Close(); };
        return dialog;
    }

    internal static void Choose(Control owner, string title, List<(string Name, Action Run)> actions)
    {
        using var dialog = Create(owner, title, 300);
        var filter = new TextBox { Dock = DockStyle.Top, AccessibleName = title, PlaceholderText = "検索  ·  ↑ ↓ で選択、Enter で実行" };
        var list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, TabStop = false, HorizontalScrollbar = true };
        var matches = new List<Action>();
        void RefreshList()
        {
            list.BeginUpdate();
            list.Items.Clear();
            matches.Clear();
            foreach (var (name, run) in actions)
                if (name.Contains(filter.Text, StringComparison.OrdinalIgnoreCase))
                {
                    list.Items.Add(name);
                    matches.Add(run);
                }
            if (matches.Count > 0)
                list.SelectedIndex = 0;
            list.EndUpdate();
        }
        filter.TextChanged += (_, _) => RefreshList();
        dialog.KeyDown += (_, e) =>
        {
            if (matches.Count == 0 || e.KeyCode is not (Keys.Enter or Keys.Up or Keys.Down))
                return;
            e.SuppressKeyPress = true;
            if (e.KeyCode == Keys.Enter)
                dialog.DialogResult = DialogResult.OK;
            else
                list.SelectedIndex = Math.Clamp(list.SelectedIndex + (e.KeyCode == Keys.Up ? -1 : 1), 0, matches.Count - 1);
        };
        list.DoubleClick += (_, _) => dialog.DialogResult = DialogResult.OK;
        dialog.Controls.AddRange([list, filter]);
        dialog.Shown += (_, _) => filter.Focus();
        WindowAppearance.ApplyPalette(dialog, owner.FindForm() is PreviewForm { DarkMode: true });
        RefreshList();
        if (dialog.ShowDialog(owner) == DialogResult.OK && list.SelectedIndex >= 0)
            matches[list.SelectedIndex]();
    }
}
