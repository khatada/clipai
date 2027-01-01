internal sealed class MenuEntries(ToolStripItemCollection items)
{
    internal void Add(string caption, Action run, string shortcut = "", bool enabled = true, bool check = false)
    {
        var item = new ToolStripMenuItem(caption.Replace("&", "&&").ReplaceLineEndings(" "))
        {
            ShortcutKeyDisplayString = shortcut, Enabled = enabled, Checked = check
        };
        item.Click += (_, _) => run();
        items.Add(item);
    }

    internal MenuEntries Sub(string title)
    {
        var item = new ToolStripMenuItem(title.Replace("&", "&&").ReplaceLineEndings(" "));
        items.Add(item);
        return new MenuEntries(item.DropDownItems);
    }

    internal void Divide()
    {
        if (items.Count > 0) items.Add(new ToolStripSeparator());
    }
}

internal sealed partial class PreviewForm
{
    private void InstallMenus()
    {
        var strip = new MenuStrip { Dock = DockStyle.Top, AccessibleName = "メインメニュー" };
        MainMenuStrip = strip;
        Controls.Add(strip);
        void Group(string title, Action<MenuEntries> populate)
        {
            var group = new ToolStripMenuItem(title);
            strip.Items.Add(group);
            group.DropDownItems.Add("…");
            group.DropDownClosed += (_, _) =>
            {
                // Release captured tab data and prompts after the click has been dispatched.
                if (!IsHandleCreated || Disposing) return;
                BeginInvoke((Action)(() =>
                {
                    if (group.IsDisposed || group.DropDown.Visible) return;
                    while (group.DropDownItems.Count > 0) group.DropDownItems[0].Dispose();
                    group.DropDownItems.Add("…");
                }));
            };
            group.DropDownOpening += (_, _) =>
            {
                var items = group.DropDownItems;
                while (items.Count > 0) items[0].Dispose();
                populate(new MenuEntries(items));
                if (items.Count == 0) items.Add("現在のタブでは利用できません").Enabled = false;
            };
        }
        TextItemView? Editor() => tabs.SelectedTab?.Controls.OfType<TextItemView>().FirstOrDefault();
        ImageItemView? Picture() => tabs.SelectedTab?.Controls.OfType<ImageItemView>().FirstOrDefault();

        Group("ファイル(&F)", m =>
        {
            var hasContent = Editor() is not null || Picture() is not null;
            m.Add("新規タブ", NewDraft, "Ctrl+N");
            m.Add("新規画像メモ", () => NewMixedNote(false));
            m.Add("新規一時画像メモ", () => NewMixedNote(true));
            m.Add("開く…", OpenFiles, "Ctrl+O");
            var recent = m.Sub("最近使ったファイル");
            var files = RecentFiles();
            if (files.Length == 0)
                recent.Add("履歴はありません", () => { }, enabled: false);
            else
                foreach (var path in files)
                    recent.Add(Path.GetFileName(path), () => OpenRecent(path));
            m.Add("上書き保存", SaveTab, "Ctrl+S", hasContent);
            if (tabs.SelectedTab is { } page && View(page) is MixedNote)
                m.Add("画像メモをRTFに書き出す…", SaveTabAs, "Ctrl+Shift+S");
            else
                m.Add("名前を付けて保存…", SaveTabAs, "Ctrl+Shift+S", hasContent);
            var encoding = m.Sub("文字コード");
            encoding.Add("UTF-8", () => SetFileEncoding("utf-8"), enabled: Editor() is not null, check: FileEncodingIs("utf-8"));
            encoding.Add("UTF-8 (BOM付き)", () => SetFileEncoding("utf-8-bom"), enabled: Editor() is not null, check: FileEncodingIs("utf-8-bom"));
            encoding.Add("UTF-16 LE (BOM付き)", () => SetFileEncoding("utf-16le"), enabled: Editor() is not null, check: FileEncodingIs("utf-16le"));
            encoding.Add("Shift_JIS", () => SetFileEncoding("shift_jis"), enabled: Editor() is not null, check: FileEncodingIs("shift_jis"));
            var newline = m.Sub("改行コード");
            newline.Add("CRLF (Windows)", () => SetFileNewLine("CRLF"), enabled: Editor() is not null, check: FileNewLineIs("CRLF"));
            newline.Add("LF", () => SetFileNewLine("LF"), enabled: Editor() is not null, check: FileNewLineIs("LF"));
            m.Add("保存済みファイルと比較", CompareWithSavedFile, enabled: HasBoundTextFile);
            m.Add("前回保存前の内容を復元", RestorePreviousSave, enabled: CanRestorePreviousSave);
            m.Add("一時タブ", () => WorkspaceKey(Keys.Control | Keys.Shift | Keys.N), "Ctrl+Shift+N");
            m.Divide();
            m.Add("クリップボードから取り込み", AddClipboardItem, "Ctrl+Shift+V");
            m.Add("一時タブに取り込み", () => ImportClipboard(true), "Ctrl+Alt+V");
            var formats = m.Sub("形式を指定して取り込み");
            formats.Add("テキスト", () => ImportFormat(DataFormats.UnicodeText));
            formats.Add("HTML", () => ImportFormat(DataFormats.Html));
            formats.Add("RTF", () => ImportFormat(DataFormats.Rtf));
            formats.Add("画像", () => ImportFormat(DataFormats.Bitmap));
            formats.Add("ファイル一覧", () => ImportFormat(DataFormats.FileDrop));
            if (Editor() is { } editor)
                m.Add("クリップボードを追記…", () => { if (Separator() is { } s) editor.Append(s); }, enabled: editor.CanEditBody);
            m.Divide();
            m.Add("タブを閉じる", () => CloseTab(tabs.SelectedIndex), "Ctrl+W",
                tabs.SelectedTab is { } p && !pinned.Contains(p) && !floating.ContainsKey(p));
            m.Add("終了", Close);
        });

        Group("編集(&E)", m =>
        {
            Editor()?.EditMenu(m);
            if (tabs.SelectedTab is { } active && View(active) is MixedNote note)
            {
                m.Add("元に戻す", note.Undo, "Ctrl+Z", note.CanUndo);
                m.Add("やり直す", note.Redo, "Ctrl+Y", note.CanRedo);
                m.Divide();
                m.Add("切り取り", note.Cut, "Ctrl+X", !note.ReadOnly && note.SelectionLength > 0);
                m.Add("選択範囲をコピー", note.Copy, "Ctrl+C", note.SelectionLength > 0);
                m.Add("貼り付け", note.PasteContent, "Ctrl+V", !note.ReadOnly);
                m.Add("すべて選択", () => { note.Focus(); note.SelectAll(); }, "Ctrl+A", note.TextLength > 0);
                m.Add("検索…", note.ShowFind, "Ctrl+F");
                m.Add("次を検索", note.FindAgain, "F3", note.CanFindAgain);
                m.Add("前を検索", note.FindPrevious, "Shift+F3", note.CanFindAgain);
            }
            if (Picture() is { } picture) m.Add("画像をコピー", () => picture.CopyImage(), "Ctrl+C");
            m.Add("コピーして戻る", CopyAndReturn, "Ctrl+Shift+Enter", Editor() is not null || Picture() is not null);
            m.Add("クリップボードを元に戻す", RestoreClipboard);
        });
        Group("表示(&V)", m =>
        {
            if (Editor() is { } editor) m.Add("Markdownプレビュー", editor.ShowMarkdown);
            m.Add("集中表示", ToggleCompact, "F11");
            m.Add("クイック操作切替", ToggleQuick, "Ctrl+Shift+Q");
            m.Add("本文の表示設定…", ShowSettings);
        });
        Group("変換(&C)", m => Editor()?.ConversionMenu(m));
        Group("AI(&A)", m =>
        {
            Editor()?.AiMenu(m);
            Picture()?.OcrMenu(m);
            m.Divide();
            m.Add("直近のエラー…", () => AiTrace.ShowError(this));
            m.Add("AI通信ログ…", () => AiTrace.ShowLog(this));
        });
        Group("差分・履歴(&D)", m => Editor()?.HistoryMenu(m));
        Group("画像(&I)", m => Picture()?.ImageMenu(m));
        Group("タブ(&T)", m =>
        {
            m.Add("タブ検索…", SearchTabs, "Ctrl+P");
            if (tabs.SelectedTab is { } page)
            {
                m.Add("名前を変更…", RenameTab, "F2");
                m.Add("複製", DuplicateTab, "Ctrl+Alt+T", !floating.ContainsKey(page));
                m.Add("固定", () => { if (!pinned.Remove(page)) pinned.Add(page); tabs.Invalidate(); }, check: pinned.Contains(page));
                m.Add("別ウィンドウへ", () => Detach(page));
                m.Add("複数選択", () => ToggleMark(page), check: marked.Contains(page));
                m.Add("選択タブの操作…", BatchMenu, enabled: marked.Count > 0);
            }
            m.Divide();
            m.Add("閉じたタブを復元", Reopen, "Ctrl+Shift+T", closed.Count > 0);
            m.Add("閉じたタブの履歴を消去", () => ClearClosed(true), enabled: closed.Count > 0);
        });
        strip.Items.Add("設定(&S)…", null, (_, _) => ShowSettings());
    }
}

internal sealed partial class TextItemView
{
    internal bool CanEditBody => !Processing && difference is null && suggestion is null;

    internal void EditMenu(MenuEntries m)
    {
        m.Add("元に戻す", undo.PerformClick, "Ctrl+Z", undo.Enabled);
        m.Add("やり直す", redo.PerformClick, "Ctrl+Y", redo.Enabled);
        m.Divide();
        m.Add("本文全体をコピー", () => CopyResult(), enabled: !Processing);
        m.Add("選択範囲をコピー", () => CopyResult(1), "Ctrl+C", CanEditBody && result.SelectionLength > 0);
        m.Add("取り込んだ原文をコピー", () => CopyResult(3), enabled: !Processing);
        m.Add("MarkdownをHTMLでコピー", () => CopyResult(4), enabled: !Processing);
        m.Divide();
        m.Add("すべて選択", () => { result.Focus(); result.SelectAll(); }, "Ctrl+A", CanEditBody);
        m.Add("検索…", () => InlineSearch(false), "Ctrl+F", CanEditBody);
        m.Add("置換…", () => InlineSearch(true), "Ctrl+H", CanEditBody);
        m.Divide();
    }

    internal void AiMenu(MenuEntries m)
    {
        if (Processing) { m.Add("処理を中止", cancel.PerformClick); return; }
        if (!CanEditBody) return;
        m.Add("指示を入力", FocusPrompt);
        m.Add("指示を送信して編集", edit.PerformClick, "Ctrl+Enter");
        m.Add("誤字・脱字を修正（AI送信）", proofread.PerformClick, "Ctrl+Shift+P");
        m.Add("Markdown化（AI送信）", () => _ = RunEditAsync(MarkdownInstruction));
        MoreCommands(m);
        if (presets.Length > 0)
        {
            var saved = m.Sub("定型指示を送信");
            foreach (var preset in presets) saved.Add(preset.Label,
                () => _ = RunEditAsync(preset.Prompt, completion: preset.Completion));
        }
        if (prompts.Count > 0)
        {
            var recent = m.Sub("指示履歴から入力");
            foreach (var prompt in prompts)
                recent.Add(prompt, () => { instruction.Text = prompt; instruction.Focus(); });
            recent.Divide();
            recent.Add("履歴を消去", () => { prompts.Clear(); promptIndex = -1; draft = ""; });
        }
    }
}

internal sealed partial class ImageItemView
{
    internal void OcrMenu(MenuEntries m)
    {
        foreach (var button in ActionBar.Controls.OfType<Button>().Where(b => b.Visible && b.AccessibleName is "AIで文字抽出" or "処理を中止"))
            m.Add(button.AccessibleName!, button.PerformClick, enabled: button.Enabled);
        m.Add("OCR 使用量", () => feedback.Text = usage.Summary);
    }

    internal void ImageMenu(MenuEntries m)
    {
        m.Add("画像編集を取り消す", () => Replay(cursor - 1), "Ctrl+Z", !Processing && cursor > 0);
        m.Add("画像編集をやり直す", () => Replay(cursor + 1), "Ctrl+Y", !Processing && cursor < strokes.Count);
        m.Divide();
        foreach (var kind in Actions)
            m.Add(kind, () => Annotate(kind), enabled: !Processing && !preview.RegionPixels.IsEmpty && !preview.InvalidSelection);
        m.Divide();
        m.Add("幅・容量・PNG / JPEG 保存…", Export);
    }
}
