using System.Runtime.InteropServices;

internal sealed partial class PreviewForm
{
    private readonly HashSet<TabPage> pinned = [];
    private readonly HashSet<TabPage> marked = [];
    private readonly Dictionary<TabPage, Form> floating = [];
    private ContextMenuStrip? tabMenu;
    private bool compact;
    internal string LastInstruction = "";
    internal static bool Temporary(TabPage? tab) => tab?.Name == "private";
    private Control? View(TabPage page) => floating.TryGetValue(page, out var child)
        ? child.Controls.OfType<UserControl>().FirstOrDefault() : page.Controls.Count == 0 ? null : page.Controls[0];
    private void SetupBatch()
    {
        tabs.Deselecting += (_, _) => { if (compact) ToggleCompact(); };
        tabs.Resize += (_, _) => { if (compact) tabs.Region = new Region(tabs.DisplayRectangle); };
        tabs.MouseDown += (_, e) =>
        {
            for (int i = 0; i < tabs.TabCount; i++)
            {
                if (!tabs.GetTabRect(i).Contains(e.Location) || tabs.CloseBounds(i).Contains(e.Location)) continue;
                var page = tabs.TabPages[i];
                if (e.Button == MouseButtons.Right)
                {
                    tabs.SelectedTab = page;
                    TabMenu(page, e.Location);
                }
                else if (e.Button == MouseButtons.Left && ModifierKeys.HasFlag(Keys.Control))
                    ToggleMark(page);
                break;
            }
        };
        Disposed += (_, _) => { tabMenu?.Dispose(); clipboardUndo.Dispose(); };
    }

    private void ToggleMark(TabPage page)
    {
        if (!marked.Remove(page)) marked.Add(page);
        tabs.Invalidate();
    }

    private void TabMenu(TabPage page, Point point)
    {
        tabMenu?.Dispose();
        var menu = tabMenu = new ContextMenuStrip();
        void Item(string label, Action action) => menu.Items.Add(label, null, (_, _) =>
        {
            if (tabs.TabPages.Contains(page)) action();
        });
        Item("名前を変更", RenameTab);
        Item("複製", DuplicateTab);
        Item("内容をコピー", () =>
        {
            if (View(page) is TextItemView editor) editor.CopyResult();
            if (View(page) is ImageItemView picture) picture.CopyImage();
        });
        Item(pinned.Contains(page) ? "固定解除" : "固定", () =>
        {
            if (!pinned.Remove(page)) pinned.Add(page);
            tabs.Invalidate();
        });
        Item("別ウィンドウへ", () => Detach(page));
        Item(marked.Contains(page) ? "選択解除" : "複数選択に追加", () => ToggleMark(page));
        Item("選択タブの操作…", BatchMenu);
        Item("左側を閉じる", () => CloseMany(p => tabs.TabPages.IndexOf(p) < tabs.TabPages.IndexOf(page)));
        Item("右側を閉じる", () => CloseMany(p => tabs.TabPages.IndexOf(p) > tabs.TabPages.IndexOf(page)));
        Item("他のタブを閉じる", () => CloseMany(p => p != page));
        Item("閉じたタブを復元", Reopen);
        menu.Show(tabs, point);
    }

    private void CloseMany(Func<TabPage, bool> predicate)
    {
        var pages = tabs.TabPages.Cast<TabPage>().Where(p => predicate(p) && !pinned.Contains(p) && !floating.ContainsKey(p)).ToArray();
        if (pages.Length == 0) return;
        if ((pages.Length > 5 || pages.Any(Temporary)) &&
            MessageBox.Show(this, "復元できないタブが含まれる可能性があります。閉じますか？", "一括操作",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        foreach (var p in pages) CloseTab(tabs.TabPages.IndexOf(p));
    }

    internal void Detach(TabPage page)
    {
        if (compact) ToggleCompact();
        if (floating.TryGetValue(page, out var existing)) { existing.Activate(); return; }
        tabs.SelectedTab = page;
        var view = View(page);
        if (view is not (TextItemView or ImageItemView)) return;
        var child = new Form { Text = page.Text + " — ClipAI", Size = Size, MinimumSize = MinimumSize,
            StartPosition = FormStartPosition.CenterParent, KeyPreview = true, Tag = this };
        var bar = view is TextItemView editor ? editor.ActionBar : ((ImageItemView)view).ActionBar;
        floating.Add(page, child);
        var back = new Button { Text = "別ウィンドウから戻す", Dock = DockStyle.Top, AutoSize = true };
        back.Click += (_, _) => child.Close();
        page.Controls.Add(back);
        child.Controls.Add(view);
        RefreshToolbar();
        child.Controls.Add(bar);
        bar.Dock = DockStyle.Top;
        child.KeyDown += (_, e) =>
        {
            if ((view is TextItemView t && t.HandleShortcut(e.KeyData)) ||
                (view is ImageItemView p && p.ImageKey(e.KeyData))) e.SuppressKeyPress = true;
        };
        child.FormClosing += (_, _) =>
        {
            if (!floating.Remove(page) || page.IsDisposed) return;
            back.Dispose();
            child.Controls.Remove(bar);
            bar.Dock = DockStyle.None;
            page.Controls.Add(view);
            RefreshToolbar();
            ScheduleWorkspaceSave();
        };
        child.Show(this);
        if (tabs.TabCount > 1)
            tabs.SelectedIndex = (tabs.SelectedIndex + 1) % tabs.TabCount;
    }

    internal void ToggleCompact()
    {
        compact = !compact;
        tools.Visible = !compact;
        tabs.Region = compact ? new Region(tabs.DisplayRectangle) : null;
        if (tabs.SelectedTab is { } p && View(p) is TextItemView text) text.SetCompact(compact);
        if (tabs.SelectedTab is { } q && View(q) is ImageItemView image) image.SetCompact(compact);
    }

    private void BatchMenu()
    {
        var pages = tabs.TabPages.Cast<TabPage>().Where(marked.Contains).ToArray();
        if (pages.Length == 0) { status.Text = "Ctrl+クリックでタブを選択してください"; return; }
        QuickDialog.Choose(this, $"選択 {pages.Length} 件", [
            ("本文を結合", () => Combine(pages, false, false)),
            ("まとめてコピー", () => Combine(pages, true, false)),
            ("結合してAI指示を入力", () => Combine(pages, false, true)),
            ("画像を縦に結合", () => JoinImages(pages, true)),
            ("画像を横に結合", () => JoinImages(pages, false)),
            ("抽出済みOCR結果を結合", () => Combine(sources.Where(p => pages.Contains(p.Value)).Select(p => p.Key).ToArray(), false, false)),
            ("選択タブを閉じる", () => CloseMany(p => pages.Contains(p))),
            ("選択を解除", () => { marked.Clear(); tabs.Invalidate(); })
        ]);
    }

    private string? Separator()
    {
        var s = QuickDialog.Input(this, @"区切り文字（\n、\n\n、\n---\n、任意）", @"\n\n");
        return s?.Replace(@"\n", Environment.NewLine).Replace(@"\t", "\t");
    }

    internal void Combine(TabPage[] pages, bool copy, bool ai, string? separator = null)
    {
        if (pages.Length == 0 || pages.Any(p => p.IsDisposed || View(p) is not TextItemView &&
                p.Tag is not WorkspaceItem { ImageId: null }))
        { status.Text = "本文または抽出済みの結果を選択してください"; return; }
        separator ??= Separator();
        if (separator is null) return;
        var chunks = pages.Select(p => View(p) is TextItemView text ? text.Body :
            p.Tag is WorkspaceItem item ? (item.HasResult ? item.Result : item.Source!) : "").ToArray();
        if (chunks.Sum(x => (long)x.Length) + (long)separator.Length * pages.Length > 8_000_000)
        { status.Text = "結合サイズが大きすぎます"; return; }
        var joined = string.Join(separator, chunks);
        bool temporary = pages.Any(Temporary);
        if (copy)
        {
            if (joined.Length == 0) return;
            try { WriteClipboard(() => Clipboard.SetText(joined), temporary); }
            catch (ExternalException) { status.Text = "コピーできません"; }
            return;
        }
        var editor = new TextItemView(joined, editText);
        AttachItem("結合", editor, temporary: temporary);
        ScheduleWorkspaceSave();
        if (ai) editor.FocusPrompt();
    }

    private void PickFormat()
    {
        var actions = new List<(string, Action)>();
        foreach (var format in new[] { DataFormats.UnicodeText, DataFormats.Html, DataFormats.Rtf, DataFormats.FileDrop, DataFormats.Bitmap })
            actions.Add(("取り込み  " + format, () => ImportFormat(format)));
        QuickDialog.Choose(this, "クリップボード形式", actions);
    }

    internal void ImportFormat(string format)
    {
        try
        {
            if (format == DataFormats.Bitmap)
            {
                if (Clipboard.GetImage() is { } bitmap) AddItem("画像", CreateImageView(bitmap));
                else status.Text = "画像がありません";
                return;
            }
            string body = format == DataFormats.FileDrop ? string.Join(Environment.NewLine, Clipboard.GetFileDropList().Cast<string>())
                : Clipboard.GetText(format == DataFormats.Html ? TextDataFormat.Html :
                    format == DataFormats.Rtf ? TextDataFormat.Rtf : TextDataFormat.UnicodeText);
            if (body.Length == 0) { status.Text = "指定形式がありません"; return; }
            var editor = new TextItemView(body, editText);
            AddItem(format, editor);
            if (format == DataFormats.Html || format == DataFormats.Rtf)
                editor.OfferFormat(format);
        }
        catch (Exception ex) when (ex is ExternalException or ArgumentException or IOException)
        { status.Text = "読み込みに失敗しました"; }
    }

    private readonly PreviousClipboard clipboardUndo = new();
    internal void WriteClipboard(Action write, bool temporary)
    {
        clipboardUndo.Write(write, temporary);
    }

    private void RestoreClipboard()
    {
        try { status.Text = clipboardUndo.Restore() ? "直前の内容に戻しました" : "復元できる内容がありません"; }
        catch (ExternalException) { status.Text = "復元できません"; }
    }
}

internal sealed class PreviousClipboard : IDisposable
{
    private string? text;
    private Image? pixels;
    private uint privateSequence;
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();

    internal void Write(Action write, bool temporary)
    {
        string? prior = null;
        Image? image = null;
        try
        {
            if (!temporary && GetClipboardSequenceNumber() != privateSequence)
            {
                if (Clipboard.ContainsText())
                {
                    var value = Clipboard.GetText();
                    if (value.Length is > 0 and <= 500000) prior = value;
                }
                else if (Clipboard.ContainsImage())
                {
                    image = Clipboard.GetImage();
                    if (image is not null && (long)image.Width * image.Height > 4_194_304)
                    { image.Dispose(); image = null; }
                }
            }
        }
        catch (Exception ex) when (ex is ExternalException or ArgumentException or OutOfMemoryException) { }
        try { write(); }
        catch { image?.Dispose(); throw; }
        Dispose();
        privateSequence = temporary ? GetClipboardSequenceNumber() : 0;
        pixels = image;
        text = prior;
    }

    internal bool Restore()
    {
        if (text is not null) Clipboard.SetText(text);
        else if (pixels is not null) Clipboard.SetImage(pixels);
        else return false;
        Dispose();
        return true;
    }

    public void Dispose() { pixels?.Dispose(); pixels = null; text = null; }
}
