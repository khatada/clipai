using System.Runtime.InteropServices;
using System.Text.Json;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        var workspaceDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClipAI", "Workspace");
        Application.Run(new PreviewForm(workspaceDirectory: workspaceDirectory));
    }
}

internal sealed class PreviewForm : Form
{
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    private readonly Label status = new() { AutoSize = true, Margin = new Padding(8, 7, 0, 0) };
    private readonly Button closeItem = new() { Text = "タブを閉じる", AutoSize = true, Enabled = false };
    private readonly Func<string, string, CancellationToken, Task<string>>? editText;
    private readonly Label saveStatus = new() { AutoSize = true, Visible = false, Margin = new Padding(8, 7, 0, 0) };
    private readonly System.Windows.Forms.Timer saveTimer = new() { Interval = 350 };
    private WorkspaceStore? workspace;
    private bool workspaceReady;
    private bool workspaceDirty;
    private int nextItemNumber = 1;

    public PreviewForm(Func<string, string, CancellationToken, Task<string>>? editText = null,
        string? workspaceDirectory = null)
    {
        this.editText = editText;
        Text = "ClipAI";
        Width = 960;
        Height = 600;
        MinimumSize = new Size(570, 320);
        StartPosition = FormStartPosition.CenterScreen;

        var addItem = new Button { Text = "クリップボードから追加", AutoSize = true };
        var tools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false };
        tools.Controls.AddRange([addItem, closeItem, saveStatus, status]);
        Controls.Add(tabs);
        Controls.Add(tools);

        Shown += (_, _) =>
        {
            if (!RestoreWorkspace(workspaceDirectory))
                AddClipboardItem();
        };
        tabs.SelectedIndexChanged += (_, _) => ScheduleWorkspaceSave();
        saveTimer.Tick += (_, _) => SaveWorkspace();
        FormClosing += (_, _) => SaveWorkspace();
        Disposed += (_, _) =>
        {
            saveTimer.Dispose();
            workspace?.Dispose();
        };
        addItem.Click += (_, _) => AddClipboardItem();
        closeItem.Click += (_, _) =>
        {
            var selected = tabs.SelectedTab;
            if (selected is null)
                return;

            tabs.TabPages.Remove(selected);
            selected.Dispose();
            closeItem.Enabled = tabs.TabCount > 0;
            status.Text = tabs.TabCount == 0 ? "画像またはテキストをコピーして追加してください" : "";
            ScheduleWorkspaceSave();
        };
    }

    private void AddClipboardItem()
    {
        try
        {
            var clipboard = Clipboard.GetDataObject();
            if (clipboard?.GetData(DataFormats.Bitmap, autoConvert: true) is Image bitmap)
            {
                AddItem("画像", new ImageItemView(bitmap));
                return;
            }

            // Some screenshot tools publish PNG without a Windows bitmap format.
            if (clipboard?.GetData("PNG", autoConvert: false) is Stream png)
            {
                using (png)
                using (var decoded = Image.FromStream(png))
                    AddItem("画像", new ImageItemView(new Bitmap(decoded)));
                return;
            }

            if (clipboard?.GetData(DataFormats.UnicodeText, autoConvert: true) is string { Length: > 0 } text)
            {
                AddItem("テキスト", new TextItemView(text, editText));
                return;
            }

            status.Text = "クリップボードに画像やテキストがありません";
        }
        catch (ExternalException)
        {
            status.Text = "クリップボードを読み込めませんでした";
        }
        catch (ArgumentException)
        {
            status.Text = "クリップボードの画像を読み込めませんでした";
        }
    }

    private void AddItem(string label, Control view)
    {
        AttachItem($"{label} {nextItemNumber++}", view);
        ScheduleWorkspaceSave();
    }

    private void AttachItem(string title, Control view)
    {
        if (view is TextItemView textView)
            textView.WorkspaceChanged += ScheduleWorkspaceSave;
        var item = new TabPage(title);
        item.Controls.Add(view);
        tabs.TabPages.Add(item);
        tabs.SelectedTab = item;
        closeItem.Enabled = true;
        status.Text = "";
    }

    private bool RestoreWorkspace(string? directory)
    {
        if (directory is null)
            return false;

        var restored = new List<(string Title, Control View)>();
        try
        {
            workspace = new WorkspaceStore(directory);
            var snapshot = workspace.Load();
            if (snapshot is not null)
            {
                foreach (var item in snapshot.Items)
                {
                    Control view = item.ImageId is { } id
                        ? new ImageItemView(workspace.LoadImage(id), id)
                        : new TextItemView(item.Source!, editText)
                        {
                            RestoredWorkspaceItem = item
                        };
                    restored.Add((item.Title, view));
                }

                nextItemNumber = snapshot.NextItemNumber;
                foreach (var (title, view) in restored)
                    AttachItem(title, view);

                if (tabs.TabCount > 0)
                    tabs.SelectedIndex = Math.Clamp(snapshot.SelectedIndex, 0, tabs.TabCount - 1);
            }

            workspaceReady = true;
            return tabs.TabCount > 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or ExternalException)
        {
            foreach (var (_, view) in restored)
                view.Dispose();
            workspace?.Dispose();
            workspace = null;
            ShowSaveStatus("作業を復元できません。自動保存は停止中です。");
            return false;
        }
    }

    private void ScheduleWorkspaceSave()
    {
        if (!workspaceReady)
            return;

        workspaceDirty = true;
        if (!saveTimer.Enabled)
            saveTimer.Start();
    }

    private void SaveWorkspace()
    {
        saveTimer.Stop();
        if (!workspaceDirty || workspace is null)
            return;

        try
        {
            var items = new List<WorkspaceItem>(tabs.TabCount);
            foreach (TabPage tab in tabs.TabPages)
            {
                if (tab.Controls[0] is ImageItemView image)
                {
                    workspace.SaveImage(image.Id, image.Image);
                    items.Add(new WorkspaceItem(tab.Text, null, "", "", false, image.Id));
                }
                else if (tab.Controls[0] is TextItemView text)
                    items.Add(text.CaptureWorkspaceItem(tab.Text));
            }
            workspace.Save(new WorkspaceSnapshot(tabs.SelectedIndex, nextItemNumber, items));
            workspaceDirty = false;
            saveStatus.Visible = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException or ArgumentException)
        {
            ShowSaveStatus("作業を自動保存できませんでした。");
        }
    }

    private void ShowSaveStatus(string message)
    {
        saveStatus.Text = message;
        saveStatus.Visible = true;
    }
}

internal sealed class ImageItemView : UserControl
{
    public Guid Id { get; }
    public Image Image { get; }

    public ImageItemView(Image image, Guid? id = null)
    {
        Id = id ?? Guid.NewGuid();
        Image = image;
        Dock = DockStyle.Fill;
        var preview = new PictureBox
        {
            Dock = DockStyle.Fill,
            Image = image,
            SizeMode = PictureBoxSizeMode.Zoom,
            AccessibleName = "クリップボードの画像"
        };
        var copy = new Button { Text = "画像をコピー", AutoSize = true };
        var dimensions = $"{image.Width} × {image.Height} px";
        var status = new Label { Text = dimensions, AutoSize = true, Margin = new Padding(8, 7, 0, 0) };
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = false };
        actions.Controls.AddRange([copy, status]);
        Controls.Add(preview);
        Controls.Add(actions);

        copy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetImage(image);
                status.Text = "画像をコピーしました";
            }
            catch (ExternalException)
            {
                status.Text = "クリップボードにコピーできませんでした";
            }
        };
        Disposed += (_, _) => image.Dispose();
    }
}

internal sealed class TextItemView : UserControl
{
    private const string ProofreadInstruction = "誤字・脱字だけを修正してください。言い回し、書式、改行、意味は保ってください。修正が不要なら変更を加えないでください。";

    private readonly TextBox source = new() { Multiline = true, ReadOnly = true, HideSelection = false, AccessibleName = "原文" };
    private readonly TextBox result = new() { Multiline = true, AcceptsReturn = true, AcceptsTab = true };
    private readonly TextBox instruction = new() { PlaceholderText = "例：誤字脱字を直す" };
    private readonly Button edit = new() { Text = "AI編集", AutoSize = true };
    private readonly Button proofread = new() { Text = "誤字・脱字を修正", AutoSize = true };
    private readonly Button undo = new() { Text = "元に戻す", AutoSize = true, Enabled = false };
    private readonly Button redo = new() { Text = "やり直す", AutoSize = true, Enabled = false };
    private readonly Button compare = new() { Text = "差分を表示", AutoSize = true, Enabled = false };
    private readonly Button copy = new() { Text = "結果をコピー", AutoSize = true, Enabled = false };
    private readonly Label status = new() { AutoSize = true };
    private readonly CancellationTokenSource lifetime = new();
    private TextEditHistory history = new();
    private readonly Func<string, string, CancellationToken, Task<string>> editText;
    private bool restoringResult;
    private bool pendingManualEdit;

    public event Action? WorkspaceChanged;

    public WorkspaceItem RestoredWorkspaceItem
    {
        init
        {
            instruction.Text = value.Instruction;
            history = new TextEditHistory(new TextEditState(value.Result, value.HasResult));
            RestoreResult();
            UpdateResultActions();
        }
    }

    public WorkspaceItem CaptureWorkspaceItem(string title) =>
        new(title, source.Text, instruction.Text, result.Text, history.Current.HasResult || pendingManualEdit, null);

    public TextItemView(string clipboardText, Func<string, string, CancellationToken, Task<string>>? editText = null)
    {
        this.editText = editText ?? PatchAgent.EditAsync;
        Dock = DockStyle.Fill;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10), ColumnCount = 2 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        instruction.Dock = DockStyle.Fill;
        layout.Controls.Add(instruction, 0, 0);
        layout.SetColumnSpan(instruction, 2);
        layout.Controls.Add(new Label { Text = "原文（選択するとその範囲だけ編集）", AutoSize = true }, 0, 1);
        layout.Controls.Add(new Label { Text = "編集後（編集可）", AutoSize = true }, 1, 1);

        foreach (var box in new[] { source, result })
        {
            box.Dock = DockStyle.Fill;
            box.ScrollBars = ScrollBars.Both;
            box.WordWrap = false;
        }
        layout.Controls.Add(source, 0, 2);
        layout.Controls.Add(result, 1, 2);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        actions.Controls.AddRange([edit, proofread, undo, redo, compare, copy, status]);
        layout.Controls.Add(actions, 0, 3);
        layout.SetColumnSpan(actions, 2);
        Controls.Add(layout);

        source.Text = clipboardText;
        Disposed += (_, _) =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
        };
        edit.Click += async (_, _) => await RunEditAsync(instruction.Text);
        proofread.Click += async (_, _) => await RunEditAsync(ProofreadInstruction);
        compare.Click += (_, _) => ShowDiff();
        undo.Click += (_, _) => NavigateHistory(redoEdit: false);
        redo.Click += (_, _) => NavigateHistory(redoEdit: true);
        result.KeyDown += OnResultKeyDown;
        instruction.TextChanged += (_, _) => WorkspaceChanged?.Invoke();
        result.TextChanged += (_, _) =>
        {
            if (restoringResult || pendingManualEdit)
                return;

            // Replacing a selection can notify both deletion and insertion within one paste.
            pendingManualEdit = true;
            result.BeginInvoke((Action)RecordPendingManualEdit);
            WorkspaceChanged?.Invoke();
        };
        copy.Click += (_, _) => CopyResult();
    }

    private async Task RunEditAsync(string editInstruction)
    {
        if (string.IsNullOrWhiteSpace(editInstruction))
        {
            status.Text = "編集指示を入力してください";
            return;
        }

        TextEditScope scope;
        try
        {
            scope = TextEditScope.Capture(source.Text, source.SelectionStart, source.SelectionLength, source.SelectedText);
        }
        catch (ArgumentException ex)
        {
            status.Text = ex.Message;
            return;
        }

        RecordPendingManualEdit();
        edit.Enabled = proofread.Enabled = result.Enabled = false;
        UpdateResultActions();
        status.Text = scope.IsSelection ? "選択範囲を編集中…" : "原文全体を編集中…";
        try
        {
            var edited = await editText(scope.Input, editInstruction, lifetime.Token);
            if (IsDisposed || lifetime.IsCancellationRequested)
                return;
            // PatchAgent returns the entire finished revision, so one request records one state.
            history.Record(new TextEditState(scope.ComposeResult(edited), true));
            RestoreResult();
            WorkspaceChanged?.Invoke();
            status.Text = edited == scope.Input ? "変更なし"
                : scope.IsSelection ? "選択範囲を編集しました" : "編集結果を確認してください";
        }
        catch (Exception ex) when (!lifetime.IsCancellationRequested)
        {
            status.Text = "編集に失敗しました";
            MessageBox.Show(this, ex.Message, "ClipAI", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (Exception) when (lifetime.IsCancellationRequested) { }
        finally
        {
            if (!IsDisposed && !lifetime.IsCancellationRequested)
            {
                edit.Enabled = proofread.Enabled = result.Enabled = true;
                UpdateResultActions();
            }
        }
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
        undo.Enabled = result.Enabled && history.CanUndo;
        redo.Enabled = result.Enabled && history.CanRedo;
        compare.Enabled = copy.Enabled = result.Enabled && history.Current.HasResult;
    }

    private void OnResultKeyDown(object? sender, KeyEventArgs e)
    {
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

    private void RestoreResult()
    {
        var caret = result.SelectionStart;
        restoringResult = true;
        try
        {
            result.Text = history.Current.Text;
            result.Select(Math.Min(caret, result.TextLength), 0);
            result.ClearUndo();
        }
        finally
        {
            restoringResult = false;
        }
    }

    private void ShowDiff()
    {
        var (lines, isCoarse) = TextDiff.Compare(source.Text, result.Text);
        if (lines.All(line => line.Kind == DiffKind.Context))
        {
            MessageBox.Show(this, "変更はありません。", "差分", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dialog = new Form
        {
            Text = "原文と編集結果の差分",
            ClientSize = new Size(760, 460),
            MinimumSize = new Size(420, 240),
            StartPosition = FormStartPosition.CenterParent,
            ShowInTaskbar = false
        };
        var summary = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(8),
            Text = isCoarse ? "+ 追加  /  − 削除（長い変更範囲はまとめて表示）" : "+ 追加  /  − 削除"
        };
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
        foreach (var line in lines)
        {
            var start = display.Length;
            display.Append(line.Kind switch { DiffKind.Added => "+ ", DiffKind.Removed => "- ", _ => "  " });
            display.Append(line.Text).Append('\n');
            if (line.Kind != DiffKind.Context)
            {
                var color = line.Kind == DiffKind.Added ? Color.Honeydew : Color.MistyRose;
                if (highlights.Count > 0 && highlights[^1].Color == color &&
                    highlights[^1].Start + highlights[^1].Length == start)
                    highlights[^1] = (highlights[^1].Start, display.Length - highlights[^1].Start, color);
                else
                    highlights.Add((start, display.Length - start, color));
            }
        }
        text.Text = display.ToString();
        foreach (var (start, length, color) in highlights)
        {
            text.Select(start, length);
            text.SelectionBackColor = color;
            text.SelectionColor = Color.Black;
        }
        dialog.Shown += (_, _) =>
        {
            text.Select(highlights[0].Start, 0);
            text.ScrollToCaret();
        };

        var close = new Button { Text = "閉じる", Dock = DockStyle.Bottom, DialogResult = DialogResult.Cancel };
        dialog.Controls.Add(text);
        dialog.Controls.Add(summary);
        dialog.Controls.Add(close);
        dialog.CancelButton = close;
        dialog.ShowDialog(this);
    }

    private void CopyResult()
    {
        try
        {
            if (result.Text.Length == 0)
                Clipboard.Clear();
            else
                Clipboard.SetText(result.Text, TextDataFormat.UnicodeText);
            status.Text = "結果をコピーしました";
        }
        catch (ExternalException)
        {
            status.Text = "クリップボードにコピーできませんでした";
        }
    }
}
