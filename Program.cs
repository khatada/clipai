using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var workspaceDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClipAI", "Workspace");
        Run(args, ClipboardActivation.InstanceName(), workspaceDirectory);
    }

    internal static void Run(string[] args, string instance, string workspaceDirectory)
    {
        using var mutex = new Mutex(false, @"Local\" + instance);
        if (!TryAcquire(mutex))
        {
            try
            {
                ClipboardActivation.ForwardImport(instance);
                return;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
            {
                // The first window may have closed while this launch was connecting.
                if (!TryAcquire(mutex))
                {
                    MessageBox.Show("起動済みのClipAIへ取り込みを送信できませんでした。", "ClipAI",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
        }

        try
        {
            using var window = new PreviewForm(workspaceDirectory: workspaceDirectory,
                importOnStartup: args.Contains(ClipboardActivation.ImportArgument, StringComparer.Ordinal));
            using var stop = new CancellationTokenSource();
            var listener = Task.CompletedTask;
            window.Shown += (_, _) => listener = ClipboardActivation.ListenAsync(instance, () =>
            {
                try
                {
                    if (window.IsHandleCreated && !window.IsDisposed)
                        window.BeginInvoke((Action)window.ActivateAndImport);
                }
                catch (InvalidOperationException) when (window.Disposing || window.IsDisposed || !window.IsHandleCreated) { }
            }, stop.Token);

            try { Application.Run(window); }
            finally
            {
                stop.Cancel();
                listener.GetAwaiter().GetResult();
            }
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    private static bool TryAcquire(Mutex mutex)
    {
        try { return mutex.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }
}

internal sealed class PreviewForm : Form
{
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    private readonly string? settingsPath;
    private AppSettings appearance = new();
    private bool migrateAppearance;
    private readonly FlowLayoutPanel tools = new() { Dock = DockStyle.Top, AutoSize = true };
    private readonly Label status = new() { AutoSize = true, Margin = new Padding(8, 7, 0, 0) };
    private readonly Button closeItem = new() { Text = "タブを閉じる", AutoSize = true, Enabled = false };
    private readonly Func<string, string, CancellationToken, Task<string>> editText;
    private readonly Func<byte[], CancellationToken, Task<string>> readImageText;
    private readonly Label saveStatus = new() { AutoSize = true, Visible = false, Margin = new Padding(8, 7, 0, 0) };
    private readonly System.Windows.Forms.Timer saveTimer = new() { Interval = 350 };
    private WorkspaceStore? workspace;
    private bool workspaceReady;
    private bool workspaceDirty;
    private int nextItemNumber = 1;

    internal bool DarkMode => appearance.DarkMode;

    public PreviewForm(Func<string, string, CancellationToken, Task<string>>? editText = null,
        string? workspaceDirectory = null, bool importOnStartup = false,
        Func<byte[], CancellationToken, Task<string>>? readImageText = null)
    {
        this.editText = editText ?? ((text, instruction, token) => PatchAgent.EditAsync(text, instruction, appearance.Llm, token));
        this.readImageText = readImageText ?? ((png, token) => LocalImageOcr.ReadAsync(png, token));
        settingsPath = workspaceDirectory is null ? null : Path.Combine(workspaceDirectory, AppSettings.FileName);
        Text = "ClipAI";
        Width = 960;
        Height = 600;
        MinimumSize = new Size(570, 320);
        StartPosition = FormStartPosition.CenterScreen;

        var addItem = new Button { Text = "クリップボードから追加", AutoSize = true };
        var settings = new Button { Text = "設定", AutoSize = true };
        tools.Controls.AddRange([addItem, closeItem, settings, saveStatus, status]);
        settings.Click += (_, _) => ShowSettings();
        tabs.DrawItem += DrawTab;
        Controls.Add(tabs);
        Controls.Add(tools);

        Shown += (_, _) =>
        {
            LoadAppearance();
            if (!RestoreWorkspace(workspaceDirectory) || importOnStartup)
                AddClipboardItem();
            ApplyAppearance();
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

    private void LoadAppearance()
    {
        if (settingsPath is null)
            return;

        try
        {
            var saved = AppSettings.Load(settingsPath);
            migrateAppearance = saved is null;
            appearance = saved ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or FormatException)
        {
            ShowSaveStatus("settings.iniを読み込めませんでした。");
        }
    }

    private void ShowSettings()
    {
        using var dialog = new SettingsDialog(appearance, InstallImportShortcut);
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        if (TrySaveAppearance(dialog.SelectedSettings))
        {
            appearance = dialog.SelectedSettings;
            ApplyAppearance();
        }
    }

    private bool TrySaveAppearance(AppSettings settings)
    {
        if (settingsPath is null)
            return true;

        try
        {
            settings.Save(settingsPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            ShowSaveStatus("settings.iniに保存できませんでした。");
            return false;
        }
    }

    private void ApplyAppearance()
    {
        WindowAppearance.ApplyPalette(this, DarkMode);
        tabs.DrawMode = DarkMode ? TabDrawMode.OwnerDrawFixed : TabDrawMode.Normal;
        foreach (TabPage tab in tabs.TabPages)
            tab.UseVisualStyleBackColor = !DarkMode;

        if (!IsHandleCreated)
            return;

        WindowAppearance.ApplyTitleBar(this, DarkMode);
        var acrylic = WindowAppearance.ApplyBackdrop(this, appearance.TransparentBackground);
        Padding = acrylic ? new Padding(8) : Padding.Empty;
        if (acrylic)
        {
            // A black GDI client background lets the extended DWM backdrop show through.
            BackColor = Color.Black;
            tools.BackColor = Color.Transparent;
        }

        tabs.Invalidate();
    }

    private void DrawTab(object? sender, DrawItemEventArgs e)
    {
        if (!DarkMode || e.Index < 0 || e.Index >= tabs.TabCount)
            return;

        using var background = new SolidBrush(e.Index == tabs.SelectedIndex
            ? Color.FromArgb(66, 66, 66) : Color.FromArgb(32, 32, 32));
        e.Graphics.FillRectangle(background, e.Bounds);
        TextRenderer.DrawText(e.Graphics, tabs.TabPages[e.Index].Text, tabs.Font, e.Bounds,
            tabs.ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        if ((e.State & DrawItemState.Focus) != 0)
            e.DrawFocusRectangle();
    }

    internal void ActivateAndImport()
    {
        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Normal;
        Activate();
        AddClipboardItem();
    }

    private string InstallImportShortcut()
    {
        try
        {
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException("ClipAIの実行ファイルが見つかりません。");
            ClipboardActivation.InstallShortcut(Environment.GetFolderPath(Environment.SpecialFolder.Programs), executable);
            return $"{ClipboardActivation.ShortcutKeys} をスタートメニューに登録しました";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or
                                   InvalidOperationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return "ショートカットを設定できませんでした";
        }
    }

    private void AddClipboardItem()
    {
        try
        {
            var clipboard = Clipboard.GetDataObject();
            if (clipboard?.GetData(DataFormats.Bitmap, autoConvert: true) is Image bitmap)
            {
                AddItem("画像", CreateImageView(bitmap));
                return;
            }

            // Some screenshot tools publish PNG without a Windows bitmap format.
            if (clipboard?.GetData("PNG", autoConvert: false) is Stream png)
            {
                using (png)
                using (var decoded = Image.FromStream(png))
                    AddItem("画像", CreateImageView(new Bitmap(decoded)));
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

    private ImageItemView CreateImageView(Image image, Guid? id = null) =>
        new(image, readImageText, text =>
        {
            var initial = new WorkspaceItem("", text, "", text, true, null);
            AddItem("抽出テキスト", new TextItemView(text, editText, initial));
        }, id);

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
        if (DarkMode)
        {
            item.UseVisualStyleBackColor = false;
            WindowAppearance.ApplyPalette(item, dark: true);
        }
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
                        ? CreateImageView(workspace.LoadImage(id), id)
                        : new TextItemView(item.Source!, editText, item);
                    restored.Add((item.Title, view));
                }

                if (migrateAppearance)
                {
                    appearance = new AppSettings(snapshot.DarkMode, snapshot.TransparentBackground);
                    TrySaveAppearance(appearance);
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

    private readonly CancellationTokenSource lifetime = new();

    public ImageItemView(Image image, Func<byte[], CancellationToken, Task<string>> readImageText,
        Action<string> showText, Guid? id = null)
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
        var ocr = new Button { Text = "AIで文字抽出", AutoSize = true };
        actions.Controls.AddRange([copy, ocr, status]);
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
        ocr.Click += async (_, _) =>
        {
            var token = lifetime.Token;
            ocr.Enabled = false;
            status.Text = "Ollamaで文字を抽出中…";
            try
            {
                using var snapshot = new Bitmap(image);
                var png = await Task.Run(() =>
                {
                    using var stream = new MemoryStream();
                    snapshot.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                    return stream.ToArray();
                }, token);
                token.ThrowIfCancellationRequested();
                var text = await readImageText(png, token);
                if (token.IsCancellationRequested || IsDisposed)
                    return;
                if (string.IsNullOrWhiteSpace(text))
                    status.Text = "読み取れる文字がありませんでした";
                else
                {
                    showText(text);
                    status.Text = "抽出テキストを開きました";
                }
            }
            catch (Exception) when (token.IsCancellationRequested) { }
            catch (HttpRequestException)
            {
                status.Text = "Ollamaに接続できません。ローカルで起動してください。";
            }
            catch (Exception ex) when (ex is InvalidOperationException or ExternalException or JsonException or OperationCanceledException)
            {
                status.Text = ex is OperationCanceledException ? "ローカルOCRがタイムアウトしました" : ex.Message;
            }
            finally
            {
                if (!token.IsCancellationRequested && !IsDisposed)
                    ocr.Enabled = true;
            }
        };
        Disposed += (_, _) =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
            image.Dispose();
        };
    }
}

internal sealed class TextItemView : UserControl
{
    private const string ProofreadInstruction = "誤字・脱字だけを修正してください。言い回し、書式、改行、意味は保ってください。修正が不要なら変更を加えないでください。";

    private const string MarkdownInstruction = "内容と言語を保ったままMarkdownに整形してください。必要に応じて見出し、箇条書き、引用、コードブロック、表を使ってください。事実を追加せず、変換結果を外側のコードフェンスで囲まないでください。";

    private readonly TextBox source = new() { Multiline = true, ReadOnly = true, HideSelection = false, AccessibleName = "原文" };
    private readonly TextBox result = new() { Multiline = true, AcceptsReturn = true, AcceptsTab = true, HideSelection = false };
    private readonly TextBox instruction = new() { PlaceholderText = "例：誤字脱字を直す" };
    private readonly CheckBox useResult = new() { Text = "編集結果を対象にする", AutoSize = true, Enabled = false };
    private readonly Button edit = new() { Text = "AI編集", AutoSize = true };
    private readonly Button proofread = new() { Text = "誤字・脱字を修正", AutoSize = true };
    private readonly Button markdown = new() { Text = "Markdown化", AutoSize = true };
    private readonly Button markdownPreview = new() { Text = "Markdownプレビュー", AutoSize = true };
    private readonly Button undo = new() { Text = "元に戻す", AutoSize = true, Enabled = false };
    private readonly Button redo = new() { Text = "やり直す", AutoSize = true, Enabled = false };
    private readonly Button compare = new() { Text = "差分を表示", AutoSize = true, Enabled = false };
    private readonly Button copy = new() { Text = "結果をコピー", AutoSize = true, Enabled = false };
    private readonly Label status = new() { AutoSize = true };
    private readonly CancellationTokenSource lifetime = new();
    private readonly TextEditHistory history;
    private readonly Func<string, string, CancellationToken, Task<string>> editText;
    private bool restoringResult;
    private bool pendingManualEdit;

    public event Action? WorkspaceChanged;

    public WorkspaceItem CaptureWorkspaceItem(string title) =>
        new(title, source.Text, instruction.Text, result.Text, history.Current.HasResult || pendingManualEdit, null);

    public TextItemView(string clipboardText, Func<string, string, CancellationToken, Task<string>> editText,
        WorkspaceItem? restored = null)
    {
        this.editText = editText;
        history = restored is null
            ? new TextEditHistory()
            : new TextEditHistory(new TextEditState(restored.Result, restored.HasResult));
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
        var resultHeader = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        resultHeader.Controls.AddRange([new Label { Text = "編集後（編集可）", AutoSize = true }, useResult]);
        layout.Controls.Add(resultHeader, 1, 1);

        foreach (var box in new[] { source, result })
        {
            box.Dock = DockStyle.Fill;
            box.ScrollBars = ScrollBars.Both;
            box.WordWrap = false;
        }
        layout.Controls.Add(source, 0, 2);
        layout.Controls.Add(result, 1, 2);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        actions.Controls.AddRange([edit, proofread, markdown, undo, redo, compare, markdownPreview, copy, status]);
        layout.Controls.Add(actions, 0, 3);
        layout.SetColumnSpan(actions, 2);
        Controls.Add(layout);

        source.Text = clipboardText;
        if (restored is not null)
        {
            instruction.Text = restored.Instruction;
            result.Text = restored.Result;
            UpdateResultActions();
        }
        Disposed += (_, _) =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
        };
        edit.Click += async (_, _) => await RunEditAsync(instruction.Text);
        proofread.Click += async (_, _) => await RunEditAsync(ProofreadInstruction);
        markdown.Click += async (_, _) => await RunEditAsync(MarkdownInstruction);
        markdownPreview.Click += (_, _) => ShowMarkdown();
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

        RecordPendingManualEdit();
        var target = useResult.Checked && history.Current.HasResult ? result : source;
        TextEditScope scope;
        try
        {
            scope = TextEditScope.Capture(target.Text, target.SelectionStart, target.SelectionLength, target.SelectedText);
        }
        catch (ArgumentException ex)
        {
            status.Text = ex.Message;
            return;
        }

        edit.Enabled = proofread.Enabled = markdown.Enabled = result.Enabled = false;
        UpdateResultActions();
        status.Text = scope.IsSelection ? "選択範囲を編集中…"
            : target == result ? "編集結果を編集中…" : "原文全体を編集中…";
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
                edit.Enabled = proofread.Enabled = markdown.Enabled = result.Enabled = true;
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
        compare.Enabled = copy.Enabled = useResult.Enabled = result.Enabled && history.Current.HasResult;
        if (!history.Current.HasResult)
            useResult.Checked = false;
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

    private void ShowMarkdown()
    {
        RecordPendingManualEdit();
        var content = history.Current.HasResult ? result.Text : source.Text;
        using var preview = new MarkdownPreview(content, FindForm() is PreviewForm { DarkMode: true });
        preview.ShowDialog(this);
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
        var dark = FindForm() is PreviewForm { DarkMode: true };
        WindowAppearance.ApplyPalette(text, dark);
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
        WindowAppearance.ApplyPalette(dialog, dark);
        dialog.Shown += (_, _) => WindowAppearance.ApplyTitleBar(dialog, dark);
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
