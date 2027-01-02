using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace ClipAi.GuiChecks;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "-p")
        {
            ClaudeFixture(args);
            return;
        }
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        if (args is ["--run-shortcut-instance", var workspaceDirectory, var instance])
        {
            global::Program.Run([ClipboardActivation.ImportArgument], instance, workspaceDirectory);
            return;
        }

        if (args is ["--seed-recovery", var seedDirectory])
        {
            SeedRecovery(seedDirectory);
            return;
        }

        if (args is ["--check-recovery", var restoreDirectory])
        {
            CheckRestoredWorkspace(restoreDirectory);
            return;
        }

        if (args is ["--capture-diff", var screenshotPath])
        {
            CaptureDiffScreenshot(screenshotPath);
            return;
        }

        CheckTrace();
        CheckExport();
        CheckFileLifecycle();
        CheckUtf16FileLifecycle();
        CheckClaudeCode();
        CheckGemini(false);
        CheckGemini(true);
        CheckLegacyBusinessModeMigration();
        Clipboard.SetText("元の文章");
        var requests = new List<string>();
        var delayedText = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken pendingTextToken = default;
        var failedText = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var imageRequests = new ImageOcrResponseHandler();
        using var imageClient = new HttpClient(imageRequests);
        using var window = new PreviewForm((text, instruction, token) =>
        {
            if (instruction == "中止テスト")
            {
                pendingTextToken = token;
                return delayedText.Task;
            }
            if (instruction == "失敗テスト")
                return failedText.Task;
            if (instruction == "短くする = テスト")
            {
                Equal("手入力", text, "Saved instruction sends only the selection");
                return Task.FromResult("文");
            }
            if (requests.Count == 1)
                Equal("短く\r\n意味は保つ", instruction.ReplaceLineEndings("\r\n"), "Prompt preserves multiple lines");
            requests.Add(text);
            return Task.FromResult(requests.Count switch
            {
                1 => "AIで編集した文章",
                2 => "文",
                _ => "# 見出し\n\n**太字**\n\n- 項目\n\n| 列 | 値 |\n| --- | --- |\n| 形式 | Markdown |\n\n[参考](https://example.com)\n\n~~~text\nコード\n~~~"
            });
        }, readImageText: (png, settings, token) => ScreenshotOcr.ReadAsync(png, settings, token, imageClient));
        window.FileDecision = _ => DialogResult.No;
        window.Show();
        Application.DoEvents();

        var tabs = Find<TabControl>(window);
        Equal(1, tabs.TabCount, "Initial text tab");
        var firstTextTab = tabs.SelectedTab!;
        var editor = Find<TextBox>(firstTextTab, box => box.AccessibleName == "本文");
        void CheckEditorEdges()
        {
            var origin = firstTextTab.PointToClient(editor.Parent!.PointToScreen(editor.Location));
            var gutter = Find<Panel>(firstTextTab, panel => panel.AccessibleName == "行番号");
            Equal(new Point(gutter.Width, 0), origin, "Body starts at the tab client origin");
            Equal(firstTextTab.ClientSize.Width, origin.X + editor.Width, "Body spans full tab width");
        }
        CheckEditorEdges();
        var initialSize = window.Size;
        window.Width = window.MinimumSize.Width;
        Application.DoEvents();
        CheckEditorEdges();
        window.Size = initialSize;
        Application.DoEvents();
        CheckEditorEdges();
        void CheckIcons()
        {
            var toolbar = FindAction(firstTextTab, "結果をコピー").Parent!;
            Equal(255, (int)toolbar.BackColor.A, "Action area stays opaque");
            Equal(255, (int)toolbar.Parent!.BackColor.A, "Toolbar stays opaque");
            foreach (var icon in Descendants(toolbar.Parent).OfType<IconButton>().Where(icon => icon.Visible))
            {
                using var bitmap = new Bitmap(icon.Width, icon.Height);
                icon.DrawToBitmap(bitmap, icon.ClientRectangle);
                bool Ink(int y) => Enumerable.Range(1, bitmap.Width - 2)
                    .Any(x => bitmap.GetPixel(x, y) != bitmap.GetPixel(0, 0));
                Equal(false, Ink(0) || Ink(bitmap.Height - 1), $"Glyph clears top and bottom: {icon.AccessibleName}");
                Equal(true, Enumerable.Range(1, bitmap.Height - 2).Any(Ink), $"Visible glyph: {icon.AccessibleName}");
            }
        }
        CheckIcons();
        var lightBackground = editor.BackColor;
        CheckToolbarPosition(FindAction(firstTextTab, "結果をコピー"), tabs);
        Equal(true, FindAction(firstTextTab, "AI編集").PointToScreen(Point.Empty).Y > editor.PointToScreen(Point.Empty).Y,
            "Run button is below the editor");
        EditSettings(window, dialog =>
        {
            Find<CheckBox>(dialog, box => box.Text == "ダークモード").Checked = true;
            Find<ComboBox>(dialog, box => box.AccessibleName == "カラースキーム").SelectedItem = "Monokai";
            var transparency = Find<CheckBox>(dialog, box => box.Text == "背景透過");
            if (transparency.Enabled)
                transparency.Checked = true;
        }, accept: true);
        Equal(Color.FromArgb(39, 40, 34), editor.BackColor, "Monokai body");
        Equal(TabDrawMode.OwnerDrawFixed, tabs.DrawMode, "Dark tab headers");
        Equal(true, editor.BackColor.GetBrightness() < lightBackground.GetBrightness(), "Dark editor background");
        CheckIcons();
        Equal(1.0, window.Opacity, "Foreground controls remain opaque");

        EditSettings(window, dialog => Find<CheckBox>(dialog, box => box.Text == "ダークモード").Checked = false,
            accept: false);
        Equal(true, window.DarkMode, "Cancel keeps the applied appearance");
        EditSettings(window, dialog =>
        {
            Find<CheckBox>(dialog, box => box.Text == "ダークモード").Checked = false;
            Find<CheckBox>(dialog, box => box.Text == "背景透過").Checked = false;
        }, accept: true);
        Equal(lightBackground, editor.BackColor, "Light palette restored");
        Console.WriteLine("PASS: settings dialog applies appearance and respects cancel");
        var copyPosition = FindAction(firstTextTab, "結果をコピー").PointToScreen(Point.Empty);
        CheckImageRoundTrip(window, tabs);
        Equal(copyPosition, FindAction(window, "画像をコピー").PointToScreen(Point.Empty), "Copy stays in place");
        Console.WriteLine("PASS: image import, preview and clipboard round trip");

        tabs.SelectedTab = firstTextTab;
        Equal(0, CountVisibleActions(window, "画像をコピー"), "Image actions are hidden on the text tab");
        var result = Find<TextBox>(firstTextTab, box => box.AccessibleName == "本文");
        PasteResult(result, "手入力1");
        Equal(true, FindAction(firstTextTab, "元に戻す").Enabled, "First manual edit entered history");
        PasteResult(result, "手入力2");
        CheckDiff(window, firstTextTab);
        Console.WriteLine("PASS: inline diff shows removed and added text");

        Click(firstTextTab, "元に戻す");
        Equal("手入力1", result.Text, "Undo manual input");
        Click(firstTextTab, "やり直す");
        Equal("手入力2", result.Text, "Redo manual input");
        Click(firstTextTab, "誤字・脱字を修正");
        Equal(1, requests.Count, "One AI request");
        Equal("手入力2", requests[0], "AI edits the current draft");
        Equal("AIで編集した文章", result.Text, "AI suggestion is shown inline");
        Equal("手入力2", Find<TextItemView>(firstTextTab).ExportText, "Unaccepted suggestion is excluded from persistence");
        Equal(true, Find<TextItemView>(firstTextTab).HandleShortcut(Keys.Enter), "Enter accepts the AI suggestion");
        Click(firstTextTab, "元に戻す");
        Equal("手入力2", result.Text, "One undo for an AI response");
        Click(firstTextTab, "やり直す");
        Equal("AIで編集した文章", result.Text, "Redo AI response");

        var prompt = Find<TextBox>(firstTextTab, box => box.AccessibleName == "AIへの指示");
        var compact = prompt.Height;
        prompt.Text = "1\r\n2\r\n3\r\n4\r\n5";
        Application.DoEvents();
        var expanded = prompt.Height;
        Equal(true, expanded > compact, "Prompt grows");
        prompt.AppendText("\r\n6");
        Equal(expanded, prompt.Height, "Prompt capped at five lines");
        prompt.Text = "短く\r\n意味は保つ";
        Application.DoEvents();
        Equal(true, prompt.Height < expanded, "Prompt shrinks");
        var scope = Find<Label>(firstTextTab, label => label.AccessibleName == "AI送信対象");
        result.Select(0, 0);
        Equal("AI送信対象  全文", scope.Text, "Scope before selecting");
        result.Select(result.Text.IndexOf("文章", StringComparison.Ordinal), "文章".Length);
        Equal("AI送信対象  選択範囲", scope.Text, "Scope before sending");
        Click(firstTextTab, "AI編集");
        Equal(2, requests.Count, "One follow-up AI request");
        Equal("文章", requests[1], "Only the selected part of the current result was sent");
        Equal("AIで編集した文", result.Text, "Follow-up preserved the rest of the result");
        Equal("文", result.SelectedText, "The revised span stays selected for a follow-up edit");
        Equal("AIで編集した".Length, result.SelectionStart, "Selection starts at the original edit boundary");
        Click(firstTextTab, "AI候補を採用");
        Click(firstTextTab, "元に戻す");
        Equal("AIで編集した文章", result.Text, "One undo restores the earlier AI result");
        Click(firstTextTab, "やり直す");
        Equal("AIで編集した文", result.Text, "Redo restores the follow-up result");
        Click(firstTextTab, "元に戻す");
        Console.WriteLine("PASS: selected result is refined without changing the original");

        Click(firstTextTab, "Markdown化");
        Equal("AIで編集した文章", requests[2], "Markdown conversion uses the current draft");
        Equal(true, result.Text.StartsWith("# 見出し", StringComparison.Ordinal), "Markdown suggestion is shown inline");
        Click(firstTextTab, "AI候補を採用");
        CheckMarkdownPreview(window, firstTextTab);
        Click(firstTextTab, "元に戻す");
        Equal("AIで編集した文章", result.Text, "Undo Markdown conversion");
        Console.WriteLine("PASS: AI Markdown conversion and local formatted preview");

        Clipboard.SetText("別のテキスト");
        Click(window, "クリップボードから追加");
        var secondTextTab = tabs.SelectedTab!;
        Equal(false, FindAction(secondTextTab, "元に戻す").Enabled, "Independent tab history");
        tabs.SelectedTab = firstTextTab;
        Click(firstTextTab, "元に戻す");
        Equal("手入力2", result.Text, "Original tab retains its history");
        Console.WriteLine("PASS: manual and AI undo/redo; independent tab histories");
        Find<TextBox>(firstTextTab, box => box.AccessibleName == "AIへの指示").Text = "中止テスト";
        Click(firstTextTab, "AI編集");
        Click(firstTextTab, "処理を中止");
        Equal(true, pendingTextToken.IsCancellationRequested, "Text cancellation reaches the LLM client");
        delayedText.SetResult("遅れて届いた結果");
        WaitForUi(() => FindAction(firstTextTab, "AI編集").Enabled);
        Equal("手入力2", result.Text, "Canceled text request preserves the result");
        Find<TextBox>(firstTextTab, box => box.AccessibleName == "AIへの指示").Text = "失敗テスト";
        Click(firstTextTab, "AI編集");
        tabs.SelectedTab = secondTextTab;
        var otherEditor = Find<TextBox>(secondTextTab, box => box.AccessibleName == "本文");
        otherEditor.Focus();
        otherEditor.Select(1, 2);
        const string error = "LLM API が HTTP 503 を返しました。";
        failedText.SetException(new InvalidOperationException(error));
        WaitForUi(() => Descendants(firstTextTab).OfType<Label>()
            .Any(label => label.Text.Contains(error, StringComparison.Ordinal)));
        Equal(secondTextTab, tabs.SelectedTab, "Failed edit keeps the active tab");
        Equal(true, otherEditor.Focused, "Failed edit preserves focus in the other editor");
        Equal(2, otherEditor.SelectionLength, "Failed edit preserves selection in the other editor");
        Equal("手入力2", result.Text, "Failed edit preserves its source draft");
        tabs.SelectedTab = firstTextTab;
        Equal(true, FindAction(firstTextTab, "AI編集").Enabled, "The failed edit can be retried");
        Equal(true, Descendants(firstTextTab).OfType<Label>()
            .Any(label => label.Visible && label.Text.Contains(error, StringComparison.Ordinal)),
            "The originating tab shows an actionable error");
        Console.WriteLine("PASS: AI edit failure remains in its tab without interrupting another editor");
        var savedAction = FindAction(firstTextTab, "定型指示で編集");
        Equal(false, savedAction.Visible, "No action before a saved instruction is configured");
        EditSettings(window, dialog =>
            Find<TextBox>(dialog, box => box.AccessibleName == "定型指示").Text = "短くする = テスト", accept: true);
        result.Select(0, "手入力".Length);
        Click(firstTextTab, "定型指示で編集");
        Equal("文2", result.Text, "Saved instruction suggestion preserves surrounding draft");
        Equal(true, Find<TextItemView>(firstTextTab).HandleShortcut(Keys.Escape), "Escape rejects the AI suggestion");
        Equal("手入力2", result.Text, "Rejected suggestion leaves the draft unchanged");
        EditSettings(window, dialog =>
            Find<TextBox>(dialog, box => box.AccessibleName == "定型指示").Clear(), accept: true);
        Equal(false, savedAction.Visible, "Clearing the instruction hides the action");
        var historyEditor = Find<TextItemView>(firstTextTab);
        Equal(true, historyEditor.HandleShortcut(Keys.Control | Keys.Shift | Keys.H), "Open history by keyboard");
        var pane = Find<Panel>(firstTextTab, panel => panel.AccessibleName == "AI編集履歴");
        Equal(4, pane.Controls.OfType<Button>().Count(), "Three accepted AI versions plus the imported original; rejected suggestion is absent");
        var secondRevision = Find<Button>(pane, b => b.AccessibleName == "AI編集 2を復元");
        Equal(true, pane.ContainsFocus, "Focus moves into history");
        Find<Button>(pane, b => b.AccessibleName == "AI編集 3を復元").Focus();
        Equal(true, historyEditor.HandleShortcut(Keys.Down), "Move to older entry");
        Equal(true, secondRevision.Focused, "Visual order matches navigation");
        Equal(true, historyEditor.HandleShortcut(Keys.Up), "Move to newer entry");
        Equal(true, Find<Button>(pane, b => b.AccessibleName == "AI編集 3を復元").Focused, "Newer entry focused");
        historyEditor.HandleShortcut(Keys.Down);
        historyEditor.HandleShortcut(Keys.Enter);
        Equal(true, result.Focused, "Restore returns to body");
        Equal("AIで編集した文", result.Text, "A previous AI version is restored in the editor");
        Click(firstTextTab, "元に戻す");
        Equal("手入力2", result.Text, "Restoring a version preserves the current draft in undo history");
        Click(firstTextTab, "AI編集のバージョン");
        Find<Button>(firstTextTab, b => b.AccessibleName == "取り込んだ原文を復元").PerformClick();
        Equal("元の文章", result.Text, "Imported original can be restored");
        historyEditor.HandleShortcut(Keys.Control | Keys.Shift | Keys.H);
        Equal(true, historyEditor.HandleShortcut(Keys.Escape), "Dismiss history");
        Equal(true, result.Focused, "Dismiss returns to body");
        Equal("元の文章", result.Text, "Dismiss keeps content");
        var headers = (EditorTabs)tabs;
        var close = headers.CloseBounds(headers.TabPages.IndexOf(secondTextTab));
        SendMessage(headers.Handle, 0x0201, IntPtr.Zero, (IntPtr)(close.Left + 2 | ((close.Top + 2) << 16)));
        Equal(false, headers.TabPages.Contains(secondTextTab), "Clicking the tab header close icon closes that tab");
        Equal(firstTextTab, tabs.SelectedTab, "Closing an inactive tab keeps the current editor active");
        Console.WriteLine("PASS: one editor, multiline prompts, AI version restoration and tab header close");
        CheckConfiguredOcr(window, tabs, imageRequests);
        Console.WriteLine("PASS: screenshot OCR consent, configured LLM request, editable text tab");
        window.Close();
        CheckMixedNote();
        MeasureMixedNoteCapture();
        CheckInlineDiff();
        CheckPrioritySuggestionFlow();
        CheckBatchEditing();
        CheckDirectActions();
        CheckWorkspaceCommands();
        Console.WriteLine("PASS: tab order and recovery, editor commands, prompt history and selective rollback");
        CheckClipboardTextFallback();
        Console.WriteLine("PASS: unreadable PNG does not block clipboard text import");
        CheckLlmRouting();
        Console.WriteLine("PASS: configured endpoint and OpenRouter patch tool round trip");
        CheckShortcutActivation();
        Console.WriteLine("PASS: shortcut installation, cold import and running-instance image import");
        CheckBackgroundWorkspaceSave();
        Console.WriteLine("PASS: large image auto-save keeps the UI usable and flushes later edits");
        CheckTransientWorkspaceSaveFailure();
        Console.WriteLine("PASS: autosave recovers a failed write without further input");
        CheckCloseAfterWorkspaceSaveFailure();
        Console.WriteLine("PASS: refusing to close after a save failure preserves the draft");
        CheckUnopenedImageSurvivesAutosave();
        Console.WriteLine("PASS: saving a text edit preserves an unopened image tab");
        CheckSavedImageLoadRetry();
        Console.WriteLine("PASS: retrying a failed image restore keeps the tab and original pixels");
        CheckRecoveryAfterKill();
        Console.WriteLine("PASS: text, draft, image and active tab restored after forced process termination");
    }

    private static void EditSettings(PreviewForm window, Action<SettingsDialog> edit, bool accept)
    {
        var verified = false;
        Exception? failure = null;
        window.BeginInvoke((Action)(() =>
        {
            var dialog = Application.OpenForms.OfType<SettingsDialog>().SingleOrDefault();
            try
            {
                if (dialog is null)
                    throw new InvalidOperationException("The settings window did not open.");
                edit(dialog);
                var action = accept ? dialog.AcceptButton : dialog.CancelButton;
                Equal(true, action is Krypton.Toolkit.KryptonButton, "Krypton settings action");
                action!.PerformClick();
                verified = true;
            }
            catch (Exception ex)
            {
                failure = ex;
                dialog?.Close();
            }
        }));
        Click(window, "設定");
        if (failure is not null)
            throw new InvalidOperationException("Settings dialog check failed.", failure);
        Equal(true, verified, "Settings dialog was exercised");
    }

    private static void CheckMarkdownPreview(PreviewForm window, TabPage tab)
    {
        Click(tab, "Markdownプレビュー");
        var editor = Find<TextBox>(tab, box => box.AccessibleName == "本文");
        var formatted = Find<RichTextBox>(tab);
        Equal(true, editor.Visible && !editor.ReadOnly && formatted.PointToScreen(Point.Empty).X >=
            editor.PointToScreen(new Point(editor.Width, 0)).X, "Preview to right of editable source");
        Equal(BorderStyle.None, formatted.BorderStyle, "No white border around preview");
        Equal(true, formatted.ReadOnly, "Markdown preview is read-only");
        Equal(false, formatted.DetectUrls, "Preview cannot activate links");
        var heading = formatted.Text.IndexOf("見出し", StringComparison.Ordinal);
        var bold = formatted.Text.IndexOf("太字", StringComparison.Ordinal);
        Equal(0, heading, "Heading markup is formatted");
        Equal(true, bold >= 0 &&
            formatted.Text.Contains("• 項目", StringComparison.Ordinal) &&
            formatted.Text.Contains("形式  │  Markdown", StringComparison.Ordinal) &&
            formatted.Text.Contains("コード", StringComparison.Ordinal) &&
            formatted.Text.Contains("参考", StringComparison.Ordinal) &&
            !formatted.Text.Contains("https://example.com", StringComparison.Ordinal),
            "Preview renders supported Markdown content");
        formatted.Select(heading, 1);
        Equal(true, formatted.SelectionFont?.Bold == true &&
            formatted.SelectionFont.Size > formatted.Font.Size, "Heading font is larger and bold");
        formatted.Select(bold, 1);
        Equal(true, formatted.SelectionFont?.Bold == true, "Strong emphasis is rendered");

        var originalSize = window.Size;
        editor.Select(2, 3);
        window.Width = window.MinimumSize.Width;
        Application.DoEvents();
        var side = formatted.Parent!;
        Equal(TextItemView.ReviewPaneWidth(side.Parent!.ClientSize.Width, window.DeviceDpi), side.Width,
            "Narrow Markdown uses adaptive width");
        Equal(true, editor.Width * 96 / window.DeviceDpi >= 260, "Narrow Markdown keeps source readable");
        Equal(true, side.Width <= side.Parent.ClientSize.Width * 42 / 100, "Narrow pane yields space to source");
        Equal(3, editor.SelectionLength, "Resize preserves source selection");
        var logical = TextItemView.ReviewPaneWidth(550, 96);
        var scaled = TextItemView.ReviewPaneWidth(825, 144);
        Equal(true, Math.Abs(scaled - logical * 1.5) <= 1, "Adaptive width scales at 150 percent DPI");
        window.Size = originalSize;
        Application.DoEvents();

        Equal(true, Find<TextItemView>(tab).HandleShortcut(Keys.Escape), "Esc closes Markdown");
        Equal(true, formatted.IsDisposed && editor.Visible, "Release preview");
    }

    private static void CheckExport()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var ini = Path.Combine(dir.FullName, "settings.ini");
            new AppSettings(DarkMode: true) { Scheme = "Monokai" }.Save(ini);
            Equal("Monokai", AppSettings.Load(ini)!.Scheme, "Restore palette from INI");
            var path = Path.Combine(dir.FullName, "draft.md");
            File.WriteAllText(path, "previous");
            PreviewForm.ExportFile(path, "# 日本語\r\n😀", null);
            Equal("# 日本語\r\n😀", File.ReadAllText(path), "Save Markdown without formatting marks added");
            try
            {
                PreviewForm.ExportFile(path, "\ud800", null);
                throw new Exception("Invalid UTF-16 should not overwrite an existing file");
            }
            catch (System.Text.EncoderFallbackException) { }
            Equal("# 日本語\r\n😀", File.ReadAllText(path), "Failed export preserves previous file");
            using var image = new Bitmap(17, 13);
            image.SetPixel(3, 4, Color.DarkOrange);
            path = Path.Combine(dir.FullName, "image.png");
            PreviewForm.ExportFile(path, null, image);
            using var check = new Bitmap(path);
            Equal(image.Size, check.Size, "Save original resolution");
            Equal(Color.DarkOrange.ToArgb(), check.GetPixel(3, 4).ToArgb(), "Save pixels");
        }
        finally { dir.Delete(true); }
    }

    private static void CheckFileLifecycle()
    {
            var dir = Directory.CreateTempSubdirectory();
            try
            {
            var path = Path.Combine(dir.FullName, "memo.md");
            File.WriteAllText(path, "alpha\nbeta\n", new System.Text.UTF8Encoding(false));
            using var window = new PreviewForm(workspaceDirectory: dir.FullName);
            window.Show();
            Application.DoEvents();
    
            var imported = window.ImportFileAsync(path, associate: true);
            WaitForUi(() => imported.IsCompleted);
            imported.GetAwaiter().GetResult();
            Application.DoEvents();
            Equal(path, window.CurrentFilePath, "Open associates the source file");
            Equal(false, window.IsCurrentFileDirty, "Opened file starts clean");
            var tabs = Find<TabControl>(window);
            var body = Find<TextBox>(tabs.SelectedTab!, box => box.AccessibleName == "本文");
            Equal("alpha\nbeta\n", body.Text.ReplaceLineEndings("\n"), "Open UTF-8 LF text");

            var associatedPage = tabs.SelectedTab!;
            body.Text = "unsaved in existing tab";
            var associatedCount = tabs.TabCount;
            imported = window.ImportFileAsync(path, associate: true);
            WaitForUi(() => imported.IsCompleted);
            imported.GetAwaiter().GetResult();
            Equal(associatedCount, tabs.TabCount, "Opening an associated path does not duplicate its tab");
            Equal(associatedPage, tabs.SelectedTab, "Opening an associated path focuses its existing tab");
            Equal("unsaved in existing tab", body.Text, "Opening an associated path preserves unsaved edits");

            imported = window.ImportFileAsync(path);
            WaitForUi(() => imported.IsCompleted);
            imported.GetAwaiter().GetResult();
            Equal(associatedCount + 1, tabs.TabCount, "Opening a work copy still creates a separate tab");
            Equal(null, window.CurrentFilePath, "Work copy is not associated with the source file");
            window.FileDecision = _ => DialogResult.No;
            window.CloseTab(tabs.SelectedIndex);
            window.FileDecision = null;
            Equal(associatedPage, tabs.SelectedTab, "Closing the work copy returns to the associated file");

            body.Text = "updated\nline\n";
            Application.DoEvents();
            Equal(true, window.IsCurrentFileDirty, "Typing marks the tab dirty");
            window.SaveTab();
            var bytes = File.ReadAllBytes(path);
            Equal(false, bytes.Take(3).SequenceEqual(new byte[] { 0xef, 0xbb, 0xbf }), "UTF-8 remains without BOM");
            Equal("updated\nline\n", File.ReadAllText(path).ReplaceLineEndings("\n"), "Ctrl+S overwrites the associated file");
            Equal(false, window.IsCurrentFileDirty, "Successful save clears dirty state");
    
            body.Text = "newer\n";
            window.SaveTab();
            window.RestorePreviousSave();
            Equal("updated\nline\n", body.Text.ReplaceLineEndings("\n"), "Restore previous save");
            Equal(true, window.IsCurrentFileDirty, "Restored history remains unsaved");
    
            File.WriteAllText(path, "external\n", new System.Text.UTF8Encoding(false));
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));
            window.FileDecision = _ => DialogResult.No;
            window.SaveTab();
            Equal("external\n", body.Text.ReplaceLineEndings("\n"), "External change can be reloaded instead of overwritten");
            Equal(false, window.IsCurrentFileDirty, "External reload is clean");
    
            body.Text = "editor wins\n";
            File.WriteAllText(path, "external again\n", new System.Text.UTF8Encoding(false));
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(4));
            window.FileDecision = _ => DialogResult.Yes;
            window.SaveTab();
            Equal("editor wins\n", File.ReadAllText(path).ReplaceLineEndings("\n"), "External change can be explicitly overwritten");
    
            window.SetFileEncoding("shift_jis");
            window.SetFileNewLine("CRLF");
            var sjis = Path.Combine(dir.FullName, "sjis.txt");
            Equal(true, window.SaveTabTo(sjis), "Save As path");
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            Equal("editor wins\r\n", System.Text.Encoding.GetEncoding(932).GetString(File.ReadAllBytes(sjis)), "Shift_JIS and CRLF save");
    
            var settings = AppSettings.Load(Path.Combine(dir.FullName, AppSettings.FileName))!;
            Equal(true, settings.RecentFiles.ReplaceLineEndings("\n").Split('\n').Contains(sjis), "Recent file list persists");
            body.Text += "unsaved";
            window.FileDecision = _ => DialogResult.Cancel;
            var count = tabs.TabCount;
            window.CloseTab(tabs.SelectedIndex);
            Equal(count, tabs.TabCount, "Cancel keeps a dirty tab open");
            window.FileDecision = _ => DialogResult.No;
            window.CloseTab(tabs.SelectedIndex);
            Equal(null, window.CurrentFilePath, "Discard closes the dirty file tab and leaves a blank draft");
            Console.WriteLine("PASS: open, overwrite, Save As, encoding, conflict, history and safe close");
        }
        finally { dir.Delete(true); }
    }

    private static void CheckUtf16FileLifecycle()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "powershell.log");
            const string first = "ID-00123\r\n日本語ログ😀\r\n";
            File.WriteAllText(path, first, new System.Text.UnicodeEncoding(false, true, true));

            using (var window = new PreviewForm(workspaceDirectory: dir.FullName))
            {
                window.Show();
                var opened = window.ImportFileAsync(path, associate: true);
                WaitForUi(() => opened.IsCompleted);
                opened.GetAwaiter().GetResult();
                Application.DoEvents();
                var tabs = Find<TabControl>(window);
                WaitForUi(() => tabs.SelectedTab?.Controls.OfType<TextItemView>().Any() == true);
                var body = Find<TextBox>(tabs.SelectedTab!, box => box.AccessibleName == "本文");
                Equal(first, body.Text.ReplaceLineEndings("\r\n"), "Open BOM UTF-16LE CRLF log");
                body.Text = "ID-00123\r\n更新😀\r\n";
                window.SaveTab();
                Equal(true, File.ReadAllBytes(path).AsSpan().StartsWith(new byte[] { 0xff, 0xfe }), "Overwrite retains UTF-16LE BOM");
                window.FileDecision = _ => DialogResult.No;
                window.Close();
            }

            using (var restored = new PreviewForm(workspaceDirectory: dir.FullName))
            {
                restored.Show();
                Application.DoEvents();
                var tabs = Find<TabControl>(restored);
                WaitForUi(() => tabs.SelectedTab?.Controls.OfType<TextItemView>().Any() == true);
                var body = Find<TextBox>(tabs.SelectedTab!, box => box.AccessibleName == "本文");
                Equal("ID-00123\r\n更新😀\r\n", body.Text.ReplaceLineEndings("\r\n"), "Restart restores UTF-16LE file tab");
                body.Text += "再編集\r\n";
                restored.SaveTab();
                var bytes = File.ReadAllBytes(path);
                Equal(true, bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe }), "Second save retains BOM");
                Equal("ID-00123\r\n更新😀\r\n再編集\r\n",
                    new System.Text.UnicodeEncoding(false, true, true).GetString(bytes, 2, bytes.Length - 2),
                    "Second save retains Japanese ASCII emoji and CRLF");
                restored.FileDecision = _ => DialogResult.No;
                restored.Close();
            }

            var broken = Path.Combine(dir.FullName, "broken.log");
            File.WriteAllBytes(broken, [0xff, 0xfe, 0x41]);
            bool rejected = false;
            try { PreviewForm.ReadTextFileAsync(broken).GetAwaiter().GetResult(); }
            catch (InvalidDataException) { rejected = true; }
            Equal(true, rejected, "Reject odd-length UTF-16LE without rewriting it");
            Equal(true, File.ReadAllBytes(broken).SequenceEqual(new byte[] { 0xff, 0xfe, 0x41 }), "Broken input remains untouched");
            Console.WriteLine("PASS: BOM UTF-16LE open, overwrite, restart, second save and malformed rejection");
        }
        finally { dir.Delete(true); }
    }

    private sealed class DeniedHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized)
                { Content = new StringContent("denied fixture-secret") });
    }

    private static void CheckTrace()
    {
        using var client = new HttpClient(new DeniedHandler());
        var settings = new LlmSettings(LlmProvider.Gemini, ApiKey: "fixture-secret");
        void Denied(bool image)
        {
            try
            {
                if (image) ScreenshotOcr.ReadAsync([1,2,3], settings, default, client).GetAwaiter().GetResult();
                else PatchAgent.EditAsync("source", "test", settings, default, client).GetAwaiter().GetResult();
                throw new Exception("Expected HTTP error");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("401") && ex.Message.Contains("認証")) { }
        }
        Denied(false);
        Equal("", AiTrace.Snapshot, "Recording off by default");
        AiTrace.Reset(true);
        Denied(false);
        Denied(true);
        var log = AiTrace.Snapshot;
        Equal(true, log.Contains("source") && log.Contains("denied") && log.Contains("401"), "Raw request and error response");
        Equal(false, log.Contains("fixture-secret") || log.Contains("AQID"), "No key or image payload");
        AiTrace.Reset();
        Equal("", AiTrace.Snapshot, "Stop clears memory");
    }

    private static void CheckConfiguredOcr(PreviewForm window, TabControl tabs, ImageOcrResponseHandler requests)
    {
        EditSettings(window, dialog =>
        {
            Find<ComboBox>(dialog, box => box.Items.Contains("OpenRouter")).SelectedIndex = (int)LlmProvider.OpenRouter;
            Find<TextBox>(dialog, box => box.AccessibleName == "API URL").Text = "https://example.invalid/api/v1/responses";
            Find<TextBox>(dialog, box => box.AccessibleName == "モデル").Text = "test/vision";
            Find<TextBox>(dialog, box => box.AccessibleName == "APIキー").Text = "ocr-test-key";
        }, accept: true);

        var imageTab = tabs.TabPages[1];
        tabs.SelectedTab = imageTab;
        var before = tabs.TabCount;
        var screenshot = Find<ScreenshotView>(imageTab);
        screenshot.ZoomAt(Point.Empty, 1);
        screenshot.SelectPixels(Point.Empty, Point.Empty);
        Equal(true, screenshot.InvalidSelection, "Invalid crop must not revert to full image");
        Click(imageTab, "AIで文字抽出");
        Equal(0, requests.Count, "Invalid selection cannot send");
        screenshot.ResetSelection();
        var corner = new Point((screenshot.Width - 13) / 2 + 2, (screenshot.Height - 9) / 2 + 2);
        screenshot.SelectPixels(corner, new Point(corner.X + 4, corner.Y + 4));
        Equal(new Size(4, 4), screenshot.Target.Size, "Selection in source pixels");
        Click(imageTab, "画像をコピー");
        using (var crop = Clipboard.GetImage())
            Equal(new Size(4, 4), crop!.Size, "Copy only selected pixels");
        Find<ImageItemView>(imageTab).Annotate("白塗り");
        screenshot.ZoomAt(Point.Empty, 1);
        screenshot.SelectPixels(corner, new Point(corner.X + 4, corner.Y + 4));
        ApproveOcr(window, imageTab, send: false);
        Equal(0, requests.Count, "Cancel does not upload the image");
        Equal(before, tabs.TabCount, "Cancel does not create a tab");
        ApproveOcr(window, imageTab, send: true);
        var timer = Stopwatch.StartNew();
        while (tabs.TabCount == before && timer.Elapsed < TimeSpan.FromSeconds(5))
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }

        screenshot.ResetSelection();
        Equal(1, requests.Count, "One request after explicit approval");
        Equal(before + 1, tabs.TabCount, "OCR opens a text tab");
        Equal(true, Find<PictureBox>(imageTab).Image is not null, "Original image remains open");
        var extracted = tabs.SelectedTab!;
        Equal("抽出された文字", Find<TextBox>(extracted, box => box.AccessibleName == "本文").Text, "OCR result is editable");
        Click(extracted, "元画像と並べる");
        Equal(true, Find<PictureBox>(extracted).Image is not null, "OCR side-by-side review");
        Click(extracted, "元画像と並べる");
        Click(extracted, "元画像へ");
        Equal(imageTab, tabs.SelectedTab, "OCR result links to original");
        Click(imageTab, "抽出結果へ");
        Equal(extracted, tabs.SelectedTab, "Image links to result");
        Click(extracted, "結果をコピー");
        Equal("抽出された文字", Clipboard.GetText(), "OCR result can be copied");

        using (var clipboardImage = new Bitmap(2, 2))
        {
            clipboardImage.SetPixel(0, 0, Color.DarkOrange);
            var copy = FindAction(extracted, "結果をコピー");
            Find<TextBox>(extracted, box => box.AccessibleName == "本文").Clear();
            Application.DoEvents();
            Equal(false, copy.Enabled, "Empty text cannot be copied");
            Clipboard.SetImage(clipboardImage);
            Equal(true, Clipboard.ContainsImage(), "Clipboard fixture is available before the copy attempt");
            copy.PerformClick();
            using var preserved = Clipboard.GetImage() ?? throw new InvalidOperationException("Empty copy cleared the clipboard.");
            using var pixels = new Bitmap(preserved);
            Equal(Color.DarkOrange.ToArgb(), pixels.GetPixel(0, 0).ToArgb(), "Empty copy preserves the previous image");
        }

        Click(extracted, "元に戻す");
        Click(extracted, "結果をコピー");
        Equal("抽出された文字", Clipboard.GetText(), "Undo restores the ability to copy");

        tabs.SelectedTab = imageTab;
        ApproveOcr(window, imageTab, send: true);
        WaitForUi(() => requests.SecondRequest.Task.IsCompleted);
        Click(imageTab, "処理を中止");
        Equal(true, requests.SecondRequest.Task.Result.IsCancellationRequested, "OCR cancellation reaches the HTTP client");
        requests.ReleaseSecondRequest.SetResult(true);
        WaitForUi(() => FindAction(imageTab, "AIで文字抽出").Enabled);
        Equal(before + 1, tabs.TabCount, "Canceled OCR creates no late result tab");

        ApproveOcr(window, imageTab, send: true);
        WaitForUi(() => requests.ThirdRequest.Task.IsCompleted);
        tabs.SelectedIndex = 0;
        var activeTab = tabs.SelectedTab!;
        var editor = Find<TextBox>(activeTab, box => box.AccessibleName == "本文");
        editor.Focus();
        editor.Select(0, 1);
        requests.ReleaseThirdRequest.SetResult(true);
        WaitForUi(() => tabs.TabCount == before + 2);
        Equal(activeTab, tabs.SelectedTab, "Background OCR preserves the selected tab");
        Equal(true, editor.Focused, "Background OCR preserves editor focus");
        Equal(1, editor.SelectionLength, "Background OCR preserves the editing selection");
        var backgroundResult = tabs.TabPages[tabs.TabCount - 1];
        Equal("抽出された文字", Find<TextBox>(backgroundResult, box => box.AccessibleName == "本文").Text,
            "Background OCR adds its result to a separate tab");

        tabs.SelectedTab = imageTab;
        var returnCount = tabs.TabCount;
        ApproveOcr(window, imageTab, send: true, action: "文字抽出してコピーして戻る");
        WaitForUi(() => tabs.TabCount == returnCount + 1 && Clipboard.ContainsText() &&
            Clipboard.GetText() == "抽出された文字");
        Equal("抽出された文字", Clipboard.GetText(), "OCR result is copied before returning");
        if (window.WindowState == FormWindowState.Minimized)
        {
            window.WindowState = FormWindowState.Normal;
            window.Show();
            Application.DoEvents();
        }
        using var privateBitmap = new Bitmap(30, 30);
        Clipboard.SetImage(privateBitmap);
        window.ImportClipboard(true);
        var privateImage = tabs.SelectedTab!;
        AiTrace.Reset(true);
        ApproveOcr(window, privateImage, send: true);
        WaitForUi(() => tabs.SelectedTab != privateImage && PreviewForm.Temporary(tabs.SelectedTab));
        Equal("", AiTrace.Snapshot, "Private OCR excludes HTTP request and response");
        AiTrace.Reset();
    }

    private static void WaitForUi(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(5))
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        Equal(true, condition(), "UI operation completed");
    }

    private static void ApproveOcr(PreviewForm window, TabPage imageTab, bool send, string action = "AIで文字抽出")
    {
        Exception? failure = null;
        var verified = false;
        window.BeginInvoke((Action)(() =>
        {
            var dialog = Application.OpenForms.OfType<ImageOcrConsentDialog>().SingleOrDefault();
            try
            {
                if (dialog is null)
                    throw new InvalidOperationException("The image consent dialog did not open.");
                var thumbnail = Find<PictureBox>(dialog, p => p.AccessibleName == "送信画像の確認");
                Equal(true, thumbnail.Image is { Width: <= 460, Height: <= 180 }, "Consent includes a bounded preview");
                Equal(true, Find<Label>(dialog).Text.Contains("https://example.invalid/api/v1/responses", StringComparison.Ordinal),
                    "Consent shows the actual endpoint");
                Click(dialog, send ? "送信して文字抽出" : "キャンセル");
                verified = true;
            }
            catch (Exception ex)
            {
                failure = ex;
                dialog?.Close();
            }
        }));

        Click(imageTab, action);
        if (failure is not null)
            throw new InvalidOperationException("Image consent check failed.", failure);
        Equal(true, verified, "Image consent dialog was exercised");
    }

    private sealed class ImageOcrResponseHandler : HttpMessageHandler
    {
        public int Count { get; private set; }
        public TaskCompletionSource<CancellationToken> SecondRequest { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseSecondRequest { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<bool> ThirdRequest { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseThirdRequest { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Count++;
            Equal("https://example.invalid/api/v1/responses", request.RequestUri?.AbsoluteUri, "OCR uses the configured endpoint");
            Equal("Bearer ocr-test-key", request.Headers.Authorization?.ToString(), "OCR uses the configured API key");
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Equal("test/vision", body.RootElement.GetProperty("model").GetString(), "OCR uses the configured model");
            var image = body.RootElement.GetProperty("input")[0].GetProperty("content")[1].GetProperty("image_url").GetString();
            Equal(true, image?.StartsWith("data:image/png;base64,iVBORw0KGgo", StringComparison.Ordinal) == true, "Submitted image is PNG");
            if (Count == 1)
            {
                using var stream = new MemoryStream(Convert.FromBase64String(image!.Split(',')[1]));
                using var submitted = Image.FromStream(stream);
                Equal(Color.White.ToArgb(), ((Bitmap)submitted).GetPixel(2, 2).ToArgb(), "OCR receives masked pixels");
                Equal(new Size(4, 4), submitted.Size, "OCR uploads only the selection");
            }
            if (Count == 2)
            {
                SecondRequest.SetResult(token);
                await ReleaseSecondRequest.Task;
            }
            if (Count == 3)
            {
                ThirdRequest.SetResult(true);
                await ReleaseThirdRequest.Task;
            }
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"抽出された文字"}]}]}""")
            };
        }
    }

    private static void CheckMixedNote()
    {
        var directory = Directory.CreateTempSubdirectory("clipai-mixed-note-");
        var snapshotPath = Path.Combine(directory.FullName, WorkspaceStore.SnapshotFileName);
        try
        {
            using var first = ScreenshotFixture(1920, 1080, Color.DarkOrange);
            using var second = ScreenshotFixture(3840, 2160, Color.DarkBlue);
            using (var window = new PreviewForm(workspaceDirectory: directory.FullName))
            {
                window.Show();
                Application.DoEvents();
                MenuClick(window, "ファイル", "新規画像メモ");
                var note = Find<MixedNote>(window);
                note.Text = "検証前\n比較\n検証後";
                note.PicturePasteMeasured = (encode, capacity, insert) => Console.WriteLine(
                    $"Mixed note paste stages: PNG {encode.TotalMilliseconds:F1} ms, capacity {capacity.TotalMilliseconds:F1} ms, insert {insert.TotalMilliseconds:F1} ms");
                PasteAt("比較", first, useMenu: true);
                Equal(1, CountImages(note.Rtf), "First screenshot is embedded");
                note.Select(note.TextLength, 0);
                note.SelectedText = "\n画像間の編集";
                // Keep this edit and the next Ctrl+V in the same turn, before autosave captures the RTF.
                PasteAt("検証後", second);
                Equal(2, CountImages(note.Rtf), "Second screenshot is embedded independently");
                MenuClick(window, "編集", "元に戻す");
                Equal(1, CountImages(note.Rtf), "Undo removes only the second screenshot");
                MenuClick(window, "編集", "やり直す");
                Equal(2, CountImages(note.Rtf), "Redo restores the second screenshot");
                note.Select(note.TextLength, 0);
                var resumeTabs = Find<TabControl>(window);
                var resumeTab = resumeTabs.SelectedTab!;
                var resumeOffset = note.SelectionStart;
                note.Focus();
                MenuClick(window, "ファイル", "新規タブ");
                var otherBody = Find<TextBox>(resumeTabs.SelectedTab!, box => box.AccessibleName == "本文");
                otherBody.Text = "別タブの下書き";
                resumeTabs.SelectedTab = resumeTab;
                Application.DoEvents();
                note.Focus();
                Equal(resumeOffset, note.SelectionStart, "Returning to the image note preserves the insertion point");
                Equal(0, note.SelectionLength, "Returning to the image note preserves the collapsed selection");
                Clipboard.SetText("\n保存の追記 AUTOSAVE-PROBE");
                SendKeys.SendWait("^v");
                Equal("別タブの下書き", otherBody.Text, "Input after switching back leaves the other draft intact");
                var autosave = Stopwatch.StartNew();
                var longestPump = TimeSpan.Zero;
                while (!HasAutosavedEdit() && autosave.Elapsed < TimeSpan.FromSeconds(8))
                {
                    var pump = Stopwatch.StartNew();
                    Application.DoEvents();
                    if (pump.Elapsed > longestPump) longestPump = pump.Elapsed;
                    Thread.Sleep(10);
                }
                Equal(true, HasAutosavedEdit(), "Edited large note is autosaved before close");
                Console.WriteLine($"Mixed note screenshot autosave: {autosave.ElapsedMilliseconds} ms including debounce, longest event pump {longestPump.TotalMilliseconds:F1} ms, snapshot {new FileInfo(snapshotPath).Length:N0} bytes");
                var before = note.DocumentRtf;
                note.SelectAll();
                Clipboard.Clear();
                note.PasteContent();
                Equal(before, note.DocumentRtf, "Empty clipboard preserves the selection");
                var files = new System.Collections.Specialized.StringCollection { Path.Combine(directory.FullName, "fixture.txt") };
                Clipboard.SetFileDropList(files);
                note.PasteContent();
                Equal(before, note.DocumentRtf, "File-only clipboard preserves the selection");
                var noteTabs = Find<TabControl>(window);
                window.FileDecision = message =>
                {
                    Equal(true, message.Contains("RTFを書き出して閉じる", StringComparison.Ordinal),
                        "Close prompt describes external export");
                    return DialogResult.Cancel;
                };
                window.CloseTab(noteTabs.SelectedIndex);
                window.FileDecision = null;
                Equal(before, Find<MixedNote>(noteTabs.SelectedTab!).DocumentRtf, "Cancel keeps the editable note");
                var export = Path.Combine(directory.FullName, "note.rtf");
                var originalTab = noteTabs.SelectedTab!;
                window.DuplicateTab();
                var exportTab = noteTabs.SelectedTab!;
                var exportNote = Find<MixedNote>(exportTab);
                exportNote.Select(1, 3);
                var beforeExport = exportNote.DocumentRtf;
                window.FileDecision = _ => DialogResult.Yes;
                DriveExportDialog("{ESC}");
                Equal(exportTab, noteTabs.SelectedTab!, "Canceling the file picker leaves the note open");
                Equal(beforeExport, exportNote.DocumentRtf, "Canceling the file picker preserves the document");
                Equal(1, exportNote.SelectionStart, "Canceling the file picker preserves selection start");
                Equal(3, exportNote.SelectionLength, "Canceling the file picker preserves selection length");
                Clipboard.SetText(export);
                DriveExportDialog("%n", "^a", "^v", "{ENTER}");
                window.FileDecision = null;
                Equal(false, noteTabs.TabPages.Contains(exportTab), "Successful export closes the duplicate tab");
                noteTabs.SelectedTab = originalTab;
                using var exported = new RichTextBox { Rtf = File.ReadAllText(export) };
                Equal(note.Text, exported.Text, "Export preserves Japanese text order");
                Equal(2, CountImages(exported.Rtf), "Explicit export retains both images");
                Equal(false, window.SaveTabTo(Path.Combine(directory.FullName, "note.txt")), "Plain-text export is refused");
                MenuClick(window, "ファイル", "新規一時画像メモ");
                var temporary = Find<MixedNote>(Find<TabControl>(window).SelectedTab!);
                temporary.Text = "一時メモの検査文字列";
                temporary.Select(0, 0);
                Clipboard.SetImage(first);
                temporary.PasteContent();
                window.DuplicateTab();
                var duplicate = Find<MixedNote>(Find<TabControl>(window).SelectedTab!);
                duplicate.Focus();
                duplicate.Select(0, 1);
                SendKeys.SendWait("^c");
                using (var privateCopy = Clipboard.GetImage())
                    Equal(first.Size, privateCopy?.Size ?? Size.Empty, "Private duplicate copies the original image");
                Equal(true, ClipboardPrivacy.IsProtected(), "Private mixed image excludes clipboard history");
                duplicate.Select(1, 2);
                SendKeys.SendWait("^x");
                Equal("一時", Clipboard.GetText(), "Private mixed text can be cut");
                Equal(true, ClipboardPrivacy.IsProtected(), "Private mixed text excludes clipboard history");
                MenuClick(window, "ファイル", "新規タブ");
                var closeTime = Stopwatch.StartNew();
                window.Close();
                Console.WriteLine($"Mixed note close and flush: {closeTime.ElapsedMilliseconds} ms, snapshot {new FileInfo(snapshotPath).Length:N0} bytes");

                void PasteAt(string paragraph, Bitmap image, bool useMenu = false)
                {
                    note.Focus();
                    note.Select(note.Text.IndexOf(paragraph, StringComparison.Ordinal), 0);
                    Clipboard.SetImage(image);
                    using var png = new MemoryStream();
                    image.Save(png, System.Drawing.Imaging.ImageFormat.Png);
                    var pasteTime = Stopwatch.StartNew();
                    if (useMenu) MenuClick(window, "編集", "貼り付け");
                    else SendKeys.SendWait("^v");
                    Application.DoEvents();
                    Console.WriteLine($"Mixed note screenshot paste {image.Width}x{image.Height}: PNG {png.Length:N0} bytes, {pasteTime.ElapsedMilliseconds} ms");
                }

                bool HasAutosavedEdit()
                {
                    try
                    {
                        using var stream = new FileStream(snapshotPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        using var reader = new StreamReader(stream);
                        return reader.ReadToEnd().Contains("AUTOSAVE-PROBE", StringComparison.Ordinal);
                    }
                    catch (IOException) { return false; }
                }

                void DriveExportDialog(params string[] keys)
                {
                    var sent = false;
                    var started = Stopwatch.StartNew();
                    using var timer = new System.Windows.Forms.Timer { Interval = 100 };
                    timer.Tick += (_, _) =>
                    {
                        var dialog = FindWindow("#32770", "画像メモをRTFに書き出す");
                        if (started.Elapsed > TimeSpan.FromSeconds(5))
                        {
                            timer.Stop();
                            sent = false;
                            SendKeys.SendWait("{ESC}");
                            return;
                        }
                        if (dialog == IntPtr.Zero || dialog != GetForegroundWindow()) return;
                        if (sent) return;
                        sent = true;
                        foreach (var key in keys) SendKeys.SendWait(key);
                    };
                    timer.Start();
                    window.CloseTab(noteTabs.SelectedIndex);
                    Equal(true, sent, "Native RTF file picker accepted keyboard input");
                }
            }
            var restoreTime = Stopwatch.StartNew();
            using var reopened = new PreviewForm(workspaceDirectory: directory.FullName);
            reopened.Show();
            Application.DoEvents();
            var tabs = Find<TabControl>(reopened);
            using (var snapshot = JsonDocument.Parse(File.ReadAllText(snapshotPath)))
                Equal(1, snapshot.RootElement.GetProperty("Items").EnumerateArray()
                    .Count(item => item.TryGetProperty("NoteRtf", out _)), "Temporary note and duplicate are excluded from recovery");
            tabs.SelectedTab = tabs.TabPages.Cast<TabPage>().Single(tab => tab.Text.StartsWith("画像メモ", StringComparison.Ordinal));
            Application.DoEvents();
            var restored = Find<MixedNote>(reopened);
            Console.WriteLine($"Mixed note restart and select: {restoreTime.ElapsedMilliseconds} ms including snapshot assertion");
            Equal(2, CountImages(restored.Rtf), "Both images survive saving while the note is inactive");
            // RichEdit exposes each embedded picture as a space in its plain text projection.
            Equal("検証前\n 比較\n 検証後\n画像間の編集\n保存の追記 AUTOSAVE-PROBE", restored.Text.Replace("\uFFFC", " ", StringComparison.Ordinal).ReplaceLineEndings("\n"),
                "Restored note preserves text order");
            restored.Focus();
            restored.Select(restored.Text.IndexOf("検証後", StringComparison.Ordinal) - 1, 1);
            Clipboard.SetText("コピー前");
            SendKeys.SendWait("^c");
            using var copied = Clipboard.GetImage() ?? throw new InvalidOperationException(
                $"No selected image on clipboard. Selection length: {restored.SelectionLength}. RTF controls: " +
                string.Join(", ", System.Text.RegularExpressions.Regex.Matches(restored.SelectedRtf ?? "", @"\\[a-z]+-?\d*")
                    .Select(match => match.Value).Take(60)));
            Equal(second.Size, copied.Size, "Clipboard image has its original dimensions");
            Clipboard.SetText("コピー前");
            SendKeys.SendWait("^{INSERT}");
            using (var alternateCopy = Clipboard.GetImage())
                Equal(second.Size, alternateCopy?.Size ?? Size.Empty, "Ctrl+Insert copies the original image size");
            Clipboard.SetText("コピー前");
            MenuClick(reopened, "編集", "選択範囲をコピー");
            using (var menuCopy = Clipboard.GetImage())
                Equal(second.Size, menuCopy?.Size ?? Size.Empty, "Edit menu copies the original image size");
            using var pixels = new Bitmap(copied);
            for (int y = 0; y < second.Height; y++)
                for (int x = 0; x < second.Width; x++)
                    if (second.GetPixel(x, y).ToArgb() != pixels.GetPixel(x, y).ToArgb())
                        throw new InvalidOperationException($"Copied pixel differs at {x},{y}.");
            Equal(2, CountImages(restored.Rtf), "Copy leaves both images in the note");
            MenuClick(reopened, "編集", "すべて選択");
            Equal(restored.TextLength, restored.SelectionLength, "Edit menu selects the complete restored note");
            Equal(2, CountImages(restored.SelectedRtf), "Selection includes both screenshot objects");
            restored.Select(restored.Text.IndexOf("検証後", StringComparison.Ordinal), "検証後".Length);
            MenuClick(reopened, "編集", "切り取り");
            Equal("検証後", Clipboard.GetText(), "Cut copies the selected Japanese text");
            Equal(false, restored.Text.Contains("検証後", StringComparison.Ordinal), "Cut removes only the selection");
            Equal(2, CountImages(restored.Rtf), "Cut preserves both unselected pictures");
            MenuClick(reopened, "編集", "元に戻す");
            Equal(true, restored.Text.Contains("検証後", StringComparison.Ordinal), "Undo restores the cut text");
            restored.Select(0, 0);
            Equal(true, restored.FindNextText("検証"), "Repeated text is searchable");
            var firstMatch = restored.SelectionStart;
            SendKeys.SendWait("{F3}");
            Equal(true, restored.SelectionStart > firstMatch, "F3 selects the next match across embedded images");
            MenuClick(reopened, "編集", "次を検索");
            Equal(firstMatch, restored.SelectionStart, "Find Next wraps back to the first match");
            SendKeys.SendWait("+{F3}");
            Equal(true, restored.SelectionStart > firstMatch, "Find Previous wraps to the last match");
            MenuClick(reopened, "編集", "前を検索");
            Equal(firstMatch, restored.SelectionStart, "Find Previous selects the earlier match across a picture");
            restored.Select(firstMatch, 0);
            string? reopenedQuery = null;
            using (var closeFind = new System.Windows.Forms.Timer { Interval = 50 })
            {
                closeFind.Tick += (_, _) =>
                {
                    var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.Text == "画像メモを検索");
                    if (dialog is null) return;
                    reopenedQuery = dialog.Controls.OfType<TextBox>().Single().Text;
                    dialog.DialogResult = DialogResult.Cancel;
                };
                closeFind.Start();
                restored.ShowFind();
            }
            Equal("検証", reopenedQuery, "Reopening Find without a selection prefills the last term");
            Equal(firstMatch, restored.SelectionStart, "Cancelling Find preserves the caret");
            restored.Select(restored.TextLength, 0);
            Equal(true, restored.FindNextText("検証後"), "Find wraps past the end of a mixed note");
            Equal("検証後", restored.SelectedText, "Find selects the expected Japanese text after a picture");
            Equal(false, restored.FindNextText("不一致の文字列"), "Missing text does not match");
            Equal("検証後", restored.SelectedText, "A missing match preserves the selection");
            Equal(2, CountImages(restored.Rtf), "Find leaves both pictures unchanged");
            reopened.Close();
        }
        finally { directory.Delete(recursive: true); }

        static int CountImages(string? rtf) => System.Text.RegularExpressions.Regex.Matches(rtf ?? "", @"\\pict\b").Count;

        static Bitmap ScreenshotFixture(int width, int height, Color accent)
        {
            var bitmap = new Bitmap(width, height);
            using var graphics = Graphics.FromImage(bitmap);
            graphics.ScaleTransform(width / 1920f, height / 1080f);
            graphics.Clear(Color.WhiteSmoke);
            using var accentBrush = new SolidBrush(accent);
            graphics.FillRectangle(accentBrush, 0, 0, 1920, 70);
            graphics.FillRectangle(Brushes.White, 260, 103, 1580, 910);
            using var font = new Font("Segoe UI", 18, FontStyle.Regular, GraphicsUnit.Pixel);
            graphics.DrawString("Local workspace / screenshot fixture", font, Brushes.White, 34, 24);
            for (int row = 0; row < 18; row++)
            {
                var y = 128 + row * 45;
                graphics.FillRectangle(row % 2 == 0 ? Brushes.AliceBlue : Brushes.White, 288, y, 1520, 44);
                graphics.DrawString($"Build {row + 1:00}   |   Status: ready   |   Preview content", font, Brushes.Black, 310, y + 11);
                graphics.FillRectangle(accentBrush, 1710, y + 14, 16 + row * 4, 12);
            }
            return bitmap;
        }
    }

    private static void MeasureMixedNoteCapture()
    {
        using var note = new MixedNote();
        note.CreateControl();
        var random = new Random(20261227);
        using var image = new Bitmap(3840, 2160, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        var bytes = new byte[3840 * 2160 * 3];
        for (int i = 0; i < 2; i++)
        {
            random.NextBytes(bytes.AsSpan(0, 3840 * 36 * 3));
            var data = image.LockBits(new Rectangle(Point.Empty, image.Size), System.Drawing.Imaging.ImageLockMode.WriteOnly, image.PixelFormat);
            try { Marshal.Copy(bytes, 0, data.Scan0, bytes.Length); }
            finally { image.UnlockBits(data); }
            Clipboard.SetImage(image);
            note.Select(note.TextLength, 0);
            note.PasteContent();
        }
        note.Select(note.TextLength, 0);
        note.SelectedText = "追記";
        var elapsed = Stopwatch.StartNew();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var first = note.DocumentRtf;
        Console.WriteLine($"Mixed note 2×4K initial capture: {elapsed.ElapsedMilliseconds} ms, {first.Length:N0} RTF chars, {GC.GetAllocatedBytesForCurrentThread() - allocated:N0} managed bytes allocated");
        elapsed.Restart();
        allocated = GC.GetAllocatedBytesForCurrentThread();
        var repeated = note.Rtf;
        Console.WriteLine($"Mixed note uncached repeat: {elapsed.ElapsedMilliseconds} ms, {GC.GetAllocatedBytesForCurrentThread() - allocated:N0} managed bytes allocated");
        elapsed.Restart();
        allocated = GC.GetAllocatedBytesForCurrentThread();
        var cached = note.DocumentRtf;
        Console.WriteLine($"Mixed note cached repeat: {elapsed.Elapsed.TotalMilliseconds:F3} ms, {GC.GetAllocatedBytesForCurrentThread() - allocated:N0} managed bytes allocated");
        Equal(true, ReferenceEquals(first, cached), "Unchanged note reuses the same RTF snapshot");
        Equal(repeated?.TrimEnd('\0', '\r', '\n'), cached.TrimEnd('\0', '\r', '\n'), "Stream capture matches native RTF");
        Equal(2, System.Text.RegularExpressions.Regex.Matches(first, @"\\pict\b").Count, "Two 4K screenshots fit the bounded fixture");
        random.NextBytes(bytes);
        var noisy = image.LockBits(new Rectangle(Point.Empty, image.Size), System.Drawing.Imaging.ImageLockMode.WriteOnly, image.PixelFormat);
        try { Marshal.Copy(bytes, 0, noisy.Scan0, bytes.Length); }
        finally { image.UnlockBits(noisy); }
        note.SelectAll();
        Equal(false, note.TryPastePicture(image), "High-entropy 4K image exceeds the note budget");
        Equal(first, note.DocumentRtf, "Oversized paste preserves the whole selection");
    }

    private static void CheckInlineDiff()
    {
        Equal("見出し" + Environment.NewLine + "• 項目 & 詳細",
            ClipboardFormatText.FromHtml("<h1>見出し</h1><ul><li>項目 &amp; 詳細</li></ul>"), "HTML clipboard text");
        Equal("bold", ClipboardFormatText.FromRtf(@"{\rtf1\ansi \b bold\b0}"), "RTF clipboard text");
        const string richHtml = "<ul><li><strong>重要</strong></li><li><a href=\"https://example.com/path?q=1\">資料</a></li></ul>";
        Equal("- **重要**" + Environment.NewLine + "- [資料](https://example.com/path?q=1)",
            ClipboardFormatText.HtmlToMarkdown(richHtml), "HTML structure converts to Markdown locally");
        Equal("", ClipboardFormatText.MarkdownLossWarning(richHtml), "Supported HTML has no loss warning");
        const string lossyHtml = "<p style=\"color:red\">本文<img src=\"https://example.com/a.png\"></p><table><tr><td>値</td></tr></table>";
        var loss = ClipboardFormatText.MarkdownLossWarning(lossyHtml);
        Equal(true, loss.Contains("画像・埋め込み", StringComparison.Ordinal) && loss.Contains("表", StringComparison.Ordinal) &&
            loss.Contains("色・サイズ等の装飾", StringComparison.Ordinal), "Unsupported HTML is disclosed before acceptance");
        string richRtf;
        using (var fixture = new RichTextBox())
        using (var bold = new Font(fixture.Font, FontStyle.Bold))
        using (var italic = new Font(fixture.Font, FontStyle.Italic))
        {
            fixture.Text = "重要\r\n補足";
            fixture.Select(0, 2);
            fixture.SelectionFont = bold;
            fixture.SelectionBullet = true;
            fixture.Select(fixture.Text.IndexOf("補足", StringComparison.Ordinal), 2);
            fixture.SelectionFont = italic;
            richRtf = fixture.Rtf ?? throw new InvalidOperationException("RTF fixture was not created");
        }
        Equal(true, ClipboardFormatText.TryRtfToMarkdown(richRtf, out var rtfMarkdown), "Valid RTF converts locally");
        Equal("- **重要**" + Environment.NewLine + "*補足*", rtfMarkdown, "RTF emphasis and bullet convert to Markdown");
        var rtfLoss = ClipboardFormatText.RtfMarkdownLossWarning(@"{\rtf1\ansi\trowd\cellx100\field HYPERLINK}");
        Equal(true, rtfLoss.Contains("表", StringComparison.Ordinal) && rtfLoss.Contains("リンク先", StringComparison.Ordinal),
            "Unsupported RTF is disclosed before acceptance");
        Clipboard.SetText("変換前のクリップボード");
        using (var local = new TextItemView("重要 資料", (_, _, _) => throw new InvalidOperationException("AI must not run")))
        {
            local.CreateControl();
            local.OfferFormats("重要 資料", new Dictionary<string, string> { [DataFormats.Html] = richHtml });
            local.ConvertImportedHtmlToMarkdown();
            Equal(true, local.Body.StartsWith("- **重要**", StringComparison.Ordinal), "Local Markdown is reviewed as a suggestion");
            Equal("変換前のクリップボード", Clipboard.GetText(), "Local review does not overwrite clipboard");
            Equal(true, local.HandleShortcut(Keys.Escape), "Escape rejects local Markdown review");
            Equal("重要 資料", local.Body, "Reject keeps the imported body unchanged");
            Equal("変換前のクリップボード", Clipboard.GetText(), "Reject keeps clipboard unchanged");
        }
        using (var local = new TextItemView("本文 値", (_, _, _) => throw new InvalidOperationException("AI must not run")))
        {
            local.CreateControl();
            local.OfferFormats("本文 値", new Dictionary<string, string> { [DataFormats.Html] = lossyHtml });
            local.ConvertImportedHtmlToMarkdown();
            Equal(true, local.Feedback.Contains("Markdown変換で保持されない可能性", StringComparison.Ordinal),
                "Loss warning is visible in the existing review");
            Equal(true, local.HandleShortcut(Keys.Enter), "Enter accepts local Markdown review");
            Equal("本文" + Environment.NewLine + "値", local.Body, "Accepted local conversion uses the reviewed candidate");
            local.ActionBar.Controls.OfType<Button>().Single(button => button.AccessibleName == "元に戻す").PerformClick();
            Application.DoEvents();
            Equal("本文 値", local.Body, "Undo restores the pre-conversion body");
        }
        Clipboard.SetText("RTF変換前のクリップボード");
        using (var local = new TextItemView("重要 補足", (_, _, _) => throw new InvalidOperationException("AI must not run")))
        {
            local.CreateControl();
            local.OfferFormats("重要 補足", new Dictionary<string, string> { [DataFormats.Rtf] = richRtf });
            local.ConvertImportedRtfToMarkdown();
            Equal("- **重要**" + Environment.NewLine + "*補足*", local.Body, "Local RTF Markdown is reviewed as a suggestion");
            Equal("RTF変換前のクリップボード", Clipboard.GetText(), "RTF review does not overwrite clipboard");
            Equal(true, local.HandleShortcut(Keys.Escape), "Escape rejects local RTF review");
            Equal("重要 補足", local.Body, "Reject keeps the RTF imported body unchanged");
        }
        const string sourceTable = "案件ID\tメモ\t備考\r\n00123\t\"一段目\r\n二段目\"\t\r\n\t\t\r\n123456789012345678\t\"引用 \"\"確認\"\"\"\t";
        const string selectedTable = "案件ID\t備考\r\n00123\t\r\n\t\r\n123456789012345678\t";
        Clipboard.SetText("表変換前のクリップボード");
        using (var local = new TextItemView(sourceTable, (_, _, _) => throw new InvalidOperationException("AI must not run")))
        {
            local.CreateControl();
            local.ExtractTsvColumns("1,3");
            Equal(selectedTable, local.Body, "TSV column extraction preserves empty rows trailing cells and long IDs");
            Equal("表変換前のクリップボード", Clipboard.GetText(), "TSV review does not overwrite clipboard");
            Equal(true, local.HandleShortcut(Keys.Escape), "Escape rejects TSV column review");
            Equal(sourceTable, local.Body, "Reject keeps the source table unchanged");
            local.ExtractTsvColumns("2,1");
            Equal(true, local.Body.Contains("\"一段目\r\n二段目\"\t00123", StringComparison.Ordinal),
                "TSV reorder preserves quoted cell newlines");
            var reordered = local.Body;
            Equal(true, local.HandleShortcut(Keys.Enter), "Enter accepts TSV column review");
            Equal(true, local.CopyResult(), "Accepted TSV result copies explicitly");
            Equal(reordered, Clipboard.GetText(), "Explicit copy writes only the reviewed TSV result");
            local.ActionBar.Controls.OfType<Button>().Single(button => button.AccessibleName == "元に戻す").PerformClick();
            Application.DoEvents();
            Equal(sourceTable, local.Body, "Undo restores the table before column extraction");
        }
        using (var local = new TextItemView("ID\t式\r\n1\t=SUM(A1:A2)\r\n2", (_, _, _) => throw new InvalidOperationException("AI must not run")))
        {
            local.CreateControl();
            local.ExtractTsvColumns("2");
            Equal(true, local.Feedback.Contains("列数が不揃い", StringComparison.Ordinal) &&
                local.Feedback.Contains("実行せず保持", StringComparison.Ordinal), "Uneven rows and formula-like values are disclosed");
        }
        const string sixColumnSource = "案件ID\t担当\t金額\t担当\t\t期日\r\n00123\t佐藤\t1000\t鈴木\t\t2026-12-23";
        const string sixColumnResult = "期日\t案件ID\t担当\r\n2026-12-23\t00123\t鈴木";
        Clipboard.SetText("列指定前のクリップボード");
        using (var local = new TextItemView(sixColumnSource, (_, _, _) => throw new InvalidOperationException("AI must not run")))
        {
            local.CreateControl();
            var (reference, width) = local.TsvColumnReference();
            Equal(6, width, "TSV column reference reports the first-record width");
            Equal(true, reference.Contains("1  案件ID", StringComparison.Ordinal) &&
                reference.Contains("4  担当", StringComparison.Ordinal) &&
                reference.Contains("5  [空欄]", StringComparison.Ordinal) &&
                reference.Contains("6  期日", StringComparison.Ordinal),
                "TSV column reference numbers duplicate and empty first-record cells without treating them as headers");
            local.ExtractTsvColumns("-1");
            Equal(sixColumnSource, local.Body, "Negative TSV column specification is rejected instead of extracting digits");
            local.ExtractTsvColumns("1x3");
            Equal(sixColumnSource, local.Body, "Mixed TSV column specification is rejected instead of extracting digits");
            Equal(true, local.Feedback.Contains("1,3 の形式", StringComparison.Ordinal),
                "Invalid TSV column specification explains the correct format in place");
            Exception? dialogFailure = null;
            var dialogVerified = false;
            local.BeginInvoke((Action)(() =>
            {
                try
                {
                    var dialog = Application.OpenForms.Cast<Form>().Single(form => form.Text == "TSVの列を抽出");
                    var input = Descendants(dialog).OfType<TextBox>().Single(box => !box.ReadOnly);
                    var referenceBox = Descendants(dialog).OfType<TextBox>().Single(box => box.ReadOnly);
                    Equal(true, referenceBox.Text.Contains("5  [空欄]", StringComparison.Ordinal),
                        "TSV column dialog shows the numbered first-record reference");
                    input.Focus();
                    input.SelectAll();
                    SendKeys.SendWait("1x3{ENTER}");
                    Equal(true, dialog.Visible && Descendants(dialog).OfType<Label>().Any(label =>
                        label.Text.Contains("1,3 の形式", StringComparison.Ordinal)),
                        "Invalid keyed column input stays in the same dialog for correction");
                    input.SelectAll();
                    SendKeys.SendWait("6,1,4{ENTER}");
                    dialogVerified = true;
                }
                catch (Exception ex)
                {
                    dialogFailure = ex;
                    Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.Text == "TSVの列を抽出")?.Close();
                }
            }));
            local.PromptTsvColumnExtraction();
            if (dialogFailure is not null) throw dialogFailure;
            Equal(true, dialogVerified, "TSV column dialog accepts corrected keyboard input");
            Equal(sixColumnResult, local.Body, "TSV column selection uses the requested order and preserves the leading-zero ID");
            Equal("列指定前のクリップボード", Clipboard.GetText(), "TSV column preview keeps clipboard unchanged");
            Equal(true, local.HandleShortcut(Keys.Enter), "Enter accepts ordered TSV column review");
            local.ActionBar.Controls.OfType<Button>().Single(button => button.AccessibleName == "元に戻す").PerformClick();
            Application.DoEvents();
            Equal(sixColumnSource, local.Body, "Ordered TSV column selection is one undo step");
        }
        const string filterSource = "案件ID\t状態\t備考\r\n00123\t確認\t\r\n\t\t\r\n123456789012345678\t完了\t\"引用 \"\"確認\"\"\"\r\n00456\t確認\t\"一段目\r\n二段目\"";
        const string filteredRows = "案件ID\t状態\t備考\r\n00123\t確認\t\r\n00456\t確認\t\"一段目\r\n二段目\"";
        Clipboard.SetText("行抽出前のクリップボード");
        using (var local = new TextItemView(filterSource, (_, _, _) => throw new InvalidOperationException("AI must not run")))
        {
            local.CreateControl();
            local.ExtractTsvRows("2", "確認");
            Equal(filteredRows, local.Body, "TSV row extraction keeps header values trailing cells and quoted newlines");
            Equal(true, local.Feedback.Contains("2 行を候補から除外", StringComparison.Ordinal),
                "TSV row review states how many rows will be omitted");
            Equal("行抽出前のクリップボード", Clipboard.GetText(), "TSV row review does not overwrite clipboard");
            Equal(true, local.HandleShortcut(Keys.Escape), "Escape rejects TSV row review");
            Equal(filterSource, local.Body, "Reject keeps rows unchanged");
            local.ExtractTsvRows("2", "");
            Equal(true, local.Body.Contains("案件ID\t状態\t備考\r\n\t\t", StringComparison.Ordinal),
                "Empty exact value selects the all-empty row without dropping its position");
            Equal(true, local.HandleShortcut(Keys.Enter), "Enter accepts TSV row review");
            local.ActionBar.Controls.OfType<Button>().Single(button => button.AccessibleName == "元に戻す").PerformClick();
            Application.DoEvents();
            Equal(filterSource, local.Body, "Undo restores rows before extraction");
        }
        const string sortSource = "案件ID\t順序\t備考\r\nA\t2\t先\r\nB\t010\t\"一段目\r\n二段目\"\r\nC\t10\t=保持\r\nD\t2\t後";
        const string sortedAscending = "案件ID\t順序\t備考\r\nB\t010\t\"一段目\r\n二段目\"\r\nC\t10\t=保持\r\nA\t2\t先\r\nD\t2\t後";
        const string sortedDescending = "案件ID\t順序\t備考\r\nA\t2\t先\r\nD\t2\t後\r\nC\t10\t=保持\r\nB\t010\t\"一段目\r\n二段目\"";
        Clipboard.SetText("並べ替え前のクリップボード");
        using (var local = new TextItemView(sortSource, (_, _, _) => throw new InvalidOperationException("AI must not run")))
        {
            local.CreateControl();
            local.SortTsvRows("2", descending: false);
            Equal(sortedAscending, local.Body, "TSV sort uses explicit text order and preserves quoted newlines");
            Equal(true, local.Body.IndexOf("A\t2", StringComparison.Ordinal) < local.Body.IndexOf("D\t2", StringComparison.Ordinal),
                "TSV sort keeps source order when keys are equal");
            Equal(true, local.Feedback.Contains("数値・日付へ変換しません", StringComparison.Ordinal) &&
                local.Feedback.Contains("実行せず保持", StringComparison.Ordinal), "TSV sort discloses text order and formula-like values");
            Equal("並べ替え前のクリップボード", Clipboard.GetText(), "TSV sort review does not overwrite clipboard");
            Equal(true, local.HandleShortcut(Keys.Escape), "Escape rejects TSV sort review");
            Equal(sortSource, local.Body, "Reject keeps source row order");
            local.SortTsvRows("2", descending: true);
            Equal(sortedDescending, local.Body, "TSV descending sort keeps whole rows and text values");
            Equal(true, local.Body.IndexOf("A\t2", StringComparison.Ordinal) < local.Body.IndexOf("D\t2", StringComparison.Ordinal),
                "Descending TSV sort remains stable for equal keys");
            Equal(true, local.HandleShortcut(Keys.Enter), "Enter accepts TSV sort review");
            local.ActionBar.Controls.OfType<Button>().Single(button => button.AccessibleName == "元に戻す").PerformClick();
            Application.DoEvents();
            Equal(sortSource, local.Body, "Undo restores rows before sorting");
        }
        var (lines, _) = TextDiff.Compare("今日😀は晴れ", "明日😃は晴れ");
        var details = InlineDiff.Compare(lines);
        Equal(true, details.Contains(new InlineDiff.Span(0, 2, 2)), "Whole emoji removed");
        Equal(true, details.Contains(new InlineDiff.Span(1, 2, 2)), "Whole emoji inserted");
        Equal(0, InlineDiff.Compare(TextDiff.Compare(new string('a', 4000), "短文").Lines).Count, "Long line fallback");
        Clipboard.SetText("共通\r\n会議は火曜日です");
        using var window = new PreviewForm();
        window.Show();
        Application.DoEvents();
        var tab = Find<TabControl>(window).SelectedTab!;
        var body = Find<TextBox>(tab, b => b.AcceptsTab);
        PasteResult(body, "共通\r\n会議は水曜日です");
        Click(tab, "差分を表示");
        var diff = Find<RichTextBox>(tab);
        foreach (char c in "火水")
        {
            int pos = diff.Text.IndexOf(c);
            diff.Select(pos, 1);
            Equal(Color.White.ToArgb(), diff.SelectionColor.ToArgb(), "Changed character foreground");
            int accent = diff.SelectionBackColor.ToArgb();
            diff.Select(pos + 1, 1);
            Equal(false, accent == diff.SelectionBackColor.ToArgb(), "Unchanged suffix retains line color");
        }
        window.Close();
    }

    private static void CheckPrioritySuggestionFlow()
    {
        Clipboard.SetText("会議は2026-12-17です\r\n確認項目\r\nhttps://example.com");
        var count = 0;
        using var window = new PreviewForm((body, prompt, token) => Task.FromResult(++count switch
        {
            1 => "会議は2026-12-18です\r\n確認項目\r\nhttps://example.net",
            2 => "定型結果",
            _ => "確認済み"
        }));
        window.Show();
        Application.DoEvents();
        var tab = Find<TabControl>(window).SelectedTab!;
        var body = Find<TextBox>(tab, box => box.AccessibleName == "本文");

        Click(tab, "誤字・脱字を修正");
        WaitForUi(() => body.ReadOnly);
        Equal(true, Descendants(tab).OfType<Label>().Any(label =>
            label.Text.Contains("日付", StringComparison.Ordinal) && label.Text.Contains("URL", StringComparison.Ordinal)),
            "Critical changes are warned before acceptance");
        body.Focus();
        SendKeys.SendWait("{F7}");
        SendKeys.SendWait("^+a");
        SendKeys.SendWait("{F7}");
        SendKeys.SendWait("^r");
        SendKeys.SendWait("{ENTER}");
        Application.DoEvents();
        Equal("会議は2026-12-18です\r\n確認項目\r\nhttps://example.com", body.Text.ReplaceLineEndings("\r\n"),
            "Per-block accept and reject are preserved");
        Click(tab, "元に戻す");
        Equal("会議は2026-12-17です\r\n確認項目\r\nhttps://example.com", body.Text.ReplaceLineEndings("\r\n"),
            "Resolved AI request is one undo step");
        Click(tab, "やり直す");

        var item = Find<TextItemView>(tab);
        item.SetSavedInstruction("[コピー] 頻用指示");
        Click(tab, "定型指示で編集");
        WaitForUi(() => body.ReadOnly);
        Click(tab, "AI候補を採用");
        Equal("定型結果", Clipboard.GetText(), "Per-preset completion copies after acceptance");

        Click(tab, "誤字・脱字を修正");
        WaitForUi(() => body.ReadOnly);
        body.Focus();
        SendKeys.SendWait("^+{ENTER}");
        WaitForUi(() => Clipboard.ContainsText() && Clipboard.GetText() == "確認済み");
        Equal("確認済み", Clipboard.GetText(), "Accepted candidate is copied");
        Console.WriteLine("PASS: guarded per-block review and accept-copy-return");
    }

    private static void CheckBatchEditing()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"clipai-batch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            Clipboard.SetText("1a2a3");
            using (var window = new PreviewForm((body, prompt, token) =>
            {
                AiTrace.Record(AiTrace.Ticket, "mock", body);
                return Task.FromResult(body + "!");
            }, workspaceDirectory: dir))
            {
                window.Show();
                Application.DoEvents();
                var tabs = Find<TabControl>(window);
                var page = tabs.SelectedTab!;
                var editor = Find<TextItemView>(page);
                var body = Find<TextBox>(editor, b => b.AcceptsTab);
                body.Select(1, 3);
                editor.HandleShortcut(Keys.Control | Keys.H);
                Find<CheckBox>(editor, c => c.Text == "選択内").Checked = true;
                Find<CheckBox>(editor, c => c.Text == ".*").Checked = true;
                Find<TextBox>(editor, b => b.AccessibleName == "検索語").Text = "[a-z]";
                Find<TextBox>(editor, b => b.AccessibleName == "置換後").Text = "b";
                Find<Button>(editor, b => b.Text == "全置換").PerformClick();
                Equal("1b2b3", body.Text, "Scoped regex");
                editor.HandleShortcut(Keys.Escape);
                Click(page, "元に戻す");
                Equal("1a2a3", body.Text, "One undo for replace all");
                Clipboard.SetText("end");
                editor.Append("/");
                Equal("1a2a3/end", body.Text, "Append separator");
                body.Select(0, 0);
                window.LastInstruction = "test";
                editor.HandleShortcut(Keys.F4);
                WaitForUi(() => body.Text == "1a2a3/end!");
                Click(page, "AI候補を採用");
                Equal("test", editor.CaptureWorkspaceItem("v").AiVersions![0].Instruction!, "Version metadata");
                window.ToggleCompact();
                window.ToggleCompact();
                Clipboard.SetText("secret");
                window.ImportClipboard(true);
                var secret = tabs.SelectedTab!;
                window.DuplicateTab();
                Equal(true, PreviewForm.Temporary(tabs.SelectedTab), "Temporary duplicate");
                AiTrace.Reset(true);
                var duplicate = tabs.SelectedTab!;
                Click(duplicate, "誤字・脱字を修正");
                WaitForUi(() => Find<TextBox>(duplicate, b => b.AcceptsTab).ReadOnly);
                Equal("", AiTrace.Snapshot, "Private duplicate excludes text");
                Click(duplicate, "AI候補を採用");
                AiTrace.Record(AiTrace.Ticket, "mock", "normal");
                Equal(true, AiTrace.Snapshot.Contains("normal", StringComparison.Ordinal), "Recording remains active");
                AiTrace.Reset();
                window.Combine([page, secret], false, false, "/");
                Equal(true, PreviewForm.Temporary(tabs.SelectedTab), "Temporary combination");
                using var image = new Bitmap(30, 30);
                using (var g = Graphics.FromImage(image)) g.Clear(Color.White);
                Clipboard.SetImage(image);
                window.ImportClipboard(true);
                Application.DoEvents();
                var picture = Find<ImageItemView>(tabs.SelectedTab!);
                var preview = Find<ScreenshotView>(picture);
                preview.ZoomAt(Point.Empty, 1);
                preview.SelectPixels(new Point(preview.Width / 2 - 5, preview.Height / 2 - 5),
                    new Point(preview.Width / 2 + 5, preview.Height / 2 + 5));
                picture.Annotate("黒塗り");
                picture.ImageKey(Keys.Control | Keys.Z);
                Equal(Color.White.ToArgb(), ((Bitmap)picture.Image).GetPixel(15, 15).ToArgb(), "Undo mask");
                picture.ImageKey(Keys.Control | Keys.Y);
                picture.CopyImage();
                using var masked = new Bitmap(Clipboard.GetImage()!);
                Equal(Color.Black.ToArgb(), masked.GetPixel(15, 15).ToArgb(), "Copy masked pixels");
                Equal(true, ClipboardPrivacy.IsProtected(), "Private image excludes history and cloud sync");
                window.Detach(page);
                body.AppendText(" detached");
                window.Close();
            }
            using var store = new WorkspaceStore(dir);
            var saved = store.Load()!;
            Equal(1, saved.Items.Count, "Private tabs excluded");
            Equal("1a2a3/end! detached", saved.Items[0].Result, "Detached tab saved");
            using var previous = new PreviousClipboard();
            Clipboard.SetText("before");
            previous.Write(() => Clipboard.SetText("after"), false);
            Equal(true, previous.Restore(), "Restore clipboard");
            Equal("before", Clipboard.GetText(), "Prior text");

            using var copyWindow = new PreviewForm(workspaceDirectory: dir);
            Clipboard.SetText("normal");
            copyWindow.WriteClipboard(() => Clipboard.SetText("通常タブ"), false);
            Equal(false, ClipboardPrivacy.IsProtected(), "Normal copies follow Windows history settings");
            copyWindow.WriteClipboard(() => Clipboard.SetText("一時タブの合成本文"), true);
            Equal("一時タブの合成本文", Clipboard.GetText(), "Private text remains pasteable");
            Equal(true, ClipboardPrivacy.IsProtected(), "Private text excludes history and cloud sync");
            var privateData = new DataObject();
            privateData.SetText("書式付きの一時本文", TextDataFormat.UnicodeText);
            privateData.SetData(DataFormats.Html, "<b>書式付きの一時本文</b>");
            copyWindow.WriteClipboard(() => Clipboard.SetDataObject(privateData, true), true);
            Equal("書式付きの一時本文", Clipboard.GetText(), "Private formatted text remains pasteable");
            Equal(true, Clipboard.ContainsText(TextDataFormat.Html), "Private HTML format remains available");
            Equal(true, ClipboardPrivacy.IsProtected(), "Private formatted text excludes history and cloud sync");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void CheckDirectActions()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"clipai-ux-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            Clipboard.SetText("unchanged");
            string? quickInstruction = null;
            using (var window = new PreviewForm((body, instruction, token) =>
                {
                    quickInstruction = instruction;
                    return Task.FromResult("after\r\nkeep\r\nlast");
                }, workspaceDirectory: dir))
            {
                window.Show();
                Application.DoEvents();
                var tabs = Find<TabControl>(window);
                window.WorkspaceKey(Keys.Control | Keys.N);
                var tab = tabs.SelectedTab!;
                var editor = Find<TextItemView>(tab);
                var body = Find<TextBox>(tab, x => x.AccessibleName == "本文");
                Equal("", body.Text, "Blank draft");
                PasteResult(body, "before\r\nkeep\r\nold");
                body.Select(0, 6);
                editor.CopyResult(1);
                Equal("before", Clipboard.GetText(), "Selection copy");
                TextItemView.CopyMarkdown("**太字**");
                Equal(true, Clipboard.ContainsText(TextDataFormat.Html), "HTML clipboard format");
                body.Select(0, 0);
                Click(tab, "誤字・脱字を修正");
                WaitForUi(() => body.Text.StartsWith("after", StringComparison.Ordinal));
                editor.HandleShortcut(Keys.F7);
                Equal(true, body.SelectedText.StartsWith("after", StringComparison.Ordinal), "First inline change");
                editor.HandleShortcut(Keys.Shift | Keys.F7);
                Equal("last", body.SelectedText, "Previous change wraps around");
                editor.HandleShortcut(Keys.Control | Keys.R);
                Equal("after\r\nkeep\r\nold", body.Text, "Inline revert keeps first change");
                Click(tab, "AI候補を採用");
                window.DuplicateTab();
                var clone = Find<TextBox>(tabs.SelectedTab!, x => x.AccessibleName == "本文");
                PasteResult(clone, "clone only");
                Equal("after\r\nkeep\r\nold", body.Text, "Duplicate has independent state");
                var file = Path.Combine(dir, "local.md");
                File.WriteAllText(file, "# Local");
                var import = window.ImportFileAsync(file);
                WaitForUi(() => import.IsCompleted);
                import.GetAwaiter().GetResult();
                var imported = Find<TextBox>(tabs.SelectedTab!, x => x.AccessibleName == "本文");
                Equal("# Local", imported.Text, "File import");
                PasteResult(imported, "work copy");
                Equal("# Local", File.ReadAllText(file), "File untouched");
                var previousSize = window.Size;
                using (var sample = new Bitmap(70, 50))
                {
                    sample.SetPixel(1, 1, Color.SeaGreen);
                    var path = Path.Combine(dir, "sample.png");
                    sample.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                    var importImage = window.ImportFileAsync(path);
                    WaitForUi(() => importImage.IsCompleted);
                    importImage.GetAwaiter().GetResult();
                    File.Delete(path);
                    Equal(sample.Size, Find<ScreenshotView>(tabs.SelectedTab!).Image!.Size, "Image is a detached work copy");
                    Clipboard.SetImage(sample);
                    window.WorkspaceKey(Keys.Control | Keys.Shift | Keys.Q);
                    Equal(true, window.Text.Contains("変換レンズ", StringComparison.Ordinal), "Transformation lens mode");
                    Equal(true, window.TopMost, "Lens stays visible over the source application");
                    Equal(true, Screen.FromControl(window).WorkingArea.Contains(window.Bounds), "Lens is clamped to the working area");
                    window.WorkspaceKey(Keys.Control | Keys.Shift | Keys.Q);
                    Equal(previousSize, window.Size, "Exit lens mode");
                    Equal(false, window.TopMost, "Leaving the lens restores the previous topmost state");
                }
                Clipboard.SetText("クイック指示の原文");
                window.BeginInvoke((Action)(() =>
                {
                    var dialog = Application.OpenForms.Cast<Form>().Single(form => form.Text == "変換レンズ");
                    Find<TextBox>(dialog).Text = "箇条書きに整える";
                    var choices = Find<ListBox>(dialog);
                    Equal(1, choices.Items.Count, "Unmatched quick text becomes an AI instruction");
                    Equal("AI送信  箇条書きに整える", choices.Items[0]?.ToString(), "Quick instruction is explicit");
                    dialog.DialogResult = DialogResult.OK;
                }));
                window.WorkspaceKey(Keys.Control | Keys.Shift | Keys.Q);
                WaitForUi(() => quickInstruction == "箇条書きに整える");
                Equal("クイック指示の原文", Find<TextItemView>(tabs.SelectedTab!).CaptureWorkspaceItem("").Source, "Quick AI uses imported clipboard text");
                window.WorkspaceKey(Keys.Control | Keys.Shift | Keys.Q);
                Equal(previousSize, window.Size, "Exit transformation lens mode");
                window.Size = new Size(760, 450);
                window.Close();
            }
            using var restored = new PreviewForm(workspaceDirectory: dir);
            restored.Show();
            Application.DoEvents();
            var pages = Find<TabControl>(restored);
            Equal(new Size(760, 450), restored.Size, "Window geometry restored");
            Equal(0, pages.TabPages[0].Controls.Count, "Inactive editor deferred");
            pages.SelectedIndex = 0;
            Equal("unchanged", Find<TextBox>(pages.SelectedTab!, x => x.AccessibleName == "本文").Text, "Deferred text recovered");
            restored.Close();
        }
        finally { Directory.Delete(dir, true); }
        Console.WriteLine("PASS: direct editing, scoped clipboard, change navigation, duplication, files and lazy restore");
    }

    private static void ClaudeFixture(string[] args)
    {
        Console.InputEncoding = Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        var tools = Array.IndexOf(args, "--tools");
        if (tools < 0 || args[tools + 1] != "" || !args.Contains("--safe-mode") ||
            !args.Contains("--strict-mcp-config") || !args.Contains("--no-session-persistence") ||
            args.Any(a => a.Contains("機密") || a.Contains("fake-key")))
        {
            Environment.ExitCode = 2;
            return;
        }
        using var doc = JsonDocument.Parse(Console.ReadLine()!);
        var parts = doc.RootElement.GetProperty("message").GetProperty("content");
        string answer;
        if (parts[0].GetProperty("type").GetString() == "image")
        {
            var source = parts[0].GetProperty("source");
            answer = source.GetProperty("media_type").GetString() == "image/png" &&
                source.GetProperty("data").GetBytesFromBase64().SequenceEqual(new byte[] { 1, 2, 3 }) ? "画像の文字" : "invalid";
        }
        else
        {
            using var payload = JsonDocument.Parse(parts[0].GetProperty("text").GetString()!);
            var instruction = payload.RootElement.GetProperty("instruction").GetString();
            if (instruction == "wait") Thread.Sleep(12000);
            if (instruction == "fail") Environment.ExitCode = 1;
            answer = instruction switch
            {
                "question" => "回答",
                "bad" => "invalid",
                _ => "@@\n-機密\n+修正済み"
            };
        }
        Console.WriteLine("{\"type\":\"system\"}");
        Console.WriteLine(JsonSerializer.Serialize(new { type = "result", subtype = "success", is_error = false, result = answer }));
    }

    private const string CustomUrl = "https://example.invalid/deploy/flash:generateContent?api-version=1";

    private static void CheckGemini(bool custom)
    {
        using var dialog = new SettingsDialog(new AppSettings { Llm = new LlmSettings(ApiKey: "other") }, () => "");
        dialog.Show();
        var name = custom ? "Gemini（独自・api-key）" : "Gemini 3.8 Flash";
        Find<ComboBox>(dialog, box => box.Items.Contains(name)).SelectedItem = name;
        if (custom)
        {
            Find<TextBox>(dialog, box => box.AccessibleName == "API URL").Text = CustomUrl;
            var blank = new LlmSettings(LlmProvider.CustomGemini, CustomUrl);
            Equal("", blank.ResolveApiKey(blank.ResolveUrl()), "No inherited credentials");
            try
            {
                (blank with { Url = "https://example.invalid/api?key=secret" }).ResolveUrl();
                throw new Exception("Credential query accepted");
            }
            catch (InvalidOperationException) { }
        }
        Find<TextBox>(dialog, box => box.AccessibleName == "APIキー").Text = "fixture";
        dialog.AcceptButton!.PerformClick();
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var ini = Path.Combine(folder.FullName, "settings.ini");
            dialog.SelectedSettings.Save(ini);
            var settings = AppSettings.Load(ini)!.Llm;
            Equal(new LlmSettings(custom ? LlmProvider.CustomGemini : LlmProvider.Gemini, custom ? CustomUrl : "", ApiKey: "fixture"), settings, "Gemini settings");
            Equal("", settings.ResolveApiKey(new Uri("https://example.invalid/")), "Do not forward Gemini key");
            using var client = new HttpClient(new GeminiHandler(custom));
            string Run(bool question = false) => PatchAgent.EditAsync("原文", "校正", settings, default, client, question).GetAwaiter().GetResult();
            Equal("修正", Run(), "Gemini patch");
            Equal("回答", Run(true), "Gemini question");
            Equal("画像", ScreenshotOcr.ReadAsync([1, 2, 3], settings, default, client).GetAwaiter().GetResult(), "Gemini OCR");
            try { Run(); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("途中")) { return; }
            throw new Exception("Partial Gemini patch must not apply");
        }
        finally { folder.Delete(true); }
    }

    private sealed class GeminiHandler(bool custom) : HttpMessageHandler
    {
        private int calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Equal(custom ? CustomUrl : "https://generativelanguage.googleapis.com/v1beta/models/gemini-3.8-flash:generateContent",
                request.RequestUri!.AbsoluteUri, "Gemini endpoint");
            Equal("fixture", request.Headers.GetValues(custom ? "api-key" : "x-goog-api-key").Single(), "Provider key");
            Equal(1, request.Headers.Count(), "No other request headers, credentials or cookies");
            using var data = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token).ConfigureAwait(false));
            var parts = data.RootElement.GetProperty("contents")[0].GetProperty("parts");
            calls++;
            if (calls == 3)
                Equal("AQID", parts[1].GetProperty("inlineData").GetProperty("data").GetString(), "Inline PNG bytes");
            else
            {
                using var input = JsonDocument.Parse(parts[0].GetProperty("text").GetString()!);
                Equal("原文", input.RootElement.GetProperty("text").GetString(), "Original text");
            }
            var text = calls switch { 2 => "回答", 3 => "画像", _ => "@@\n-原文\n+修正" };
            var content = new { parts = new object[] { new { thought = true, text = "skip" }, new { text } } };
            var candidate = new { finishReason = calls == 4 ? "MAX_TOKENS" : "STOP", content };
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { candidates = new[] { candidate } }))
            };
        }
    }

    private static void CheckClaudeCode()
    {
        var directory = Directory.CreateTempSubdirectory("ClipAI CLI ");
        var path = Environment.GetEnvironmentVariable("PATH");
        try
        {
            var binary = Path.ChangeExtension(typeof(Program).Assembly.Location, ".exe");
            foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory))
                File.Copy(file, Path.Combine(directory.FullName, Path.GetFileName(file)));
            var fake = Path.Combine(directory.FullName, "claude.exe");
            File.Copy(binary, fake);
            Environment.SetEnvironmentVariable("PATH", directory.FullName);
            Equal(fake, ClaudeCode.FindExecutable(), "Only use our isolated CLI fixture");
            var api = new LlmSettings(LlmProvider.OpenRouter, "https://example.invalid/v1/responses", "fake-model", "fake-key");
            using var dialog = new SettingsDialog(new AppSettings { Llm = api }, () => "");
            dialog.Show();
            Find<ComboBox>(dialog, box => box.Items.Contains("Claude Code（CLI）")).SelectedItem = "Claude Code（CLI）";
            Equal(false, Find<TextBox>(dialog, box => box.AccessibleName == "APIキー").Enabled, "CLI uses its own auth");
            dialog.AcceptButton!.PerformClick();
            var ini = Path.Combine(directory.FullName, "settings.ini");
            dialog.SelectedSettings.Save(ini);
            var cli = AppSettings.Load(ini)!.Llm;
            Equal(api with { UseClaudeCode = true }, cli, "CLI mode persists and retains HTTP configuration");
            string Run(string command, CancellationToken token = default) =>
                PatchAgent.EditAsync("機密", command, cli, token, question: command == "question").GetAwaiter().GetResult();
            Equal("修正済み", Run("校正 & | 機密"), "CLI patch on Japanese stdin");
            Equal("回答", Run("question"), "CLI question");
            Equal("画像の文字", ScreenshotOcr.ReadAsync([1, 2, 3], cli, default).GetAwaiter().GetResult(), "CLI image");
            foreach (var command in new[] { "bad", "fail" })
            {
                bool rejected = false;
                try { Run(command); }
                catch (InvalidOperationException) { rejected = true; }
                Equal(true, rejected, "Reject invalid patch and nonzero exit");
            }
            using var cancel = new CancellationTokenSource(700);
            bool canceled = false;
            try { Run("wait", cancel.Token); }
            catch (OperationCanceledException) { canceled = true; }
            Equal(true, canceled, "Cancel CLI request");
            Console.WriteLine("PASS: Claude Code fixture, INI, UTF-8 patch, question, image, errors and cancellation");
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", path);
            directory.Delete(true);
        }
    }

    private static void CheckLegacyBusinessModeMigration()
    {
        var folder = Directory.CreateTempSubdirectory("clipai-legacy-mode-");
        try
        {
            var ini = Path.Combine(folder.FullName, AppSettings.FileName);
            File.WriteAllText(ini, """
                [LLM]
                BusinessMode=true
                ApprovedEndpoint=https://internal.example.invalid/v1/responses
                Provider=Compatible
                Url=https://api.example.invalid/v1/responses
                Model=test-model
                """);
            var loaded = AppSettings.Load(ini)!;
            Equal(new Uri("https://api.example.invalid/v1/responses"), loaded.Llm.ResolveUrl(),
                "Legacy mode keys do not override the selected endpoint");

            loaded.Save(ini);
            var saved = File.ReadAllText(ini);
            Equal(false, saved.Contains("BusinessMode", StringComparison.Ordinal),
                "Saving removes the legacy mode switch");
            Equal(false, saved.Contains("ApprovedEndpoint", StringComparison.Ordinal),
                "Saving removes the legacy mode endpoint");

            using var dialog = new SettingsDialog(loaded, () => "");
            dialog.Show();
            Equal(false, Descendants(dialog).Any(control =>
                    control.Text.Contains("業務モード", StringComparison.Ordinal)),
                "Settings no longer expose a mode users must remember");
            dialog.Close();
            Console.WriteLine("PASS: legacy business-mode settings are ignored and removed");
        }
        finally { folder.Delete(true); }
    }
    private static void CheckWorkspaceCommands()
    {
        Clipboard.SetText("first\r\nkeep\r\nlast");
        using var window = new PreviewForm((text, instruction, token) =>
            Task.FromResult(instruction == "edit" ? "new\r\nkeep\r\nend" : "replacement"));
        window.FileDecision = _ => DialogResult.No;
        window.Show();
        Application.DoEvents();
        var tabs = Find<TabControl>(window);
        var page = tabs.SelectedTab!;
        Equal("first", page.Text, "Title uses first line");
        var view = Find<TextItemView>(page);
        var body = Find<TextBox>(view, box => box.AccessibleName == "本文");
        var input = Find<TextBox>(view, box => box.AccessibleName == "AIへの指示");
        view.FindNext("keep", false);
        Equal("keep", body.SelectedText, "Search selects the match");
        Equal(12f, body.Font.SizeInPoints, "Default body size");
        Equal(true, body.WordWrap, "Wrap by default");
        Equal(true, Find<Panel>(view, p => p.AccessibleName == "行番号").Visible, "Default gutter");
        view.HandleShortcut(Keys.Alt | Keys.Z);
        Equal(false, body.WordWrap, "Wrap disabled");
        view.HandleShortcut(Keys.Alt | Keys.Z);
        Equal(true, body.WordWrap, "Wrap enabled");
        view.HandleShortcut(Keys.Control | Keys.L);
        view.HandleShortcut(Keys.Control | Keys.L);
        Equal(true, Find<Panel>(view, panel => panel.AccessibleName == "行番号").Visible, "Line gutter");
        view.Transform("大文字");
        Equal("first\r\nKEEP\r\nlast", body.Text, "Local conversion respects selection");
        Click(page, "元に戻す");
        body.Select(0, 0);
        input.Text = "edit";
        Click(page, "AI編集");
        WaitForUi(() => body.Text.StartsWith("new", StringComparison.Ordinal));
        Click(page, "AI候補を採用");
        input.Text = "draft";
        input.Focus();
        view.HandleShortcut(Keys.Alt | Keys.Up);
        Equal("edit", input.Text, "Recall instruction");
        view.HandleShortcut(Keys.Alt | Keys.Down);
        Equal("draft", input.Text, "Restore prompt draft");
        view.HandleShortcut(Keys.Control | Keys.Alt | Keys.D);
        var diff = Find<RichTextBox>(page);
        diff.Select(diff.Text.IndexOf("+ new", StringComparison.Ordinal), 0);
        view.RevertChange();
        Equal("first\r\nkeep\r\nend", body.Text, "Only one block reverted");
        Click(page, "元に戻す");
        Equal("new\r\nkeep\r\nend", body.Text, "Undo selective revert");
        view.SetSavedInstruction("edit\r\nother");
        view.HandleShortcut(Keys.Control | Keys.D2);
        WaitForUi(() => body.Text == "replacement");
        Click(page, "AI候補を採用");
        view.HandleShortcut(Keys.Control | Keys.Alt | Keys.D);
        Equal(true, Find<RichTextBox>(page).Text.Contains("- new", StringComparison.Ordinal), "Previous AI version");
        view.HandleShortcut(Keys.Escape);
        Clipboard.SetText("second");
        Click(window, "クリップボードから追加");
        Choose(Keys.Control | Keys.P, "first");
        Equal(page, tabs.SelectedTab, "Search tabs by title");
        body.SelectAll();
        MenuClick(window, "変換", "小文字");
        EditSettings(window, dialog =>
        {
            Find<CheckBox>(dialog, b => b.Text == "右端で折り返す").Checked = true;
            Find<CheckBox>(dialog, b => b.Text == "行番号を表示").Checked = true;
            Find<NumericUpDown>(dialog, n => n.AccessibleName == "文字サイズ").Value = 15;
            Find<NumericUpDown>(dialog, n => n.AccessibleName == "タブ幅").Value = 8;
        }, accept: true);
        Equal(15f, body.Font.SizeInPoints, "Font applies immediately");
        Equal(8, window.Options.TabColumns, "Editor tab stops");
        EditSettings(window, dialog =>
            Find<CheckBox>(dialog, b => b.Text == "右端で折り返す").Checked = false, accept: false);
        Equal(true, body.WordWrap, "Cancel preserves wrapping");
        window.BeginInvoke((Action)(() =>
        {
            var dialog = Application.OpenForms.Cast<Form>().Single(form => form.Text == "タブ名を変更");
            Find<TextBox>(dialog).Text = "Renamed";
            dialog.DialogResult = DialogResult.OK;
        }));
        window.WorkspaceKey(Keys.F2);
        Equal("Renamed", page.Text, "F2 changes the title");
        window.MoveTab(page, 1);
        Equal(page, tabs.TabPages[1], "Reorder");
        window.WorkspaceKey(Keys.Control | Keys.Shift | Keys.T);
        Equal(2, tabs.TabCount, "No closed items yet");
        CloseCurrent();
        window.Reopen();
        Equal("replacement", Find<TextBox>(tabs.SelectedTab!, box => box.AccessibleName == "本文").Text, "Reopen text");
        using var bitmap = new Bitmap(80, 40);
        Clipboard.SetImage(bitmap);
        Click(window, "クリップボードから追加");
        CloseCurrent();
        window.Reopen();
        Equal(bitmap.Size, Find<PictureBox>(tabs.SelectedTab!).Image!.Size, "Reopen unsaved image");
        Clipboard.SetText("sentinel");
        window.WorkspaceKey(Keys.Control | Keys.Shift | Keys.Enter);
        using (var copy = Clipboard.GetImage())
            Equal(bitmap.Size, copy!.Size, "Copy before returning");
        Equal(FormWindowState.Minimized, window.WindowState, "Reopened tab without a source minimizes");
        window.Close();

        var path = Path.Combine(Path.GetTempPath(), $"clipai-{Guid.NewGuid():N}.ini");
        try
        {
            var settings = new AppSettings() { Wrap = true, LineNumbers = true, Points = 15, TabColumns = 8, BodyFont = "Segoe UI", SavedInstruction = "a=b\\c\r\n二番目=2\r\n#3" };
            (settings with { Wrap = false, LineNumbers = false, Points = 10 }).Save(path);
            Equal(false, AppSettings.Load(path)!.Wrap, "Respect explicit no wrap");
            Equal(false, AppSettings.Load(path)!.LineNumbers, "Respect explicit hidden gutter");
            settings.Save(path);
            Equal(settings, AppSettings.Load(path)!, "INI includes display options and multiple instructions");
        }
        finally { File.Delete(path); }

        void Choose(Keys shortcut, string query)
        {
            window.BeginInvoke((Action)(() =>
            {
                var dialog = Application.OpenForms.Cast<Form>().Single(form => form.Text == "タブ検索");
                Find<TextBox>(dialog).Text = query;
                Equal(1, Find<ListBox>(dialog).Items.Count, "Filtered command");
                dialog.DialogResult = DialogResult.OK;
            }));
            window.WorkspaceKey(shortcut);
        }

        void CloseCurrent()
        {
            var bounds = ((EditorTabs)tabs).CloseBounds(tabs.SelectedIndex);
            SendMessage(tabs.Handle, 0x0201, IntPtr.Zero, (IntPtr)(bounds.Left + 2 | ((bounds.Top + 2) << 16)));
            Application.DoEvents();
        }
    }

    private static void CheckClipboardTextFallback()
    {
        Clipboard.SetText("既存の本文");
        using var window = new PreviewForm();
        window.Show();
        Application.DoEvents();
        var tabs = Find<TabControl>(window);

        using var invalidPng = new MemoryStream([1, 2, 3, 4]);
        var data = new DataObject();
        data.SetData("PNG", autoConvert: false, invalidPng);
        data.SetText("PNGと一緒にコピーした本文", TextDataFormat.UnicodeText);
        Clipboard.SetDataObject(data, copy: true);
        using var published = Clipboard.GetDataObject()?.GetData("PNG", autoConvert: false) as Stream;
        Equal(true, published is not null, "Invalid PNG fixture is published alongside text");

        Click(window, "クリップボードから追加");
        Equal(2, tabs.TabCount, "Clipboard text opens a new tab when PNG decoding fails");
        Equal("PNGと一緒にコピーした本文", Find<TextBox>(tabs.SelectedTab!, box => box.AccessibleName == "本文").Text,
            "Fallback keeps the copied text");
        Equal("PNGと一緒にコピーした本文", Clipboard.GetText(), "Import preserves the clipboard contents");
        window.Close();
    }

    private static void CheckLlmRouting()
    {
        using var client = new HttpClient(new PatchResponseHandler());
        var settings = new LlmSettings(LlmProvider.OpenRouter, "https://example.invalid/api/v1/responses", "test/model", "test-key");
        using var questions = new HttpClient(new AnswerHandler());
        var metrics = RequestUsage.Start();
        var answer = Task.Run(() => PatchAgent.EditAsync("選択", "質問", settings, CancellationToken.None, questions, question: true))
            .GetAwaiter().GetResult();
        metrics.Stop();
        Equal("回答", answer, "Answer without patch");
        Equal(true, metrics.Summary.Contains("17 tokens", StringComparison.Ordinal), "Reported token usage");
        var edited = Task.Run(() => PatchAgent.EditAsync("原文", "編集", settings, CancellationToken.None, client))
            .GetAwaiter().GetResult();
        Equal("完了", edited, "Configured provider applied its V4A edit");

        using var mixedClient = new HttpClient(new PatchResponseHandler(mixedFailure: true));
        try
        {
            Task.Run(() => PatchAgent.EditAsync("原文", "編集", settings, CancellationToken.None, mixedClient))
                .GetAwaiter().GetResult();
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("V4A context did not match", StringComparison.Ordinal))
        {
            return;
        }
        throw new InvalidOperationException("An unresolved patch failure allowed a partial edit to be returned.");
    }

    private sealed class AnswerHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Equal(false, body.RootElement.TryGetProperty("tools", out _), "Questions cannot edit");
            Equal(false, body.RootElement.GetProperty("store").GetBoolean(), "Disable response storage");
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"status":"completed","usage":{"total_tokens":17},"output":[{"type":"message","content":[{"type":"output_text","text":"回答"}]}]}
                    """)
            };
        }
    }

    private sealed class PatchResponseHandler(bool mixedFailure = false) : HttpMessageHandler
    {
        private int calls;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Equal("https://example.invalid/api/v1/responses", request.RequestUri?.AbsoluteUri, "Configured API URL");
            Equal("Bearer test-key", request.Headers.Authorization?.ToString(), "Configured API key");
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Equal("test/model", body.RootElement.GetProperty("model").GetString(), "Configured model");
            Equal("openrouter:apply_patch", body.RootElement.GetProperty("tools")[0].GetProperty("type").GetString(), "OpenRouter tool name");
            var input = body.RootElement.GetProperty("input");
            calls++;
            if (calls == 2)
            {
                Equal(mixedFailure ? 5 : 3, input.GetArrayLength(), "Stateless replay contains original, calls and outputs");
                var last = input[input.GetArrayLength() - 1];
                Equal("apply_patch_call_output", last.GetProperty("type").GetString(), "Patch result sent back");
                Equal("completed", last.GetProperty("status").GetString(), "Patch applied successfully");
                if (mixedFailure)
                    Equal("failed", input[3].GetProperty("status").GetString(), "First patch failure was reported");
            }

            var response = calls == 1 && mixedFailure
                ? """
                    {"id":"first","status":"completed","output":[
                      {"type":"apply_patch_call","call_id":"bad","operation":
                        {"type":"update_file","path":"clipboard.txt","diff":"@@\n-存在しない行\n+誤った編集"}},
                      {"type":"apply_patch_call","call_id":"good","operation":
                        {"type":"update_file","path":"clipboard.txt","diff":"@@\n-原文\n+完了"}}]}
                    """
                : calls == 1
                ? """
                    {"id":"first","status":"completed","output":[
                      {"type":"apply_patch_call","call_id":"patch","operation":
                        {"type":"update_file","path":"clipboard.txt","diff":"@@\n-原文\n+完了"}}]}
                    """
                : """{"id":"second","status":"completed","output":[]}""";
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(response) };
        }
    }

    private static void CheckShortcutActivation()
    {
        var directory = Directory.CreateTempSubdirectory("clipai-shortcut-");
        var instance = $"ClipAI.GuiChecks.{Guid.NewGuid():N}";
        try
        {
            var appHost = Path.ChangeExtension(typeof(Program).Assembly.Location, ".exe");
            var shortcut = ClipboardActivation.InstallShortcut(directory.FullName, appHost);
            Equal(true, File.Exists(shortcut), "Windows shortcut was saved");
            var quickShortcut = ClipboardActivation.InstallShortcut(directory.FullName, appHost, true);
            Equal(true, quickShortcut != shortcut && File.Exists(quickShortcut), "Independent quick shortcut");

            using (var store = new WorkspaceStore(directory.FullName))
                store.Save(new WorkspaceSnapshot(0, 2, [new WorkspaceItem("テキスト 1", "保存済み", "", "", false, null)],
                    DarkMode: true));

            Clipboard.SetText("ショートカットで追加");
            using var first = StartChild("--run-shortcut-instance", directory.FullName, instance);
            try
            {
                var cold = WaitForTabs(directory.FullName, first, 2);
                Equal("保存済み", cold.Items[0].Source, "Cold import preserves restored tabs");
                Equal("ショートカットで追加", cold.Items[1].Source, "Cold import captures clipboard text");
                Equal(1, cold.SelectedIndex, "Cold import selects the new tab");
                Equal(true, AppSettings.Load(Path.Combine(directory.FullName, AppSettings.FileName))?.DarkMode ?? false,
                    "Legacy workspace appearance was migrated to INI");

                using var image = new Bitmap(8, 6);
                Clipboard.SetImage(image);
                using var repeated = StartChild("--run-shortcut-instance", directory.FullName, instance);
                try
                {
                    Equal(true, repeated.WaitForExit(10_000), "Secondary launch hands off and exits");
                    Equal(0, repeated.ExitCode, "Secondary launch completed successfully");
                    var warm = WaitForTabs(directory.FullName, first, 3);
                    Equal(true, warm.Items[2].ImageId.HasValue, "Existing window imports the image");
                    Equal(2, warm.SelectedIndex, "Existing window selects the new image tab");
                    ClipboardActivation.ForwardImport(instance, true);
                    var compact = WaitForTabs(directory.FullName, first, 4);
                    Equal(true, compact.Items[3].ImageId.HasValue, "Quick request uses running window");
                }
                finally
                {
                    if (!repeated.HasExited)
                    {
                        repeated.Kill();
                        repeated.WaitForExit();
                    }
                }
            }
            finally
            {
                if (!first.HasExited)
                {
                    first.Kill();
                    first.WaitForExit();
                }
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static WorkspaceSnapshot WaitForTabs(string directory, Process process, int count)
    {
        var timer = Stopwatch.StartNew();
        var path = Path.Combine(directory, WorkspaceStore.SnapshotFileName);
        while (!process.HasExited && timer.Elapsed < TimeSpan.FromSeconds(15))
        {
            try
            {
                using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var snapshot = JsonSerializer.Deserialize<WorkspaceSnapshot>(file);
                if (snapshot?.Items.Count == count)
                    return snapshot;
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33 && timer.Elapsed < TimeSpan.FromSeconds(14))
            {
                // File.Replace in the child process can briefly lock the old snapshot.
                // Retry only sharing/lock violations; invalid data and other failures propagate.
            }
            catch (FileNotFoundException) when (timer.Elapsed < TimeSpan.FromSeconds(14))
            {
                // Atomic replacement briefly removes the destination before the new snapshot is visible.
            }
            Thread.Sleep(25);
        }
        throw new InvalidOperationException($"The ClipAI window did not save {count} tabs.");
    }

    private static void CheckBackgroundWorkspaceSave()
    {
        var directory = Directory.CreateTempSubdirectory("clipai-background-save-");
        try
        {
            using var started = new ManualResetEventSlim();
            using var releaseWriter = new ManualResetEventSlim();
            var writes = 0;
            Clipboard.SetText("保存の原文");
            using (var window = new PreviewForm(workspaceDirectory: directory.FullName, beforeWorkspaceSave: () =>
            {
                if (Interlocked.Increment(ref writes) != 1)
                    return;

                started.Set();
                if (!releaseWriter.Wait(TimeSpan.FromSeconds(10)))
                    throw new IOException("The test could not resume the workspace writer.");
            }))
            {
                try
                {
                    window.Show();
                    Application.DoEvents();
                    var tabs = Find<TabControl>(window);
                    var textTab = tabs.SelectedTab!;
                    using (var image = new Bitmap(3840, 2160))
                    {
                        image.SetPixel(3, 4, Color.DarkOrange);
                        Clipboard.SetImage(image);
                        Click(window, "クリップボードから追加");
                    }

                    WaitForUi(() => started.IsSet);
                    var editor = Find<TextBox>(textTab, box => box.AccessibleName == "本文");
                    tabs.SelectedTab = textTab;
                    PasteResult(editor, "保存処理中の編集");
                    Equal(1, Volatile.Read(ref writes), "Only one writer is active");
                    releaseWriter.Set();

                    var path = Path.Combine(directory.FullName, WorkspaceStore.SnapshotFileName);
                    WaitForUi(() =>
                    {
                        if (!File.Exists(path))
                            return false;
                        using var snapshotFile = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        var snapshot = JsonSerializer.Deserialize<WorkspaceSnapshot>(snapshotFile);
                        return snapshot?.Items[0].Result == "保存処理中の編集";
                    });

                    PasteResult(editor, "閉じる直前の編集");
                    window.Close();
                }
                finally
                {
                    releaseWriter.Set();
                }
            }

            using var store = new WorkspaceStore(directory.FullName);
            var saved = store.Load() ?? throw new InvalidOperationException("Missing saved workspace.");
            Equal("閉じる直前の編集", saved.Items[0].Result, "Normal close commits the latest draft");
            using var restored = store.LoadImage(saved.Items[1].ImageId!.Value);
            Equal(new Size(3840, 2160), restored.Size, "Large screenshot retains its original size");
            Equal(Color.DarkOrange.ToArgb(), restored.GetPixel(3, 4).ToArgb(), "Saved image preserves its pixels");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void CheckTransientWorkspaceSaveFailure()
    {
        var directory = Directory.CreateTempSubdirectory("clipai-save-retry-");
        try
        {
            var path = Path.Combine(directory.FullName, WorkspaceStore.SnapshotFileName);
            using (var store = new WorkspaceStore(directory.FullName))
                store.Save(new WorkspaceSnapshot(0, 2,
                    [new WorkspaceItem("テキスト 1", "原文", "", "保存済みの本文", true, null)]));

            var writes = 0;
            using var window = new PreviewForm(workspaceDirectory: directory.FullName, beforeWorkspaceSave: () =>
            {
                if (Interlocked.Increment(ref writes) == 1)
                    throw new IOException("Temporary write failure before replacing the old snapshot.");
            });
            window.Show();
            Application.DoEvents();
            var editor = Find<TextBox>(window, box => box.AccessibleName == "本文");
            PasteResult(editor, "再試行した本文");

            WaitForUi(() => Descendants(window).OfType<Label>()
                .Any(label => label.Visible && label.Text == "作業を自動保存できませんでした。"));
            using (var snapshotFile = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                Equal("保存済みの本文", JsonSerializer.Deserialize<WorkspaceSnapshot>(snapshotFile)?.Items[0].Result,
                    "Failed save preserves the existing snapshot");

            WaitForUi(() =>
            {
                using var snapshotFile = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return JsonSerializer.Deserialize<WorkspaceSnapshot>(snapshotFile)?.Items[0].Result == "再試行した本文";
            });
            WaitForUi(() => !Descendants(window).OfType<Label>()
                .Any(label => label.Visible && label.Text == "作業を自動保存できませんでした。"));
            Equal(2, Volatile.Read(ref writes), "The retry saves without another edit or closing the window");
            window.Close();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void CheckCloseAfterWorkspaceSaveFailure()
    {
        var directory = Directory.CreateTempSubdirectory("clipai-close-save-");
        try
        {
            using (var store = new WorkspaceStore(directory.FullName))
                store.Save(new WorkspaceSnapshot(0, 2,
                    [new WorkspaceItem("テキスト 1", "原文", "", "保存済み", true, null)]));

            var fail = 1;
            var confirmations = 0;
            using var window = new PreviewForm(workspaceDirectory: directory.FullName, beforeWorkspaceSave: () =>
            {
                if (Volatile.Read(ref fail) != 0)
                    throw new IOException("Temporary write failure during close.");
            }, confirmCloseWithoutSave: () =>
            {
                confirmations++;
                return false;
            });
            window.Show();
            Application.DoEvents();
            var editor = Find<TextBox>(window, box => box.AccessibleName == "本文");
            PasteResult(editor, "閉じる直前の本文");
            window.Close();
            Equal(1, confirmations, "A failed flush requires confirmation");
            Equal(true, window.Visible, "Declining to discard leaves the window open");
            Equal("閉じる直前の本文", editor.Text, "Failed close preserves the draft");
            var path = Path.Combine(directory.FullName, WorkspaceStore.SnapshotFileName);
            Equal("保存済み", JsonSerializer.Deserialize<WorkspaceSnapshot>(File.ReadAllText(path))?.Items[0].Result,
                "Failed close preserves the last committed snapshot");

            Volatile.Write(ref fail, 0);
            window.Close();
            Equal(false, window.Visible, "Closing succeeds when the workspace can be saved");
            Equal(1, confirmations, "Successful close has no confirmation");
            Equal("閉じる直前の本文", JsonSerializer.Deserialize<WorkspaceSnapshot>(File.ReadAllText(path))?.Items[0].Result,
                "The next close commits the retained draft");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void CheckUnopenedImageSurvivesAutosave()
    {
        var directory = Directory.CreateTempSubdirectory("clipai-lazy-image-");
        try
        {
            var imageId = Guid.NewGuid();
            using (var seeded = new WorkspaceStore(directory.FullName))
            using (var screenshot = new Bitmap(3840, 2160))
            {
                screenshot.SetPixel(3, 4, Color.DarkOrange);
                seeded.SaveImage(imageId, screenshot);
                seeded.Save(new WorkspaceSnapshot(0, 3,
                [
                    new WorkspaceItem("テキスト 1", "原文", "", "", false, null),
                    new WorkspaceItem("画像 2", null, "", "", false, imageId)
                ]));
            }

            using (var window = new PreviewForm(workspaceDirectory: directory.FullName))
            {
                window.Show();
                Application.DoEvents();
                var tabs = Find<TabControl>(window);
                Equal(2, tabs.TabCount, "Original tab order restored");
                Equal(0, tabs.TabPages[1].Controls.Count, "Inactive 4K image has no preview allocated");
                PasteResult(Find<TextBox>(tabs.TabPages[0], box => box.AccessibleName == "本文"), "新しい下書き");
                window.Close();
            }

            using var reopened = new WorkspaceStore(directory.FullName);
            var snapshot = reopened.Load() ?? throw new InvalidOperationException("Workspace was not saved.");
            Equal("新しい下書き", snapshot.Items[0].Result, "Text changes are saved");
            Equal<Guid?>(imageId, snapshot.Items[1].ImageId, "Unopened image ID stays in the snapshot");
            using var image = reopened.LoadImage(imageId);
            Equal(new Size(3840, 2160), image.Size, "Image dimensions preserved");
            Equal(Color.DarkOrange.ToArgb(), image.GetPixel(3, 4).ToArgb(), "Unopened image data preserved");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void CheckSavedImageLoadRetry()
    {
        var directory = Directory.CreateTempSubdirectory("clipai-image-load-retry-");
        try
        {
            var imageId = Guid.NewGuid();
            using (var store = new WorkspaceStore(directory.FullName))
                store.Save(new WorkspaceSnapshot(0, 2,
                    [new WorkspaceItem("画像 1", null, "", "", false, imageId)]));

            using var window = new PreviewForm(workspaceDirectory: directory.FullName);
            window.Show();
            var tabs = Find<TabControl>(window);
            WaitForUi(() => Descendants(window).OfType<Button>().Any(button => button.Text == "画像を再読み込み"));
            var imageTab = tabs.SelectedTab!;
            Equal(1, tabs.TabCount, "A failed load keeps the image tab");

            using (var bitmap = new Bitmap(7, 5))
            {
                bitmap.SetPixel(3, 2, Color.DarkOrange);
                bitmap.Save(Path.Combine(directory.FullName, $"{imageId:N}.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            var retry = Find<Button>(imageTab, button => button.Text == "画像を再読み込み");
            retry.PerformClick();
            WaitForUi(() => Descendants(imageTab).OfType<PictureBox>().Any(box => box.Image is not null));
            Equal(imageTab, tabs.SelectedTab, "Retry uses the original tab");
            Equal(1, tabs.TabCount, "Retry does not create another tab");
            Click(imageTab, "画像をコピー");
            using var copied = Clipboard.GetImage() ?? throw new InvalidOperationException("Restored image was not copied.");
            using var pixels = new Bitmap(copied);
            Equal(new Size(7, 5), pixels.Size, "Retry preserves the image dimensions");
            Equal(Color.DarkOrange.ToArgb(), pixels.GetPixel(3, 2).ToArgb(), "Retry preserves the original pixels");
            window.Close();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void CheckRecoveryAfterKill()
    {
        var directory = Directory.CreateTempSubdirectory("clipai-recovery-");
        try
        {
            using (var seed = StartChild("--seed-recovery", directory.FullName))
            {
                try
                {
                    var deadline = Stopwatch.StartNew();
                    while (!File.Exists(Path.Combine(directory.FullName, "ready")))
                    {
                        if (seed.HasExited || deadline.Elapsed > TimeSpan.FromSeconds(20))
                            throw new InvalidOperationException("The running GUI did not finish autosaving.");
                        Thread.Sleep(20);
                    }
                    Equal(false, seed.HasExited, "The application was running before forced termination");
                }
                finally
                {
                    if (!seed.HasExited)
                        seed.Kill();
                    if (!seed.WaitForExit(10_000))
                        throw new InvalidOperationException("The workspace process did not terminate.");
                }
            }

            // A partially written staging file must never be loaded as the workspace.
            File.WriteAllText(Path.Combine(directory.FullName, WorkspaceStore.SnapshotFileName + ".tmp"), "{");
            using var restored = StartChild("--check-recovery", directory.FullName);
            if (!restored.WaitForExit(20_000))
            {
                restored.Kill();
                restored.WaitForExit();
                throw new InvalidOperationException("The reopened GUI did not finish restoring.");
            }
            Equal(0, restored.ExitCode, "Reopened GUI verified its recovered workspace");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void CaptureDiffScreenshot(string path)
    {
        var directory = Directory.CreateTempSubdirectory("clipai-diff-capture-");
        try
        {
            new AppSettings(DarkMode: true) { Scheme = "Monokai", Wrap = true, LineNumbers = true, Points = 12 }
                .Save(Path.Combine(directory.FullName, AppSettings.FileName));
            Clipboard.SetText("""
                打ち合わせメモ　12月16日

                次回のリリースに向けて、以下の項目を確認します。

                ・Windows 11 での起動時間
                ・スクリーンショットの取り込みと再コピー
                ・校正後の文章と原文の比較

                確認結果は金曜日までにチームへ共有してください。
                """);
            using var window = new PreviewForm(workspaceDirectory: directory.FullName);
            window.StartPosition = FormStartPosition.Manual;
            window.Location = new Point(40, 40);
            window.Size = new Size(1280, 760);
            window.Show();
            Application.DoEvents();

            var tab = Find<TabControl>(window).SelectedTab!;
            var body = Find<TextBox>(tab, box => box.AccessibleName == "本文");
            PasteResult(body, """
                打ち合わせメモ　12月16日

                次回のリリースに向けて、以下の項目を確認します。

                ・Windows 11 での起動速度を計測
                ・スクリーンショットの取り込みと再コピー
                ・校正後の文章を原文と比較

                確認結果は金曜日までにチームへ共有します。
                """);
            Click(tab, "差分を表示");
            window.Activate();
            window.BringToFront();
            Application.DoEvents();
            Thread.Sleep(300);

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            using var bitmap = new Bitmap(window.Width, window.Height);
            using (var graphics = Graphics.FromImage(bitmap))
                graphics.CopyFromScreen(window.Left, window.Top, 0, 0, bitmap.Size);
            bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            if (new FileInfo(path).Length == 0)
                throw new InvalidOperationException("Diff screenshot is empty.");
            window.Close();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static Process StartChild(string scenario, string directory, string? instance = null)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Missing test executable path.");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add(scenario);
        start.ArgumentList.Add(directory);
        if (instance is not null)
            start.ArgumentList.Add(instance);
        return Process.Start(start) ?? throw new InvalidOperationException("Could not start recovery test.");
    }

    private static void SeedRecovery(string directory)
    {
        Clipboard.SetText("復元する原文");
        using var window = new PreviewForm((text, instruction, token) => Task.FromResult("AIの保存版"), workspaceDirectory: directory);
        using var checkSaved = new System.Windows.Forms.Timer { Interval = 50 };
        window.Shown += (_, _) =>
        {
            var tabs = Find<TabControl>(window);
            EditSettings(window, dialog =>
            {
                Find<CheckBox>(dialog, box => box.Text == "ダークモード").Checked = true;
                Find<ComboBox>(dialog, box => box.Items.Contains("OpenRouter")).SelectedIndex = (int)LlmProvider.OpenRouter;
                Find<TextBox>(dialog, box => box.AccessibleName == "API URL").Text = "https://example.invalid/api/v1/responses";
                Find<TextBox>(dialog, box => box.AccessibleName == "モデル").Text = "test/model";
                Find<TextBox>(dialog, box => box.AccessibleName == "APIキー").Text = "gui-check-secret";
                Find<TextBox>(dialog, box => box.AccessibleName == "定型指示").Text = "短くする = テスト";
            }, accept: true);
            var textTab = tabs.SelectedTab!;
            Find<TextBox>(textTab, box => box.AccessibleName == "AIへの指示").Text = "復元する指示\r\n2行目";
            Click(textTab, "AI編集");
            WaitForUi(() => Find<TextBox>(textTab, box => box.AccessibleName == "本文").Text == "AIの保存版");
            Click(textTab, "AI候補を採用");
            PasteResult(Find<TextBox>(textTab, box => box.AccessibleName == "本文"), "途中の結果");
            using var image = new Bitmap(11, 7);
            image.SetPixel(2, 4, Color.DarkOrange);
            Clipboard.SetImage(image);
            Click(window, "クリップボードから追加");
            tabs.SelectedTab = textTab;
            checkSaved.Start();
        };
        checkSaved.Tick += (_, _) =>
        {
            var path = Path.Combine(directory, WorkspaceStore.SnapshotFileName);
            if (!File.Exists(path))
                return;

            WorkspaceSnapshot? snapshot;
            try
            {
                using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                snapshot = JsonSerializer.Deserialize<WorkspaceSnapshot>(file);
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33)
            {
                // File.Replace can briefly lock the old snapshot. The timer will retry.
                return;
            }
            if (snapshot is { SelectedIndex: 0, Items.Count: 2 } && snapshot.Items[0].Result == "途中の結果")
            {
                checkSaved.Stop();
                File.WriteAllText(Path.Combine(directory, "ready"), "saved");
            }
        };
        Application.Run(window);
    }

    private static void CheckRestoredWorkspace(string directory)
    {
        Clipboard.SetText("再起動時のクリップボード");
        using var window = new PreviewForm(workspaceDirectory: directory);
        window.Show();
        Application.DoEvents();
        var tabs = Find<TabControl>(window);
        Equal(2, tabs.TabCount, "Only saved tabs are restored");
        Equal(0, tabs.SelectedIndex, "Previously selected tab");
        Equal(true, window.DarkMode, "Restored dark mode preference");
        var settings = AppSettings.Load(Path.Combine(directory, AppSettings.FileName));
        Equal(true, settings?.DarkMode ?? false, "Restored appearance came from the INI");
        Equal(new LlmSettings(LlmProvider.OpenRouter, "https://example.invalid/api/v1/responses", "test/model", "gui-check-secret"),
            settings?.Llm, "Provider, URL, model and DPAPI key survive restart");
        Equal("短くする = テスト", settings?.SavedInstruction, "Saved instruction survives restart");
        var ini = File.ReadAllText(Path.Combine(directory, AppSettings.FileName));
        Equal(false, ini.Contains("gui-check-secret", StringComparison.Ordinal), "The INI never contains the plaintext API key");
        var textTab = tabs.TabPages[0];
        var windowSnapshot = JsonSerializer.Deserialize<WorkspaceSnapshot>(File.ReadAllText(Path.Combine(directory, WorkspaceStore.SnapshotFileName)))!;
        Equal("復元する原文", windowSnapshot.Items[0].Source, "Restored original retained for diff and history");
        Equal("復元する指示\r\n2行目", Find<TextBox>(textTab, box => box.AccessibleName == "AIへの指示").Text, "Restored instruction");
        Equal("途中の結果", Find<TextBox>(textTab, box => box.AccessibleName == "本文").Text, "Restored draft result");
        Equal("AIの保存版", windowSnapshot.Items[0].AiVersions?.Single().Text, "AI version survives forced exit");
        Equal(true, FindAction(textTab, "結果をコピー").Enabled, "Restored result is usable");
        Equal("再起動時のクリップボード", Clipboard.GetText(), "Restore does not overwrite clipboard");

        var imageTab = tabs.TabPages[1];
        Equal(0, imageTab.Controls.Count, "Inactive image is not decoded at startup");
        tabs.SelectedIndex = 1;
        WaitForUi(() => Descendants(imageTab).OfType<PictureBox>().Any(box => box.Image is not null));
        Equal(new Size(11, 7), Find<PictureBox>(imageTab).Image?.Size ?? Size.Empty, "Restored image dimensions");
        Click(imageTab, "画像をコピー");
        using var restoredImage = Clipboard.GetImage() ?? throw new InvalidOperationException("No restored image was copied.");
        using var pixels = new Bitmap(restoredImage);
        Equal(Color.DarkOrange.ToArgb(), pixels.GetPixel(2, 4).ToArgb(), "Restored image pixel");
        window.Close();
    }

    private static void CheckImageRoundTrip(PreviewForm window, TabControl tabs)
    {
        using var screenshot = new Bitmap(13, 9);
        screenshot.SetPixel(4, 3, Color.CornflowerBlue);
        Clipboard.SetImage(screenshot);
        Click(window, "クリップボードから追加");

        Equal(2, tabs.TabCount, "Image imported into its own tab");
        Equal(tabs.GetTabRect(0).Size, tabs.GetTabRect(1).Size, "Fixed tab dimensions");
        var imageTab = tabs.SelectedTab!;
        CheckToolbarPosition(FindAction(imageTab, "画像をコピー"), tabs);
        Equal(0, CountVisibleActions(window, "AI編集"), "Text actions are hidden on the image tab");
        var preview = Find<PictureBox>(imageTab);
        Equal(PictureBoxSizeMode.Zoom, preview.SizeMode, "Image zoom mode");
        Equal(screenshot.Size, preview.Image?.Size ?? Size.Empty, "Preview image size");

        Clipboard.SetText("clipboard replaced after image import");
        Click(imageTab, "画像をコピー");
        using var copied = Clipboard.GetImage() ?? throw new InvalidOperationException("The clipboard contains no copied image.");
        Equal(screenshot.Size, copied.Size, "Copied image size");
        using var copiedBitmap = new Bitmap(copied);
        Equal(screenshot.GetPixel(4, 3).ToArgb(), copiedBitmap.GetPixel(4, 3).ToArgb(), "Copied image pixel");
    }

    private static void CheckDiff(PreviewForm window, TabPage tab)
    {
        var editor = Find<TextBox>(tab, box => box.AccessibleName == "本文");
        editor.Select(0, 2);
        Click(tab, "差分を表示");
        var diff = Find<RichTextBox>(tab);
        Equal(true, diff.Visible && diff.ReadOnly && editor.Visible && editor.ReadOnly && diff.PointToScreen(Point.Empty).X >= editor.PointToScreen(new Point(editor.Width, 0)).X, "Read-only comparison beside body");
        var originalSize = window.Size;
        window.Width = window.MinimumSize.Width;
        Application.DoEvents();
        Equal(true, editor.Width * 96 / window.DeviceDpi >= 260, "Narrow diff keeps source readable");
        Equal(true, diff.Parent!.Width <= diff.Parent.Parent!.ClientSize.Width * 42 / 100,
            "Narrow diff yields space to source");
        window.Size = originalSize;
        Application.DoEvents();
        Equal(false, FindAction(window, "AI編集").Enabled, "No AI edits in comparison");
        var removed = diff.Text.IndexOf("- 元の文章", StringComparison.Ordinal);
        var added = diff.Text.IndexOf("+ 手入力2", StringComparison.Ordinal);
        Equal(true, removed >= 0 && added >= 0, "Diff includes removed and added lines");
        diff.Select(removed, 1);
        Equal(Color.MistyRose.ToArgb(), diff.SelectionBackColor.ToArgb(), "Removed line color");
        diff.Select(added, 1);
        Equal(Color.Honeydew.ToArgb(), diff.SelectionBackColor.ToArgb(), "Added line color");
        Click(tab, "結果をコピー");
        Equal("手入力2", Clipboard.GetText(), "Copy excludes diff markers");
        Equal(true, Find<TextItemView>(tab).HandleShortcut(Keys.Escape), "Escape closes comparison");
        Equal(true, editor.Visible && diff.IsDisposed, "Editor restored and comparison released");
        Equal(2, editor.SelectionLength, "Selection retained");
        editor.Select(0, 0);
    }

    private static void PasteResult(TextBox editor, string value)
    {
        editor.Focus();
        editor.SelectAll();
        Clipboard.SetText(value);
        editor.Paste();
        Application.DoEvents();
        Equal(value, editor.Text, "Pasted result text");
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", EntryPoint = "FindWindowW", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string className, string windowName);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private static void MenuClick(Form window, string group, string caption)
    {
        var bar = window.MainMenuStrip!;
        var top = bar.Items.OfType<ToolStripMenuItem>().Single(item => item.Text!.StartsWith(group, StringComparison.Ordinal));
        top.ShowDropDown();
        var command = top.DropDownItems.OfType<ToolStripMenuItem>().Single(item => item.Text!.StartsWith(caption, StringComparison.Ordinal));
        Equal(true, command.Enabled, caption);
        top.HideDropDown();
        command.PerformClick();
        Application.DoEvents();
    }

    private static void Click(Control root, string caption)
    {
        if (caption is "Markdown化" or "Markdownプレビュー")
        {
            MenuClick(root.FindForm()!, caption == "Markdown化" ? "AI" : "表示", caption);
            return;
        }
        var button = FindAction(root, caption);
        Equal(true, button.Enabled && button.Visible, $"Button can be clicked: {caption}");
        button.PerformClick();
        Application.DoEvents();
    }

    private static Button FindAction(Control root, string caption) =>
        Find<Button>(root is TabPage ? root.FindForm()! : root, item =>
            (item.AccessibleName ?? item.Text) == caption &&
            (item.Visible || (root is TabPage && root.Contains(item))));

    private static int CountVisibleActions(Control root, string caption) =>
        Descendants(root).OfType<Button>().Count(button => button.Visible && button.AccessibleName == caption);

    private static void CheckToolbarPosition(Button action, TabControl tabs)
    {
        Equal(true, action.Visible, "Selected tab action is visible");
        var actionBottom = action.PointToScreen(new Point(0, action.Height)).Y;
        Equal(true, actionBottom <= tabs.PointToScreen(Point.Empty).Y, "Toolbar sits above the tab headers");
    }

    private static T Find<T>(Control root, Func<T, bool>? predicate = null) where T : Control
        => Descendants(root).OfType<T>().Single(control => predicate is null || predicate(control));

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var descendant in Descendants(child))
                yield return descendant;
        }
    }

    private static void Equal<T>(T expected, T actual, string description)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{description}: expected [{expected}], got [{actual}].");
    }
}
