using System.Runtime.InteropServices;

internal sealed partial class TextItemView : UserControl
{
    private const string ProofreadInstruction = "誤字・脱字だけを修正してください。言い回し、書式、改行、意味は保ってください。修正が不要なら変更を加えないでください。";

    private const string MarkdownInstruction = "内容と言語を保ったままMarkdownに整形してください。必要に応じて見出し、箇条書き、引用、コードブロック、表を使ってください。事実を追加せず、変換結果を外側のコードフェンスで囲まないでください。";

    private readonly string original;
    internal bool Processing => activeRequest is not null;
    private readonly Panel canvas = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private RichTextBox? difference;
    private readonly Label target = new() { AutoSize = true, AccessibleName = "AI送信対象", Margin = new Padding(3, 4, 6, 0) };
    private readonly ScopeEditor result = new() { Multiline = true, AcceptsReturn = true, AcceptsTab = true, HideSelection = false, AccessibleName = "本文" };
    private readonly TextBox instruction = new()
    {
        Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, AccessibleName = "AIへの指示"
    };
    private readonly IconButton edit = new IconButton("\uE724", "AI編集") { AccessibleDescription = "Ctrl+Enterで実行" };
    private readonly IconButton runSavedInstruction = new IconButton("\uE734", "定型指示で編集") { Visible = false };

    private readonly IconButton proofread = new IconButton("\uE73E", "誤字・脱字を修正");
    private readonly Button cancel = new IconButton("\uE71A", "処理を中止") { Visible = false };
    private readonly Button undo = new IconButton("\uE7A7", "元に戻す") { Enabled = false };
    private readonly Button redo = new IconButton("\uE7A6", "やり直す") { Enabled = false };
    private readonly IconButton compare = new IconButton("\uE8AB", "差分を表示") { Enabled = false };
    private readonly IconButton copy = new IconButton("\uE8C8", "結果をコピー") { Enabled = false };
    private readonly IconButton versions = new IconButton("\uE81C", "AI編集のバージョン") { Enabled = false };
    private readonly IconButton acceptSuggestion = new IconButton("\uE73E", "AI候補を採用") { Visible = false };
    private readonly IconButton acceptCopyReturn = new IconButton("\uE8A7", "採用してコピーして戻る") { Visible = false };
    private readonly IconButton rejectSuggestion = new IconButton("\uE711", "AI候補を破棄") { Visible = false };
    private sealed record PendingSuggestion(string Before, string Instruction, int SelectionStart, int SelectionLength,
        CompletionAction Completion, string Warning, bool Local);
    private PendingSuggestion? suggestion;
    private bool previewingSuggestion;
    private Panel? revisionPane;
    private AiVersion[]? aiVersions;
    private readonly Label status = new() { AutoSize = true, Margin = new Padding(8, 8, 0, 0) };
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? activeRequest;
    private readonly TextEditHistory history;
    private readonly Func<string, string, CancellationToken, Task<string>> editText;
    private bool restoringResult;
    private bool pendingManualEdit;

    public event Action? WorkspaceChanged;
    public event Action? BodyChanged;
    internal FlowLayoutPanel ActionBar { get; } = new()
    {
        AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(8, 0, 0, 0)
    };

    public WorkspaceItem CaptureWorkspaceItem(string title) =>
        new(title, original, instruction.Text, suggestion?.Before ?? result.Text, true, null, aiVersions);

    public TextItemView(string clipboardText, Func<string, string, CancellationToken, Task<string>> editText,
        WorkspaceItem? restored = null)
    {
        this.editText = editText;
        original = clipboardText;
        aiVersions = restored?.AiVersions;
        var initialText = restored is { HasResult: true } ? restored.Result : original;
        history = new TextEditHistory(new TextEditState(initialText, true));
        Dock = DockStyle.Fill;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = Padding.Empty, ColumnCount = 1 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var promptRow = new RowStyle(SizeType.Absolute, 44);
        layout.RowStyles.Add(promptRow);
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        if (!SystemInformation.HighContrast)
            result.BorderStyle = instruction.BorderStyle = BorderStyle.None;
        result.Dock = DockStyle.Fill;
        result.Font = WindowAppearance.BodyFont;
        instruction.Font = WindowAppearance.UiFont;
        result.ScrollBars = ScrollBars.Both;
        result.WordWrap = false;
        result.HandleCreated += (_, _) => ApplyTabWidth();
        result.MouseWheel += (_, e) =>
        {
            if (!ModifierKeys.HasFlag(Keys.Control)) return;
            if (e is HandledMouseEventArgs args) args.Handled = true;
            ChangeFont(result.Font.Name, result.Font.SizeInPoints + Math.Sign(e.Delta));
        };
        result.Text = initialText;
        canvas.Controls.Add(result);
        layout.Controls.Add(canvas, 0, 0);
        result.ScopeChanged += selected => target.Text = selected ? "AI送信対象  選択範囲" : "AI送信対象  全文";
        target.Text = "AI送信対象  全文";

        instruction.Dock = DockStyle.Fill;
        instruction.PlaceholderText = "AIへの指示  ·  Ctrl+Enter で実行";
        void FitPrompt()
        {
            if (!instruction.IsHandleCreated || instruction.Width < 20)
                return;
            var rows = Math.Clamp(instruction.GetLineFromCharIndex(instruction.TextLength) + 1, 1, 5);
            var height = Math.Max(40, rows * instruction.Font.Height + instruction.Margin.Vertical + 10);
            if (promptRow.Height != height)
                promptRow.Height = height;
        }
        instruction.HandleCreated += (_, _) => FitPrompt();
        instruction.Resize += (_, _) => FitPrompt();
        instruction.TextChanged += (_, _) => FitPrompt();
        instruction.Margin = new Padding(3, 3, 3, 3);
        instruction.Text = restored?.Instruction ?? "";
        var prompt = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 4, RowCount = 1 };
        prompt.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        prompt.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        prompt.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        prompt.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        prompt.Controls.Add(runSavedInstruction, 0, 0);
        prompt.Controls.Add(instruction, 1, 0);
        prompt.Controls.Add(edit, 2, 0);
        prompt.Controls.Add(cancel, 3, 0);
        layout.Controls.Add(prompt, 0, 1);
        result.MouseUp += SelectionTools;
        result.MouseDown += ChangeMenu;

        edit.Text = "▷  Ctrl+Enter";
        edit.Font = WindowAppearance.UiFont;
        edit.Width = 114;
        edit.Anchor = AnchorStyles.None;
        edit.Margin = new Padding(2, 2, 4, 2);
        undo.Margin = compare.Margin = new Padding(12, 2, 2, 2);
        copy.SetDescription("コピー (Ctrl+Shift+C) · 既定動作は設定で変更");
        proofread.SetDescription("誤字・脱字を修正 (Ctrl+Shift+P)");
        compare.SetDescription("差分を表示 (Ctrl+Shift+D)");
        var moreCopy = new IconButton("\uE70D", "コピー方法を選択") { Width = 24, Margin = new Padding(0, 2, 2, 2) };
        moreCopy.Click += (_, _) => CopyMenu(moreCopy);
        acceptSuggestion.Click += (_, _) => AcceptSuggestion();
        acceptCopyReturn.Click += (_, _) => AcceptCopyAndReturn();
        rejectSuggestion.Click += (_, _) => RejectSuggestion();
        ActionBar.Controls.AddRange([copy, moreCopy, undo, redo, proofread, compare, versions, acceptSuggestion, acceptCopyReturn, rejectSuggestion]);
        var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 0, 0, 3) };
        status.Margin = new Padding(8, 4, 0, 0);
        // A fixed slot keeps typing from remeasuring the entire footer and editor.
        var count = new Label
        {
            AutoSize = false, Width = Font.Height * 12, Height = Font.Height + 3,
            Margin = new Padding(3, 4, 0, 0), AccessibleName = "文字数"
        };
        var lastLength = -1;
        var lastSelection = -1;
        void UpdateCount(int selected)
        {
            numbers?.Invalidate();
            var length = result.TextLength;
            if (lastLength == length && lastSelection == selected)
                return;
            lastLength = length;
            lastSelection = selected;
            count.Text = selected == 0 ? $"{length} 文字" : $"{length} 文字（選択 {selected}）";
        }
        result.PositionChanged += selected =>
        {
            if (selected != lastSelection || result.TextLength != lastLength) UpdateCount(selected);
            else numbers?.Invalidate();
        };
        result.Scrolled += () => numbers?.Invalidate();
        result.HandleCreated += (_, _) => UpdateCount(result.SelectionLength);
        footer.Controls.AddRange([target, count, status]);
        layout.Controls.Add(footer, 0, 2);
        Controls.Add(layout);
        versions.SetDescription("AI編集履歴 (Ctrl+Shift+H)");
        versions.Click += (_, _) => ShowVersions();
        UpdateResultActions();

        Disposed += (_, _) =>
        {
            lifetime.Cancel();
            refreshPreview?.Dispose();
            lifetime.Dispose();
            editorFont?.Dispose();
            popup?.Dispose();
            ActionBar.Dispose();
        };
        edit.Click += async (_, _) => await RunEditAsync(instruction.Text);
        edit.SetDescription("AI編集 (Ctrl+Enter)");
        proofread.Click += async (_, _) => await RunEditAsync(ProofreadInstruction);
        runSavedInstruction.Click += (_, _) => RunPreset();
        cancel.Click += (_, _) =>
        {
            cancel.Enabled = false;
            status.Text = "中止しています…";
            activeRequest?.Cancel();
        };
        compare.Click += (_, _) => ShowDiff();
        undo.Click += (_, _) => NavigateHistory(redoEdit: false);
        redo.Click += (_, _) => NavigateHistory(redoEdit: true);
        result.KeyDown += OnResultKeyDown;
        instruction.KeyDown += async (_, e) =>
        {
            if (e.KeyData == (Keys.Control | Keys.Enter) && edit.Enabled)
            {
                e.SuppressKeyPress = true;
                await RunEditAsync(instruction.Text);
            }
        };
        instruction.TextChanged += (_, _) => WorkspaceChanged?.Invoke();
        result.TextChanged += (_, _) =>
        {
            if (refreshPreview is { } timer) { timer.Stop(); timer.Start(); }
            if (review is not null) ClearReview();
            if (!previewingSuggestion && suggestion is null)
                BodyChanged?.Invoke();
            if (result.IsHandleCreated) UpdateCount(result.SelectionLength);
            if (restoringResult || pendingManualEdit || suggestion is not null)
                return;

            // Replacing a selection can notify both deletion and insertion within one paste.
            pendingManualEdit = true;
            result.BeginInvoke((Action)RecordPendingManualEdit);
            WorkspaceChanged?.Invoke();
        };
        copy.Click += (_, _) =>
        {
            var mode = Host?.Options.CopyMode ?? 0;
            if (mode == 2) Host?.CopyAndReturn();
            else CopyResult(mode);
        };
    }

    public void SetSavedInstruction(string value)
    {
        presets = value.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(ParsePreset).Where(item => item.Prompt.Length > 0).ToArray();
        runSavedInstruction.AccessibleDescription = value;
        runSavedInstruction.SetDescription(value.Length > 0 ? $"定型指示で編集: {value}" : "定型指示で編集");
        runSavedInstruction.Visible = presets.Length > 0;
    }

    private async Task RunEditAsync(string editInstruction, bool question = false, CompletionAction completion = CompletionAction.Stay)
    {
        if (Processing || difference is not null || suggestion is not null) return;
        if (string.IsNullOrWhiteSpace(editInstruction))
        {
            status.Text = "編集指示を入力してください";
            return;
        }

        RecordPendingManualEdit();
        if (!IsTemporary && editInstruction.Length <= 4096)
        {
            if (!question && Host is { } owner) owner.LastInstruction = editInstruction;
            prompts.Remove(editInstruction);
            prompts.Insert(0, editInstruction);
            if (prompts.Count > 20)
                prompts.RemoveAt(20);
        }
        promptIndex = -1;
        var selectionStart = result.SelectionStart;
        TextEditScope scope;
        try
        {
            scope = TextEditScope.Capture(result.Text, selectionStart, result.SelectionLength, result.SelectedText);
        }
        catch (ArgumentException ex)
        {
            status.Text = ex.Message;
            return;
        }
        if (Host is { } host && !host.ConfirmLargeAiSend(scope.Input.Length))
        {
            status.Text = "AI送信を中止しました";
            return;
        }

        var lifetimeToken = lifetime.Token;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken);
        activeRequest = request;
        Parent?.Parent?.Invalidate();
        cancel.Visible = cancel.Enabled = true;
        CloseRevisions();
        edit.Enabled = proofread.Enabled = runSavedInstruction.Enabled = result.Enabled = false;
        UpdateResultActions();
        status.Text = scope.IsSelection ? "選択範囲を編集中…" : "本文を編集中…";
        string? edited = null;
        string? error = null;
        if (IsTemporary) AiTrace.ExcludeCurrentOperation();
        try
        {
            failed = null;
            usage = RequestUsage.Start();
            edited = question ? await PatchAgent.EditAsync(scope.Input, editInstruction, Host!.Options.Llm, request.Token, question: true).ConfigureAwait(false)
                : await editText(scope.Input, editInstruction, request.Token).ConfigureAwait(false);
        }
        catch (Exception) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            error = AiTrace.Failure(question ? "質問" : "AI編集", ex);
        }
        usage.Stop();

        try
        {
            await InvokeAsync(() =>
            {
                if (lifetimeToken.IsCancellationRequested || IsDisposed)
                    return;

                activeRequest = null;
                Parent?.Parent?.Invalidate();
                cancel.Visible = false;
                edit.Enabled = proofread.Enabled = runSavedInstruction.Enabled = result.Enabled = true;
                if (request.IsCancellationRequested)
                    status.Text = "AI編集を中止しました";
                else if (edited is not null && question)
                {
                    Host?.OpenRelated(this, "回答", edited);
                    status.Text = "回答を別タブに開きました";
                }
                else if (edited is not null)
                {
                    var before = result.Text;
                    var editedText = scope.ComposeResult(edited);
                    if (editedText == before)
                        status.Text = "変更なし";
                    else
                        ShowSuggestion(before, editedText, editInstruction, selectionStart,
                            scope.IsSelection ? edited.Length : 0, completion);
                }
                else
                {
                    status.Text = error is null ? "編集に失敗しました" : $"編集に失敗しました。{error}";
                    failed = (result.Text, selectionStart, scope.IsSelection ? scope.Input.Length : 0, editInstruction, question, status.Text);
                }

                UpdateResultActions();
            }, lifetimeToken);
        }
        catch (Exception) when (lifetimeToken.IsCancellationRequested || IsDisposed) { }
    }

    private void ShowSuggestion(string before, string after, string editInstruction, int selectionStart, int selectionLength,
        CompletionAction completion, bool local = false, string additionalWarning = "")
    {
        acceptedSuggestionBlocks.Clear();
        var warning = string.Join("  ·  ", new[] { CriticalChangeGuard.Describe(before, after), additionalWarning }
            .Where(value => value.Length > 0));
        suggestion = new PendingSuggestion(before, editInstruction, selectionStart, selectionLength, completion, warning, local);
        previewingSuggestion = restoringResult = true;
        try
        {
            result.Text = after;
            result.Select(Math.Min(selectionStart, result.TextLength),
                Math.Min(selectionLength, Math.Max(0, result.TextLength - selectionStart)));
            result.ClearUndo();
        }
        finally
        {
            restoringResult = previewingSuggestion = false;
        }
        result.ReadOnly = true;
        acceptSuggestion.AccessibleName = local ? "ローカル変換を採用" : "AI候補を採用";
        rejectSuggestion.AccessibleName = local ? "ローカル変換を破棄" : "AI候補を破棄";
        acceptSuggestion.Visible = acceptCopyReturn.Visible = rejectSuggestion.Visible = true;
        edit.Enabled = proofread.Enabled = runSavedInstruction.Enabled = false;
        MarkChanges(before, after);
        status.Text = warning.Length == 0
            ? $"{(local ? "ローカル変換候補" : "AI候補")}  ·  Enter 採用  ·  Ctrl+Shift+Enter 採用・コピー・戻る  ·  Esc 破棄"
            : $"⚠ {warning}  ·  内容を確認してから採用してください";
        UpdateResultActions();
        result.Focus();
    }

    private bool AcceptSuggestion(bool runCompletion = true)
    {
        if (suggestion is not { } pending) return false;
        var accepted = result.Text;
        suggestion = null;
        acceptedSuggestionBlocks.Clear();
        result.ReadOnly = false;
        acceptSuggestion.Visible = acceptCopyReturn.Visible = rejectSuggestion.Visible = false;
        edit.Enabled = proofread.Enabled = runSavedInstruction.Enabled = true;
        if (!pending.Local) RecordVersion(accepted, pending.Instruction);
        history.Record(new TextEditState(accepted, true));
        RestoreResult(pending.SelectionStart, pending.SelectionLength);
        MarkChanges(pending.Before, accepted);
        WorkspaceChanged?.Invoke();
        status.Text = $"{(pending.Local ? "ローカル変換" : "AI候補")}を採用しました  ·  Ctrl+Z で戻せます";
        UpdateResultActions();
        result.Focus();
        if (runCompletion && pending.Completion == CompletionAction.Copy)
            CopyResult();
        else if (runCompletion && pending.Completion == CompletionAction.CopyAndReturn)
            BeginInvoke((Action)(() => Host?.CopyAndReturn()));
        return true;
    }

    internal bool AcceptCopyAndReturn()
    {
        if (!AcceptSuggestion(runCompletion: false)) return false;
        Host?.CopyAndReturn();
        return true;
    }

    internal bool CommitSuggestionForCopy() => suggestion is null || AcceptSuggestion(runCompletion: false);

    private void RejectSuggestion()
    {
        if (suggestion is not { } pending) return;
        previewingSuggestion = restoringResult = true;
        try
        {
            result.Text = pending.Before;
            result.Select(Math.Min(pending.SelectionStart, result.TextLength), 0);
            result.ClearUndo();
        }
        finally
        {
            restoringResult = previewingSuggestion = false;
        }
        suggestion = null;
        acceptedSuggestionBlocks.Clear();
        result.ReadOnly = false;
        acceptSuggestion.Visible = acceptCopyReturn.Visible = rejectSuggestion.Visible = false;
        edit.Enabled = proofread.Enabled = runSavedInstruction.Enabled = true;
        ClearReview();
        status.Text = "AI候補を破棄しました";
        UpdateResultActions();
        result.Focus();
    }

    private void RecordPendingManualEdit()
    {
        if (!pendingManualEdit || IsDisposed)
            return;

        pendingManualEdit = false;
        history.Record(new TextEditState(result.Text, true));
        result.ClearUndo();
        UpdateResultActions();
    }

    private void UpdateResultActions()
    {
        var ready = result.Enabled && suggestion is null;
        undo.Enabled = ready && history.CanUndo;
        redo.Enabled = ready && history.CanRedo;
        var text = suggestion?.Before ?? result.Text;
        compare.Enabled = ready && !string.Equals(text, original, StringComparison.Ordinal);
        copy.Enabled = ready && (text.Length > 0 || (Host?.Options.CopyMode == 3 && original.Length > 0));
        versions.Enabled = ready && (aiVersions is { Length: > 0 } || compare.Enabled);
    }

    private void OnResultKeyDown(object? sender, KeyEventArgs e)
    {
        if (difference is not null) return;
        if (!e.Control || e.Alt || e.KeyCode is not (Keys.Z or Keys.Y))
            return;

        e.SuppressKeyPress = true;
        NavigateHistory(redoEdit: e.KeyCode == Keys.Y || e.Shift);
    }

    private void NavigateHistory(bool redoEdit)
    {
        RecordPendingManualEdit();
        if (!result.Enabled || !(redoEdit ? history.CanRedo : history.CanUndo))
            return;

        if (redoEdit)
            history.Redo();
        else
            history.Undo();

        RestoreResult();
        UpdateResultActions();
        WorkspaceChanged?.Invoke();
        status.Text = redoEdit ? "やり直しました" : "元に戻しました";
    }

    private void RestoreResult(int? selectionStart = null, int selectionLength = 0)
    {
        var caret = selectionStart ?? result.SelectionStart;
        restoringResult = true;
        try
        {
            result.Text = history.Current.Text;
            var start = Math.Min(caret, result.TextLength);
            result.Select(start, Math.Min(selectionLength, result.TextLength - start));
            result.ClearUndo();
        }
        finally
        {
            restoringResult = false;
        }
    }

    private void RecordVersion(string text, string prompt)
    {
        var previous = aiVersions ?? [];
        var number = previous.Length == 0 ? 1 : previous[^1].Number + 1;
        var start = previous.Length;
        long characters = text.Length;
        // Bound the saved history while always retaining the latest AI result.
        while (start > 0 && previous.Length - start < 15 &&
               characters + previous[start - 1].Text.Length <= 2_000_000)
            characters += previous[--start].Text.Length;

        aiVersions = [.. previous.AsSpan(start), new AiVersion(number, text, IsTemporary || prompt.Length > 4096 ? null : prompt, DateTimeOffset.Now)];
    }

    private void CloseRevisions()
    {
        revisionPane?.Dispose();
        revisionPane = null;
    }

    private void ShowVersions()
    {
        if (revisionPane is not null)
        {
            CloseRevisions();
            result.Focus();
            return;
        }
        if (Processing || difference is not null) return;
        RecordPendingManualEdit();
        CloseSide();
        var pane = revisionPane = new Panel
        {
            Dock = DockStyle.Right, AutoScroll = true, AccessibleName = "AI編集履歴",
            Width = Math.Min(LogicalToDeviceUnits(258), canvas.ClientSize.Width / 3),
            Padding = new Padding(8)
        };
        var current = result.Text;
        Button? active = null;
        void AddRevision(string label, string caption, string text)
        {
            var action = new Button
            {
                AccessibleName = label + "を復元", Text = caption, UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Top,
                Height = Font.Height * 3 + 8, AutoEllipsis = true, Padding = new Padding(6, 0, 6, 0)
            };
            if (current == text)
            {
                if (active is not null) active.Tag = null;
                active = action;
                action.Tag = "ActiveRevision";
            }
            action.FlatAppearance.BorderSize = 0;
            action.Click += (_, _) =>
            {
                if (Processing || difference is not null) return;
                RecordPendingManualEdit();
                CloseRevisions();
                if (result.Text == text) { result.Focus(); return; }
                history.Record(new TextEditState(text, true));
                RestoreResult();
                UpdateResultActions();
                WorkspaceChanged?.Invoke();
                status.Text = $"{label}に戻しました";
                result.Focus();
            };
            pane.Controls.Add(action);
        }

        AddRevision("取り込んだ原文", "↶  元の文章", original);
        foreach (var version in aiVersions ?? [])
        {
            var label = $"AI編集 {version.Number}";
            var name = string.IsNullOrWhiteSpace(version.Name) ? version.Instruction?.ReplaceLineEndings(" ").Trim() : version.Name;
            if (string.IsNullOrWhiteSpace(name)) name = label;
            if (name.Length > 15) name = name[..(char.IsHighSurrogate(name[14]) ? 14 : 15)] + "…";
            AddRevision(label, $"↶  {name}\n    {version.Created:MM/dd HH:mm}  ·  復元", version.Text);
        }
        if (active is not null)
        {
            var caption = active.Text;
            active.Text = "◉  現在の版  ·  " + caption.Split('\n')[0][2..];
            void ClearActive(object? sender, EventArgs args)
            {
                result.TextChanged -= ClearActive;
                active.Text = caption;
                active.Tag = null;
                active.FlatAppearance.BorderSize = 0;
                WindowAppearance.ApplyPalette(active, Host is { DarkMode: true });
            }
            result.TextChanged += ClearActive;
            pane.Disposed += (_, _) => result.TextChanged -= ClearActive;
        }
        var header = new Panel { Dock = DockStyle.Top, Height = Font.Height * 2 + 6 };
        var close = new IconButton("\uE711", "履歴を閉じる") { Dock = DockStyle.Right };
        close.Click += (_, _) => { CloseRevisions(); result.Focus(); };
        header.Controls.Add(new Label { Text = "  AI編集履歴", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft });
        header.Controls.Add(close);
        pane.Controls.Add(header);
        canvas.Controls.Add(pane);
        pane.SendToBack();
        WindowAppearance.ApplyPalette(pane, Host is { DarkMode: true });
        (active ?? pane.Controls.OfType<Button>().Last()).Focus();
    }

    internal string ExportText => suggestion?.Before ?? result.Text;

    internal void ReplaceFromFile(string text)
    {
        RecordPendingManualEdit();
        history.Record(new TextEditState(text, true));
        RestoreResult(0, 0);
        UpdateResultActions();
        WorkspaceChanged?.Invoke();
    }
    private Panel? reviewPane;
    private RichTextBox? markdown;
    private System.Windows.Forms.Timer? refreshPreview;

    private void CloseSide()
    {
        refreshPreview?.Dispose();
        refreshPreview = null;
        markdown = null;
        side?.Dispose();
        side = null;
        reviewPane?.Dispose();
        reviewPane = null;
    }

    internal static int ReviewPaneWidth(int clientWidth, int dpi)
    {
        int Scale(int logical) => (int)Math.Round(logical * Math.Max(96, dpi) / 96d);
        var maximum = Math.Max(0, clientWidth - Scale(280));
        var minimum = Math.Min(Scale(200), maximum);
        var preferred = clientWidth < Scale(900)
            ? (int)Math.Round(clientWidth * 0.38)
            : clientWidth / 2;
        return Math.Clamp(preferred, minimum, maximum);
    }

    private void ShowSide(RichTextBox view, string title, Action close)
    {
        var pane = reviewPane = new Panel { Dock = DockStyle.Right, AccessibleName = title };
        void ResizePane(object? sender, EventArgs args) =>
            pane.Width = ReviewPaneWidth(canvas.ClientSize.Width, DeviceDpi);
        ResizePane(null, EventArgs.Empty);
        canvas.Resize += ResizePane;
        pane.Disposed += (_, _) => canvas.Resize -= ResizePane;
        var header = new Panel { Dock = DockStyle.Top, Height = Math.Max(34, Font.Height * 2) };
        var button = new IconButton("\uE711", title + "を閉じる") { Dock = DockStyle.Right };
        button.Click += (_, _) => close();
        header.Controls.Add(new Label { Text = "  " + title, Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false });
        header.Controls.Add(button);
        view.BorderStyle = BorderStyle.None;
        pane.Controls.Add(view);
        pane.Controls.Add(header);
        canvas.Controls.Add(pane);
        pane.SendToBack();
        WindowAppearance.ApplyPalette(pane, Host is { DarkMode: true });
    }

    internal void ShowMarkdown()
    {
        if (markdown is not null) { CloseSide(); result.Focus(); return; }
        if (difference is not null) ShowDiff();
        CloseRevisions();
        RecordPendingManualEdit();
        var view = markdown = new RichTextBox { Dock = DockStyle.Fill, DetectUrls = false,
            AccessibleName = "Markdownの整形表示", ReadOnly = true };
        ShowSide(view, "Markdownプレビュー", ShowMarkdown);
        var timer = refreshPreview = new System.Windows.Forms.Timer { Interval = 350 };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!view.IsDisposed) MarkdownPreview.Render(view, result.Text);
        };
        MarkdownPreview.Render(view, result.Text);
        result.Focus();
    }

    internal bool HandleShortcut(Keys keys)
    {
        if (suggestion is not null)
        {
            if (keys == (Keys.Control | Keys.Shift | Keys.Enter)) { AcceptCopyAndReturn(); return true; }
            if (keys == (Keys.Control | Keys.Shift | Keys.A) && currentChange >= 0) { AcceptMarked(currentChange); return true; }
            if (keys == Keys.Tab || keys == Keys.Enter) { AcceptSuggestion(); return true; }
            if (keys == (Keys.Shift | Keys.Tab) || keys == Keys.Escape) { RejectSuggestion(); return true; }
        }
        if (keys == Keys.Escape && markdown is not null && findBar is null) { ShowMarkdown(); return true; }
        if (keys == (Keys.Control | Keys.Shift | Keys.H) && (revisionPane is not null || versions.Enabled))
        {
            ShowVersions();
            return true;
        }
        if (revisionPane is { ContainsFocus: true } pane)
        {
            if (keys == Keys.Escape)
            {
                CloseRevisions();
                result.Focus();
                return true;
            }
            // Top docking places the last added revision at the top.
            if (keys is Keys.Up or Keys.Down or Keys.Enter)
            {
                var rows = pane.Controls.OfType<Button>().Reverse().ToArray();
                int index = Array.FindIndex(rows, row => row.Focused);
                if (index < 0) return false;
                if (keys == Keys.Enter) rows[index].PerformClick();
                else rows[(index + (keys == Keys.Down ? 1 : -1) + rows.Length) % rows.Length].Focus();
                return true;
            }
        }
        if (difference is null && !Processing && changes.Count > 0)
        {
            if (keys == Keys.F7 || keys == (Keys.Shift | Keys.F7))
            {
                GoToChange(keys != Keys.F7);
                return true;
            }
            if (keys == (Keys.Control | Keys.R) && currentChange >= 0)
            {
                RestoreMarked(currentChange);
                return true;
            }
        }
        if (difference is not null && keys == (Keys.Control | Keys.R))
        {
            RevertChange();
            return true;
        }
        if (difference is null && !Processing)
        {
            if (keys == Keys.Escape && findBar is not null) { HideSearch(); result.Focus(); }
            else if (keys == Keys.F4) Repeat();
            else if (keys == (Keys.Control | Keys.H)) InlineSearch(true);
            else if (keys == (Keys.Control | Keys.F)) InlineSearch(false);
            else if (navigate is not null && (keys == Keys.F3 || keys == (Keys.Shift | Keys.F3))) navigate(keys != Keys.F3);
            else if (keys == Keys.F3 || keys == (Keys.Shift | Keys.F3)) FindText(false, keys != Keys.F3);
            else if (keys == (Keys.Alt | Keys.Z)) ToggleWrap();
            else if (keys == (Keys.Control | Keys.L)) ToggleNumbers();
            else if (keys == (Keys.Control | Keys.Alt | Keys.D)) ComparePrevious();
            else if (instruction.Focused && (keys == (Keys.Alt | Keys.Up) || keys == (Keys.Alt | Keys.Down)))
                Recall((keys & Keys.KeyCode) == Keys.Up ? 1 : -1);
            else if ((keys & Keys.Modifiers) == Keys.Control && (int)(keys & Keys.KeyCode) - (int)Keys.D1 is >= 0 and < 9 &&
                (int)(keys & Keys.KeyCode) - (int)Keys.D1 < presets.Length)
            {
                var preset = presets[(int)(keys & Keys.KeyCode) - (int)Keys.D1];
                _ = RunEditAsync(preset.Prompt, completion: preset.Completion);
            }
            else
                return HandleReviewKey(keys);
            return true;
        }
        return HandleReviewKey(keys);
    }

    private bool HandleReviewKey(Keys keys)
    {
        if (keys == Keys.Escape && difference is not null)
            ShowDiff();
        else if (keys == (Keys.Control | Keys.Shift | Keys.D))
            compare.PerformClick();
        else if (keys == (Keys.Control | Keys.Shift | Keys.P))
            proofread.PerformClick();
        else
            return false;
        return true;
    }

    internal void ShowDiff(string? baseline = null, string label = "原文")
    {
        if (difference is not null)
        {
            CloseSide();
            difference = null;
            comparison = "";
            result.ReadOnly = false;
            edit.Enabled = proofread.Enabled = runSavedInstruction.Enabled = true;
            compare.SetDescription("差分を表示 (Ctrl+Shift+D)");
            status.Text = "";
            UpdateResultActions();
            result.Focus();
            return;
        }
        RecordPendingManualEdit();
        var (lines, isCoarse) = review is not null && reviewBase == (baseline ?? original)
            ? (review, coarseReview) : TextDiff.Compare(baseline ?? original, result.Text);
        if (lines.All(line => line.Kind == DiffKind.Context))
        {
            status.Text = "変更はありません。";
            return;
        }

        CloseRevisions();
        var text = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            WordWrap = false,
            DetectUrls = false,
            AccessibleName = "行単位の差分"
        };

        var display = new System.Text.StringBuilder();
        var highlights = new List<(int Start, int Length, Color Color)>();
        var dark = Host is { DarkMode: true };
        var details = isCoarse ? [] : InlineDiff.Compare(lines);
        int detail = 0;
        var accents = new List<(int Start, int Length, bool Added)>();
        for (int row = 0; row < lines.Count; row++)
        {
            var line = lines[row];
            var start = display.Length;
            display.Append(line.Kind switch { DiffKind.Added => "+ ", DiffKind.Removed => "- ", _ => "  " });
            while (detail < details.Count && details[detail].Row == row)
            {
                var span = details[detail++];
                accents.Add((display.Length + span.Offset, span.Length, line.Kind == DiffKind.Added));
            }
            display.Append(line.Text).Append('\n');
            if (line.Kind != DiffKind.Context)
            {
                var color = line.Kind == DiffKind.Added
                    ? (dark ? Color.FromArgb(28, 62, 49) : Color.Honeydew)
                    : (dark ? Color.FromArgb(75, 38, 44) : Color.MistyRose);
                if (highlights.Count > 0 && highlights[^1].Color == color &&
                    highlights[^1].Start + highlights[^1].Length == start)
                    highlights[^1] = (highlights[^1].Start, display.Length - highlights[^1].Start, color);
                else
                    highlights.Add((start, display.Length - start, color));
            }
        }
        CloseSide();
        ShowSide(text, label + "との差分", () => ShowDiff());
        WindowAppearance.ApplyPalette(text, dark);
        text.Text = display.ToString();
        foreach (var (start, length, color) in highlights)
        {
            text.Select(start, length);
            text.SelectionBackColor = color;
            text.SelectionColor = dark ? Color.White : Color.Black;
        }
        foreach (var accent in accents)
        {
            text.Select(accent.Start, accent.Length);
            text.SelectionBackColor = accent.Added ? Color.FromArgb(6, 112, 71) : Color.FromArgb(170, 34, 58);
            text.SelectionColor = Color.White;
        }
        comparison = baseline ?? original;
        difference = text;
        result.ReadOnly = true;
        edit.Enabled = proofread.Enabled = runSavedInstruction.Enabled = false;
        undo.Enabled = redo.Enabled = versions.Enabled = false;
        compare.SetDescription("本文に戻る (Esc)");
        status.Text = $"{label}との差分{(isCoarse ? "（集約）" : "")}  −{lines.Count(l => l.Kind == DiffKind.Removed)}行  ＋{lines.Count(l => l.Kind == DiffKind.Added)}行  ·  Ctrl+R 戻す  ·  Esc 閉じる";
        text.Select(highlights[0].Start, 0);
        text.Focus();
        text.ScrollToCaret();
    }

    internal bool CopyResult(int mode = 0)
    {
        var text = mode switch
        {
            1 => difference is null ? result.SelectedText : "",
            3 => original,
            _ => result.Text
        };
        if (Processing || text.Length == 0)
        {
            status.Text = "コピー対象がありません";
            return false;
        }

        try
        {
            void Write()
            {
                if (mode == 4) CopyMarkdown(text);
                else Clipboard.SetText(text, TextDataFormat.UnicodeText);
            }
            if (Host is null) Write();
            else Host.WriteClipboard(Write, IsTemporary);
            status.Text = difference is null ? "結果をコピーしました" : "本文をコピーしました  /  Esc で戻る";
            return true;
        }
        catch (Exception ex) when (ex is ExternalException or ArgumentException or InvalidOperationException)
        {
            status.Text = "クリップボードにコピーできませんでした";
            return false;
        }
    }
}
