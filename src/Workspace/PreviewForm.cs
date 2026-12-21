using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

internal sealed partial class PreviewForm : Form
{
    private readonly EditorTabs tabs = new() { Dock = DockStyle.Fill };
    private readonly string? settingsPath;
    private readonly string? workspaceDirectory;
    private AppSettings appearance = new();
    private bool migrateAppearance;
    private readonly FlowLayoutPanel tools = new() { Dock = DockStyle.Top, AutoSize = true };
    private readonly Label status = new() { AutoSize = true, Margin = new Padding(8, 7, 0, 0) };
    private FlowLayoutPanel? activeActions;
    private readonly Func<string, string, CancellationToken, Task<string>> editText;
    private readonly Func<byte[], LlmSettings, CancellationToken, Task<string>> readImageText;
    private readonly Label saveStatus = new() { AutoSize = true, Visible = false, Margin = new Padding(8, 7, 0, 0) };
    private const int SaveInterval = 350;
    private const int SaveRetryInterval = 1000;
    private readonly System.Windows.Forms.Timer saveTimer = new() { Interval = SaveInterval };
    private readonly Action? beforeWorkspaceSave;
    private WorkspaceStore? workspace;
    private Task<bool>? savingWorkspace;
    private HashSet<Guid> savedImages = [];
    private HashSet<Guid> savingImageIds = [];
    private bool workspaceReady;
    private bool workspaceSuppressedUntilRestart;
    private bool loadingRestoredImage;
    private bool workspaceDirty;
    private bool canRetrySave;
    private int nextItemNumber = 1;

    internal bool DarkMode => appearance.DarkMode;

    public PreviewForm(Func<string, string, CancellationToken, Task<string>>? editText = null,
        string? workspaceDirectory = null, bool importOnStartup = false,
        Func<byte[], LlmSettings, CancellationToken, Task<string>>? readImageText = null,
        Action? beforeWorkspaceSave = null, Func<bool>? confirmCloseWithoutSave = null, bool quickOnStartup = false)
    {
        this.editText = editText ?? ((text, instruction, token) => PatchAgent.EditAsync(text, instruction, appearance.Llm, token));
        this.beforeWorkspaceSave = beforeWorkspaceSave;
        this.readImageText = readImageText ?? ((png, settings, token) => ScreenshotOcr.ReadAsync(png, settings, token));
        this.workspaceDirectory = workspaceDirectory;
        settingsPath = workspaceDirectory is null ? null : Path.Combine(workspaceDirectory, AppSettings.FileName);
        Text = "ClipAI";
        Font = WindowAppearance.UiFont;
        Width = 960;
        Height = 600;
        MinimumSize = new Size(570, 320);
        StartPosition = FormStartPosition.CenterScreen;

        var addItem = new IconButton("\uE77F", "クリップボードから追加");
        addItem.SetDescription("クリップボードから追加 (Ctrl+Shift+V)");
        var settings = new IconButton("\uE713", "設定");
        tools.Padding = new Padding(6, 1, 6, 1);
        tools.Controls.AddRange([addItem, settings, saveStatus, status]);
        SetupCommands();
        SetupWorkspace();
        SetupBatch();
        tabs.CloseRequested += CloseTab;
        settings.Click += (_, _) => ShowSettings();
        tabs.DrawItem += DrawTab;
        Controls.Add(tabs);
        Controls.Add(tools);
        InstallMenus();

        Shown += async (_, _) =>
        {
            LoadAppearance();
            RestorePosition();
            var restored = RestoreWorkspace(workspaceDirectory);
            if (quickOnStartup)
                BeginInvoke((Action)(() => ToggleQuick(true)));
            else if (!restored || importOnStartup)
                AddClipboardItem();
            ApplyAppearance();
            await LoadSelectedImageAsync();
        };
        tabs.SelectedIndexChanged += async (_, _) =>
        {
            MaterializeText();
            RefreshToolbar();
            UpdateFileStatus();
            ScheduleWorkspaceSave();
            await LoadSelectedImageAsync();
        };
        saveTimer.Tick += async (_, _) => await SaveInBackgroundAsync();
        FormClosing += (_, e) =>
        {
            FlushWorkspace();
            if (e.CloseReason != CloseReason.UserClosing || !workspaceReady || !workspaceDirty)
                return;

            var discard = confirmCloseWithoutSave?.Invoke() ??
                MessageBox.Show(this,
                    "最新の変更を保存できませんでした。ウィンドウを閉じると、最後の保存以降の変更が失われます。閉じますか？",
                    "ClipAI", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
            e.Cancel = !discard;
            if (e.Cancel)
                RetryWorkspaceSave();
        };
        Disposed += (_, _) =>
        {
            AiTrace.Reset();
            saveTimer.Dispose();
            // Dispose can be called without closing the form first.
            savingWorkspace?.GetAwaiter().GetResult();
            workspace?.Dispose();
        };
        addItem.Click += (_, _) => AddClipboardItem();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (WorkspaceKey(keyData))
            return true;
        if (tabs.SelectedTab?.Controls.OfType<ImageItemView>().FirstOrDefault() is { } picture &&
            picture.ImageKey(keyData))
            return true;
        if (keyData == (Keys.Control | Keys.O)) { OpenFiles(); return true; }
        if (keyData == (Keys.Control | Keys.S)) { SaveTab(); return true; }
        if (keyData == (Keys.Control | Keys.Shift | Keys.S)) { SaveTabAs(); return true; }
        if (keyData == (Keys.Control | Keys.W) && tabs.SelectedIndex >= 0)
        {
            CloseTab(tabs.SelectedIndex);
            return true;
        }

        if (keyData == (Keys.Control | Keys.Shift | Keys.V))
        {
            AddClipboardItem();
            return true;
        }
        if (keyData == (Keys.Control | Keys.Shift | Keys.C) && activeActions?.Controls[0] is Button copy)
        {
            copy.PerformClick();
            return true;
        }
        if (tabs.SelectedTab?.Controls.OfType<TextItemView>().FirstOrDefault() is { } editor &&
            editor.HandleShortcut(keyData))
            return true;

        return base.ProcessCmdKey(ref msg, keyData);
    }

    internal void CloseTab(int index)
    {
        var tab = tabs.TabPages[index];
        if (pinned.Contains(tab) || floating.ContainsKey(tab) || !ConfirmCloseFile(tab)) return;
        marked.Remove(tab);
        Remember(tab);
        fileStates.Remove(tab);
        tabs.TabPages.RemoveAt(index);
        RefreshToolbar();
        tab.Dispose();
        status.Text = tabs.TabCount == 0 ? "画像またはテキストをコピーして追加してください" : "";
        ScheduleWorkspaceSave();
    }

    private void RefreshToolbar()
    {
        var page = tabs.SelectedTab;
        var next = page is not null && page.Controls.Count > 0 ? page.Controls[0] switch
        {
            TextItemView text => text.ActionBar,
            ImageItemView image => image.ActionBar,
            _ => null
        } : null;
        if (next == activeActions)
            return;

        tools.SuspendLayout();
        try
        {
            if (activeActions is not null)
                tools.Controls.Remove(activeActions);
            activeActions = next;
            if (next is not null)
            {
                WindowAppearance.ApplyPalette(next, DarkMode);
                tools.Controls.Add(next);
                tools.Controls.SetChildIndex(next, 1);
            }
        }
        finally
        {
            tools.ResumeLayout();
        }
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
            settingsLoaded = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or FormatException)
        {
            ShowSaveStatus("settings.iniを読み込めませんでした。");
        }
    }

    internal void ShowSettings()
    {
        using var dialog = new SettingsDialog(appearance, InstallImportShortcut);
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        if (TrySaveAppearance(dialog.SelectedSettings))
        {
            var old = appearance;
            appearance = dialog.SelectedSettings;
            ApplyWorkspacePolicy(old.Llm.BusinessMode);
            bool displayChanged = (old.Wrap, old.LineNumbers, old.BodyFont, old.Points, old.TabColumns) !=
                (appearance.Wrap, appearance.LineNumbers, appearance.BodyFont, appearance.Points, appearance.TabColumns);
            ApplyAppearance();
            foreach (TabPage tab in tabs.TabPages)
                if (View(tab) is TextItemView text)
                {
                    if (displayChanged) text.ApplyEditorOptions(appearance, true);
                    text.SetSavedInstruction(appearance.SavedInstruction);
                }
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
        foreach (TabPage tab in tabs.TabPages)
            tab.UseVisualStyleBackColor = !DarkMode;

        if (!IsHandleCreated)
            return;

        WindowAppearance.ApplyTitleBar(this, DarkMode);
        var acrylic = WindowAppearance.ApplyBackdrop(this, appearance.TransparentBackground);
        Padding = acrylic ? new Padding(WindowAppearance.FrameWidth) : Padding.Empty;
        if (acrylic)
        {
            // Only the reserved frame is glass. Keep every child on an opaque palette.
            BackColor = Color.Black;
        }

        tabs.Invalidate();
    }

    private void DrawTab(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= tabs.TabCount)
            return;

        var selected = e.Index == tabs.SelectedIndex;
        var highContrast = SystemInformation.HighContrast;
        var palette = WindowAppearance.Colors(appearance.Scheme);
        var surface = highContrast ? SystemColors.Control : DarkMode
            ? palette.Tab : Color.FromArgb(234, 238, 245);
        using var background = new SolidBrush(selected && !highContrast ? (DarkMode ? palette.Selected : Color.FromArgb(222, 234, 255)) : surface);
        var face = e.Bounds;
        face.Inflate(-1, 0);
        e.Graphics.FillRectangle(background, face);
        if (selected)
        {
            using var accent = new SolidBrush(highContrast ? SystemColors.Highlight :
                DarkMode ? palette.Highlight : Color.FromArgb(58, 92, 192));
            e.Graphics.FillRectangle(accent, face.X, face.Bottom - 2, face.Width, 2);
        }

        var close = tabs.CloseBounds(e.Index);
        var caption = Rectangle.FromLTRB(e.Bounds.Left + 8, e.Bounds.Top, close.Left - 3, e.Bounds.Bottom);
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
        var page = tabs.TabPages[e.Index];
        var marker = page.Controls.Count > 0 ? page.Controls[0] switch
        {
            TextItemView { Processing: true } or ImageItemView { Processing: true } => "処理中",
            TextItemView => "T",
            _ => "▧"
        } : page.Tag is WorkspaceItem { ImageId: null } ? "T" : "▧";
        TextRenderer.DrawText(e.Graphics, $"{(IsFileDirty(page) ? "● " : "")}{(marked.Contains(page) ? "✓" : "")}{(pinned.Contains(page) ? "◆" : "")}{(Temporary(page) ? "一時 " : "")}{marker}  {page.Text}", tabs.Font, caption, tabs.ForeColor, flags);
        TextRenderer.DrawText(e.Graphics, "×", tabs.Font, close, tabs.ForeColor,
            flags | TextFormatFlags.HorizontalCenter);
        if ((e.State & DrawItemState.Focus) != 0)
            e.DrawFocusRectangle();
    }

    internal void ActivateAndImport(bool quick = false)
    {
        previousWindow = GetForegroundWindow();
        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Normal;
        Activate();
        if (quick) ToggleQuick(true);
        else AddClipboardItem();
    }

    private string InstallImportShortcut()
    {
        try
        {
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException("ClipAIの実行ファイルが見つかりません。");
            ClipboardActivation.InstallShortcut(Environment.GetFolderPath(Environment.SpecialFolder.Programs), executable);
            ClipboardActivation.InstallShortcut(Environment.GetFolderPath(Environment.SpecialFolder.Programs), executable, true);
            return "Ctrl+Alt+Shift+V / Q を登録しました";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or
                                   InvalidOperationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return "ショートカットを設定できませんでした";
        }
    }

    private void AddClipboardItem() => ImportClipboard(false);

    internal void ImportClipboard(bool temporary)
    {
        try
        {
            var clipboard = Clipboard.GetDataObject();
            if (clipboard?.GetData(DataFormats.Bitmap, autoConvert: true) is Image bitmap)
            {
                AddItem("画像", CreateImageView(bitmap), temporary: temporary);
                return;
            }

            // Some screenshot tools publish PNG without a Windows bitmap format.
            var unreadablePng = false;
            if (clipboard?.GetData("PNG", autoConvert: false) is Stream png)
            {
                Bitmap? image = null;
                try
                {
                    using (png)
                    using (var decoded = Image.FromStream(png))
                        image = new Bitmap(decoded);
                }
                catch (Exception ex) when (ex is ArgumentException or ExternalException or IOException)
                {
                    unreadablePng = true;
                }

                if (image is not null)
                {
                    AddItem("画像", CreateImageView(image), temporary: temporary);
                    return;
                }
            }

            if (clipboard?.GetData(DataFormats.UnicodeText, autoConvert: true) is string { Length: > 0 } text)
            {
                var editor = new TextItemView(text, editText);
                var formats = new Dictionary<string, string>();
                if (clipboard.GetData(DataFormats.Html, autoConvert: false) is string { Length: > 0 } html)
                    formats[DataFormats.Html] = html;
                if (clipboard.GetData(DataFormats.Rtf, autoConvert: false) is string { Length: > 0 } rtf)
                    formats[DataFormats.Rtf] = rtf;
                editor.OfferFormats(text, formats);
                AddItem("テキスト", editor, temporary: temporary);
                return;
            }

            status.Text = unreadablePng ? "クリップボードの画像を読み込めませんでした"
                : "クリップボードに画像やテキストがありません";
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
        new(image, () => appearance.Llm, readImageText, (origin, text) =>
        {
            var select = tabs.SelectedTab?.Controls.Contains(origin) == true;
            var initial = new WorkspaceItem("", text, "", text, true, null);
            var output = new TextItemView(text, editText, initial);
            AddItem("抽出テキスト", output, select, origin.IsTemporary);
            ConnectOcr(origin, output);
            if (origin.ConsumeOcrCopyAndReturn() && select)
                BeginInvoke((Action)CopyAndReturn);
        }, id) { OwnerWindow = this };

    private void AddItem(string label, Control view, bool select = true, bool temporary = false, bool dirty = true)
    {
        var name = view switch
        {
            TextItemView text => text.SuggestedTitle(),
            ImageItemView image => $"画像 {image.Image.Width}×{image.Image.Height}",
            _ => ""
        };
        var number = nextItemNumber++;
        AttachItem(temporary ? "一時" : name.Length == 0 ? $"{label} {number}" : name, view, select: select, temporary: temporary, dirty: dirty);
        if (select && tabs.SelectedTab is { } page && previousWindow != IntPtr.Zero &&
            GetWindowThreadProcessId(previousWindow, out var pid) != 0 && pid != Environment.ProcessId)
            origins[page] = (previousWindow, pid);
        if (select)
            previousWindow = IntPtr.Zero;
        ScheduleWorkspaceSave();
    }

    private void AttachItem(string title, Control? view, WorkspaceItem? deferredImage = null, bool select = true,
        bool temporary = false, bool dirty = true)
    {
        if (view is TextItemView textView)
        {
            textView.OwnerWindow = this;
            textView.IsTemporary = temporary;
            textView.ApplyEditorOptions(appearance, true);
            textView.SetSavedInstruction(appearance.SavedInstruction);
            textView.WorkspaceChanged += ScheduleWorkspaceSave;
        }
        if (view is ImageItemView image) image.IsTemporary = temporary;
        var item = new TabPage(title) { Name = temporary ? "private" : "", ToolTipText = title, Tag = deferredImage };
        RegisterFileState(item, deferredImage, dirty);
        if (view is TextItemView body)
            body.BodyChanged += () => MarkFileDirty(item);
        if (view is not null)
            item.Controls.Add(view);
        item.UseVisualStyleBackColor = !DarkMode;
        WindowAppearance.ApplyPalette(item, DarkMode);
        tabs.TabPages.Add(item);
        if (select)
            tabs.SelectedTab = item;
        RefreshToolbar();
        status.Text = "";
        if (select) UpdateFileStatus();
    }

    private void MaterializeText()
    {
        if (!workspaceReady || tabs.SelectedTab is not { Tag: WorkspaceItem { ImageId: null } item } page ||
            page.Controls.Count != 0)
            return;
        var view = new TextItemView(item.Source!, editText, item);
        view.OwnerWindow = this;
        view.ApplyEditorOptions(appearance, true);
        view.SetSavedInstruction(appearance.SavedInstruction);
        view.WorkspaceChanged += ScheduleWorkspaceSave;
        view.BodyChanged += () => MarkFileDirty(page);
        page.Controls.Add(view);
        page.Tag = null;
        WindowAppearance.ApplyPalette(view, DarkMode);
    }

    private bool RestoreWorkspace(string? directory)
    {
        if (directory is null)
            return false;

        if (appearance.Llm.BusinessMode)
        {
            workspaceSuppressedUntilRestart = true;
            workspaceReady = true;
            ShowSaveStatus("業務モード: 自動保存・復元は無効です（既存データは保持）");
            return false;
        }


        try
        {
            workspace = new WorkspaceStore(directory);
            var snapshot = workspace.Load();
            if (snapshot is not null)
            {
                if (migrateAppearance)
                {
                    appearance = new AppSettings(snapshot.DarkMode, snapshot.TransparentBackground);
                    TrySaveAppearance(appearance);
                }
                savedImages = snapshot.Items.Select(item => item.ImageId).OfType<Guid>().ToHashSet();
                nextItemNumber = snapshot.NextItemNumber;
                foreach (var item in snapshot.Items)
                    AttachItem(item.Title, null, item, select: false, dirty: item.FileDirty);

                if (tabs.TabCount > 0)
                    tabs.SelectedIndex = Math.Clamp(snapshot.SelectedIndex, 0, tabs.TabCount - 1);
            }

            workspaceReady = true;
            MaterializeText();
            RefreshToolbar();
            return snapshot is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or ExternalException)
        {

            workspace?.Dispose();
            workspace = null;
            ShowSaveStatus("作業を復元できません。自動保存は停止中です。");
            return false;
        }
    }

    private async Task LoadSelectedImageAsync()
    {
        if (!workspaceReady || loadingRestoredImage || workspace is not { } store ||
            tabs.SelectedTab is not { } tab || tab.Controls.Count != 0 ||
            tab.Tag is not WorkspaceItem { ImageId: { } id })
            return;

        var loading = new Label
        {
            Dock = DockStyle.Fill,
            Text = "画像を読み込み中…",
            TextAlign = ContentAlignment.MiddleCenter
        };
        WindowAppearance.ApplyPalette(loading, DarkMode);
        tab.Controls.Add(loading);

        // Only one restored image is decoded at a time, even when tabs are switched rapidly.
        loadingRestoredImage = true;
        Bitmap? image = null;
        try
        {
            try { image = await Task.Run(() => store.LoadImage(id)).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or ExternalException) { }

            await InvokeAsync(() =>
            {
                loadingRestoredImage = false;
                if (!tab.IsDisposed)
                {
                    if (image is null)
                    {
                        loading.Text = "保存された画像を復元できませんでした";
                        var retry = new Button { Text = "画像を再読み込み", Dock = DockStyle.Bottom, AutoSize = true };
                        WindowAppearance.ApplyPalette(retry, DarkMode);
                        retry.Click += async (_, _) =>
                        {
                            retry.Dispose();
                            loading.Dispose();
                            await LoadSelectedImageAsync();
                        };
                        tab.Controls.Add(retry);
                    }
                    else
                    {
                        tab.Controls.Remove(loading);
                        loading.Dispose();
                        var view = CreateImageView(image, id);
                        image = null; // Ownership now belongs to the tab.
                        WindowAppearance.ApplyPalette(view, DarkMode);
                        tab.Controls.Add(view);
                        RefreshToolbar();
                    }
                }

                _ = LoadSelectedImageAsync();
            });
        }
        catch (InvalidOperationException) when (IsDisposed || Disposing || !IsHandleCreated) { }
        finally
        {
            image?.Dispose();
        }
    }

    private void ScheduleWorkspaceSave()
    {
        if (!workspaceReady || appearance.Llm.BusinessMode || workspaceSuppressedUntilRestart)
            return;

        workspaceDirty = true;
        canRetrySave = true;
        if (savingWorkspace is null && !saveTimer.Enabled)
        {
            saveTimer.Interval = SaveInterval;
            saveTimer.Start();
        }
    }

    private async Task SaveInBackgroundAsync()
    {
        saveTimer.Stop();
        var pending = StartWorkspaceSave();
        if (pending is null)
        {
            RetryWorkspaceSave();
            return;
        }

        await pending.ConfigureAwait(false);
        try
        {
            await InvokeAsync(() =>
            {
                if (IsDisposed || Disposing || !ReferenceEquals(savingWorkspace, pending))
                    return;

                var changedWhileSaving = workspaceDirty;
                CompleteWorkspaceSave(pending);
                if (changedWhileSaving)
                    ScheduleWorkspaceSave();
                else
                    RetryWorkspaceSave();
            });
        }
        catch (InvalidOperationException) when (IsDisposed || Disposing || !IsHandleCreated) { }
    }

    private void RetryWorkspaceSave()
    {
        // One retry per set of changes keeps a persistent failure from causing background churn.
        if (!workspaceDirty || !canRetrySave)
            return;

        canRetrySave = false;
        saveTimer.Interval = SaveRetryInterval;
        saveTimer.Start();
    }

    private void FlushWorkspace()
    {
        saveTimer.Stop();
        if (savingWorkspace is { } pending)
            CompleteWorkspaceSave(pending);
        if (StartWorkspaceSave() is { } latest)
            CompleteWorkspaceSave(latest);
    }

    private Task<bool>? StartWorkspaceSave()
    {
        if (appearance.Llm.BusinessMode || workspaceSuppressedUntilRestart || !workspaceDirty ||
            workspace is not { } store || savingWorkspace is not null)
            return null;

        var items = new List<WorkspaceItem>(tabs.TabCount);
        var images = new List<(Guid Id, Image Image)>();
        try
        {
            foreach (TabPage tab in tabs.TabPages)
            {
                if (Temporary(tab)) continue;
                var view = View(tab);
                if (view is ImageItemView image)
                {
                    // The writer owns these copies. The live image can still be painted or closed.
                    if (!savedImages.Contains(image.Id))
                        images.Add((image.Id, (Image)image.Image.Clone()));
                    items.Add(CaptureFileState(tab, new WorkspaceItem(tab.Text, null, "", "", false, image.Id)));
                }
                else if (view is TextItemView text)
                    items.Add(CaptureFileState(tab, text.CaptureWorkspaceItem(tab.Text)));
                else if (tab.Tag is WorkspaceItem deferredImage)
                    items.Add(CaptureFileState(tab, deferredImage with { Title = tab.Text }));
            }
        }
        catch (Exception ex) when (ex is ExternalException or ArgumentException)
        {
            foreach (var image in images)
                image.Image.Dispose();
            ShowSaveStatus("作業を自動保存できませんでした。");
            return null;
        }

        var snapshot = new WorkspaceSnapshot(Math.Max(0, tabs.TabPages.Cast<TabPage>().Take(tabs.SelectedIndex).Count(t => !Temporary(t))), nextItemNumber, items);
        var imageIds = items.Select(item => item.ImageId).OfType<Guid>().ToHashSet();
        workspaceDirty = false;
        var retained = closed.Select(entry => entry.Item.ImageId).OfType<Guid>().ToArray();
        savingImageIds = imageIds;
        return savingWorkspace = Task.Run(() =>
        {
            try
            {
                beforeWorkspaceSave?.Invoke();
                foreach (var image in images)
                    store.SaveImage(image.Id, image.Image);
                store.Save(snapshot, retained);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException or ArgumentException)
            {
                return false;
            }
            finally
            {
                foreach (var image in images)
                    image.Image.Dispose();
            }
        });
    }

    private void CompleteWorkspaceSave(Task<bool> pending)
    {
        var saved = pending.GetAwaiter().GetResult();
        savingWorkspace = null;
        if (saved)
        {
            savedImages = savingImageIds;
            saveStatus.Visible = false;
        }
        else
        {
            workspaceDirty = true;
            ShowSaveStatus("作業を自動保存できませんでした。");
        }
    }

    private void ShowSaveStatus(string message)
    {
        saveStatus.Text = message;
        saveStatus.Visible = true;
    }

    private void ApplyWorkspacePolicy(bool wasBusinessMode)
    {
        if (wasBusinessMode == appearance.Llm.BusinessMode || workspaceDirectory is null)
            return;

        if (appearance.Llm.BusinessMode)
        {
            workspaceSuppressedUntilRestart = true;
            saveTimer.Stop();
            if (savingWorkspace is { } pending)
                CompleteWorkspaceSave(pending);
            workspaceDirty = false;
            canRetrySave = false;
            workspace?.Dispose();
            workspace = null;
            savedImages.Clear();
            ClearClosed(false);
            ShowSaveStatus("業務モード: 自動保存・復元は無効です（既存データは保持）");
            return;
        }

        // Tabs opened while business mode was active must not flow into the normal workspace.
        // Keep the live session intact and resume persistence only in a new process.
        workspaceSuppressedUntilRestart = true;
        workspaceDirty = false;
        canRetrySave = false;
        workspace?.Dispose();
        workspace = null;
        ShowSaveStatus("通常モード: 自動保存・復元は次回起動から再開します");
    }
}
