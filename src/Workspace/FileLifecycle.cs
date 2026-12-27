using System.Drawing.Imaging;
using System.Security.Cryptography;
using System.Text;

internal sealed partial class PreviewForm
{
    private const long MaxTextFileBytes = 4L * 1024 * 1024;
    private const long MaxImageFileBytes = 32L * 1024 * 1024;
    private const int LargeAiCharacters = 100_000;

    private sealed class TabFileState
    {
        internal string? Path;
        internal string EncodingName = "utf-8";
        internal string NewLine = "CRLF";
        internal long LastWriteUtc;
        internal long Length;
        internal bool Dirty;
    }

    internal sealed record TextFileData(string Text, string EncodingName, string NewLine, long LastWriteUtc, long Length);

    private readonly Dictionary<TabPage, TabFileState> fileStates = [];
    internal Func<string, DialogResult>? FileDecision;

    private TabFileState FileState(TabPage page)
    {
        if (!fileStates.TryGetValue(page, out var state))
            fileStates[page] = state = new TabFileState { Dirty = true };
        return state;
    }

    private void RegisterFileState(TabPage page, WorkspaceItem? restored, bool dirty)
    {
        fileStates[page] = new TabFileState
        {
            Path = string.IsNullOrWhiteSpace(restored?.FilePath) ? null : restored.FilePath,
            EncodingName = restored?.FileEncoding is "utf-8-bom" or "utf-16le" or "shift_jis" ? restored.FileEncoding : "utf-8",
            NewLine = restored?.FileNewLine == "LF" ? "LF" : "CRLF",
            LastWriteUtc = restored?.FileLastWriteUtc ?? 0,
            Length = restored?.FileLength ?? 0,
            Dirty = restored?.FileDirty ?? dirty
        };
    }

    private WorkspaceItem CaptureFileState(TabPage page, WorkspaceItem item)
    {
        if (!fileStates.TryGetValue(page, out var state))
            return item;
        return item with
        {
            FilePath = state.Path,
            FileEncoding = state.EncodingName,
            FileNewLine = state.NewLine,
            FileLastWriteUtc = state.LastWriteUtc,
            FileLength = state.Length,
            FileDirty = state.Dirty
        };
    }

    private void MarkFileDirty(TabPage page)
    {
        if (page.IsDisposed) return;
        var state = FileState(page);
        if (!state.Dirty)
        {
            state.Dirty = true;
            tabs.Invalidate();
        }
        if (tabs.SelectedTab == page) UpdateFileStatus();
        ScheduleWorkspaceSave();
    }

    internal void MarkImageDirty(ImageItemView view)
    {
        var page = tabs.TabPages.Cast<TabPage>().FirstOrDefault(p => View(p) == view);
        if (page is not null) MarkFileDirty(page);
    }

    private bool IsFileDirty(TabPage page) => fileStates.TryGetValue(page, out var state) && state.Dirty;

    private void UpdateFileStatus()
    {
        if (tabs.SelectedTab is not { } page || !fileStates.TryGetValue(page, out var state))
            return;
        var name = state.Path is null ? "未保存" : Path.GetFileName(state.Path);
        var format = View(page) is ImageItemView ? "PNG" :
            state.EncodingName switch { "utf-8-bom" => "UTF-8 BOM", "utf-16le" => "UTF-16LE BOM", "shift_jis" => "Shift_JIS", _ => "UTF-8" };
        status.Text = $"{(state.Dirty ? "● " : "")}{name}  ·  {format}{(View(page) is TextItemView ? "  ·  " + state.NewLine : "")}";
        page.ToolTipText = state.Path ?? page.Text;
    }

    internal void OpenFiles()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "ファイルを開く", Multiselect = true, RestoreDirectory = true,
            Filter = "対応ファイル|*.txt;*.log;*.md;*.markdown;*.json;*.csv;*.png;*.jpg;*.jpeg|テキスト|*.txt;*.log;*.md;*.markdown;*.json;*.csv|画像|*.png;*.jpg;*.jpeg"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        foreach (var path in dialog.FileNames)
            _ = ImportFileAsync(path, associate: true);
    }

    private bool SelectAssociatedFile(string path)
    {
        var fullPath = Path.GetFullPath(path);
        foreach (var pair in fileStates)
        {
            if (pair.Key.IsDisposed || !tabs.TabPages.Contains(pair.Key) || pair.Value.Path is null ||
                !string.Equals(pair.Value.Path, fullPath, StringComparison.OrdinalIgnoreCase))
                continue;
            tabs.SelectedTab = pair.Key;
            AddRecent(fullPath);
            status.Text = $"既に開いています  ·  {Path.GetFileName(fullPath)}";
            return true;
        }
        return false;
    }

    internal void OpenRecent(string path)
    {
        if (!File.Exists(path))
        {
            status.Text = "最近使ったファイルが見つかりません";
            RemoveRecent(path);
            return;
        }
        _ = ImportFileAsync(path, associate: true);
    }

    internal string[] RecentFiles() => appearance.RecentFiles.ReplaceLineEndings("\n")
        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private void AddRecent(string path)
    {
        var full = Path.GetFullPath(path);
        var recent = RecentFiles().Where(p => !string.Equals(p, full, StringComparison.OrdinalIgnoreCase)).Prepend(full).Take(10);
        var changed = appearance with { RecentFiles = string.Join("\n", recent) };
        if (TrySaveAppearance(changed)) appearance = changed;
    }

    private void RemoveRecent(string path)
    {
        var changed = appearance with
        {
            RecentFiles = string.Join("\n", RecentFiles().Where(p => !string.Equals(p, path, StringComparison.OrdinalIgnoreCase)))
        };
        if (TrySaveAppearance(changed)) appearance = changed;
    }

    internal void SaveTab() => TrySavePage(tabs.SelectedTab, saveAs: false);
    internal void SaveTabAs() => TrySavePage(tabs.SelectedTab, saveAs: true);

    private bool TrySavePage(TabPage? page, bool saveAs, string? testPath = null)
    {
        if (page is null || page.IsDisposed) return false;
        var editor = View(page) as TextItemView;
        var picture = View(page) as ImageItemView;
        var note = View(page) as MixedNote;
        if (editor is null && picture is null && note is null) return false;
        var state = FileState(page);
        var path = saveAs ? null : state.Path;
        if (testPath is not null)
            path = testPath;
        else if (path is null)
        {
            using var dialog = new SaveFileDialog
            {
                Title = note is null ? "名前を付けて保存" : "画像メモをRTFに書き出す",
                AddExtension = true, OverwritePrompt = true, RestoreDirectory = true,
                Filter = note is not null ? "画像付きメモ (*.rtf)|*.rtf" :
                    picture is null ? "テキスト (*.txt)|*.txt|Markdown (*.md)|*.md" : "PNG (*.png)|*.png",
                FileName = state.Path is null ? page.Text : Path.GetFileName(state.Path)
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return false;
            path = dialog.FileName;
        }

        if (!saveAs && testPath is null && state.Path is not null && ExternalFileChanged(state))
        {
            var choice = Decide($"「{Path.GetFileName(state.Path)}」は外部で変更されています。\n\nはい: ClipAIの内容で上書き\nいいえ: 外部の内容を再読み込み\nキャンセル: 保存しない");
            if (choice == DialogResult.No)
            {
                ReloadPage(page, state);
                return false;
            }
            if (choice != DialogResult.Yes) return false;
        }

        try
        {
            if (note is not null && !string.Equals(Path.GetExtension(path), ".rtf", StringComparison.OrdinalIgnoreCase))
            {
                status.Text = "画像を保持するには .rtf で保存してください。";
                return false;
            }
            BackupExisting(path);
            ExportFile(path, note?.DocumentRtf ?? editor?.ExportText, picture?.Image, state.EncodingName, state.NewLine);
            if (note is null)
            {
                BindFile(page, path, state.EncodingName, state.NewLine, dirty: false);
                AddRecent(path);
            }
            else
            {
                state.Dirty = false;
                tabs.Invalidate();
            }
            status.Text = $"{(note is null ? "保存" : "RTFに書き出し")}しました  ·  {Path.GetFileName(path)}";
            ScheduleWorkspaceSave();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException or
                                   ArgumentException or NotSupportedException or OutOfMemoryException)
        {
            MessageBox.Show(this, ex.Message, "保存できませんでした", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }

    internal bool SaveTabTo(string path) => TrySavePage(tabs.SelectedTab, saveAs: true, testPath: path);

    private void BindFile(TabPage page, string path, string encodingName, string newLine, bool dirty)
    {
        var info = new FileInfo(path);
        var state = FileState(page);
        state.Path = info.FullName;
        state.EncodingName = encodingName;
        state.NewLine = newLine;
        state.LastWriteUtc = info.LastWriteTimeUtc.Ticks;
        state.Length = info.Length;
        state.Dirty = dirty;
        page.ToolTipText = info.FullName;
        tabs.Invalidate();
        UpdateFileStatus();
    }

    private static bool ExternalFileChanged(TabFileState state)
    {
        if (state.Path is null || !File.Exists(state.Path)) return true;
        var info = new FileInfo(state.Path);
        return info.LastWriteTimeUtc.Ticks != state.LastWriteUtc || info.Length != state.Length;
    }

    private void ReloadPage(TabPage page, TabFileState state)
    {
        if (state.Path is null) return;
        try
        {
            if (View(page) is TextItemView editor)
            {
                var data = ReadTextFileAsync(state.Path).GetAwaiter().GetResult();
                editor.ReplaceFromFile(data.Text);
                BindFile(page, state.Path, data.EncodingName, data.NewLine, dirty: false);
            }
            else if (View(page) is ImageItemView picture)
            {
                using var source = Image.FromFile(state.Path);
                if ((long)source.Width * source.Height > 32_000_000) throw new InvalidDataException("画像が大きすぎます。");
                picture.ReplaceFromFile(new Bitmap(source));
                BindFile(page, state.Path, "png", "", dirty: false);
            }
            status.Text = "外部の変更を再読み込みしました";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                   InvalidDataException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
        {
            status.Text = $"再読み込みできません（{ex.GetType().Name}）";
        }
    }

    private DialogResult Decide(string message) => FileDecision?.Invoke(message) ??
        MessageBox.Show(this, message, "ClipAI", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button3);

    private bool ConfirmCloseFile(TabPage page)
    {
        if (!IsFileDirty(page)) return true;
        var message = View(page) is MixedNote
            ? $"「{page.Text}」を閉じますか？\n\nはい: 画像付きRTFを書き出して閉じる（外部アプリで開くためのファイルです）\nいいえ: 書き出さずに閉じる\nキャンセル: 閉じない"
            : $"「{page.Text}」には保存していない変更があります。\n\nはい: 保存して閉じる\nいいえ: 保存せず閉じる\nキャンセル: 閉じない";
        var choice = Decide(message);
        return choice == DialogResult.No || (choice == DialogResult.Yes && TrySavePage(page, saveAs: false));
    }

    internal void SetFileEncoding(string name)
    {
        if (tabs.SelectedTab is not { } page || View(page) is not TextItemView) return;
        var state = FileState(page);
        if (state.EncodingName == name) return;
        state.EncodingName = name;
        MarkFileDirty(page);
    }

    internal void SetFileNewLine(string name)
    {
        if (tabs.SelectedTab is not { } page || View(page) is not TextItemView) return;
        var state = FileState(page);
        if (state.NewLine == name) return;
        state.NewLine = name;
        MarkFileDirty(page);
    }

    internal bool FileEncodingIs(string name) => tabs.SelectedTab is { } page && FileState(page).EncodingName == name;
    internal bool FileNewLineIs(string name) => tabs.SelectedTab is { } page && FileState(page).NewLine == name;
    internal bool HasBoundTextFile => tabs.SelectedTab is { } page && View(page) is TextItemView && FileState(page).Path is not null;
    internal bool HasBoundFile => tabs.SelectedTab is { } page && FileState(page).Path is not null;
    internal bool CanRestorePreviousSave => HasBoundFile;
    internal bool IsCurrentFileDirty => tabs.SelectedTab is { } page && IsFileDirty(page);
    internal string? CurrentFilePath => tabs.SelectedTab is { } page ? FileState(page).Path : null;

    internal async void CompareWithSavedFile()
    {
        if (tabs.SelectedTab is not { } page || View(page) is not TextItemView editor) return;
        var state = FileState(page);
        if (state.Path is null) return;
        try
        {
            var saved = await ReadTextFileAsync(state.Path);
            if (!page.IsDisposed) editor.ShowDiff(saved.Text, "保存済み");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or DecoderFallbackException)
        {
            status.Text = $"保存済みファイルを読めません（{ex.GetType().Name}）";
        }
    }

    internal void RestorePreviousSave()
    {
        if (tabs.SelectedTab is not { } page) return;
        var state = FileState(page);
        if (state.Path is null || LatestBackup(state.Path) is not { } backup)
        {
            status.Text = "復元できる保存履歴がありません";
            return;
        }
        try
        {
            if (View(page) is TextItemView editor)
                editor.ReplaceFromFile(ReadTextFileAsync(backup).GetAwaiter().GetResult().Text);
            else if (View(page) is ImageItemView picture)
            {
                using var source = Image.FromFile(backup);
                picture.ReplaceFromFile(new Bitmap(source));
            }
            MarkFileDirty(page);
            status.Text = "前回保存前の内容を復元しました。Ctrl+Sで確定できます";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                   InvalidDataException or OutOfMemoryException or System.Runtime.InteropServices.ExternalException)
        {
            status.Text = $"保存履歴を復元できません（{ex.GetType().Name}）";
        }
    }

    internal bool ConfirmLargeAiSend(int characters)
    {
        if (characters <= LargeAiCharacters) return true;
        var estimate = Math.Max(1, characters / 4);
        return Decide($"{characters:N0}文字（概算{estimate:N0}トークン）を外部AIへ送信します。続けますか？") == DialogResult.Yes;
    }

    private string HistoryRoot()
    {
        var root = settingsPath is null
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClipAI", "FileHistory")
            : Path.Combine(Path.GetDirectoryName(settingsPath)!, "FileHistory");
        Directory.CreateDirectory(root);
        return root;
    }

    private string HistoryDirectory(string path)
    {
        var normalized = Path.GetFullPath(path).ToUpperInvariant();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
        return Path.Combine(HistoryRoot(), key);
    }

    private void BackupExisting(string path)
    {
        if (!File.Exists(path)) return;
        var directory = HistoryDirectory(path);
        Directory.CreateDirectory(directory);
        var backup = Path.Combine(directory, $"{DateTime.UtcNow:yyyyMMddHHmmssfff}{Path.GetExtension(path)}");
        File.Copy(path, backup, overwrite: false);
        foreach (var old in Directory.EnumerateFiles(directory).OrderByDescending(File.GetCreationTimeUtc).Skip(5))
        {
            try { File.Delete(old); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private string? LatestBackup(string path)
    {
        var directory = HistoryDirectory(path);
        return Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory).OrderByDescending(File.GetCreationTimeUtc).FirstOrDefault()
            : null;
    }

    internal static async Task<TextFileData> ReadTextFileAsync(string path)
    {
        var info = new FileInfo(path);
        if (info.Length > MaxTextFileBytes)
            throw new InvalidDataException($"テキストは{MaxTextFileBytes / 1024 / 1024} MiBまで開けます（現在 {info.Length:N0} bytes）。");
        var bytes = await File.ReadAllBytesAsync(path);
        string text;
        string encoding;
        if (bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
        {
            text = new UTF8Encoding(true, true).GetString(bytes, 3, bytes.Length - 3);
            encoding = "utf-8-bom";
        }
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE }))
        {
            if ((bytes.Length - 2) % 2 != 0)
                throw new InvalidDataException("壊れたUTF-16LEファイルは開けません。");
            text = new UnicodeEncoding(false, true, true).GetString(bytes, 2, bytes.Length - 2);
            encoding = "utf-16le";
        }
        else
        {
            try
            {
                text = new UTF8Encoding(false, true).GetString(bytes);
                encoding = "utf-8";
            }
            catch (DecoderFallbackException)
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                text = Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetString(bytes);
                encoding = "shift_jis";
            }
        }
        if (text.Contains('\0')) throw new InvalidDataException("バイナリファイルは開けません。");
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "CRLF" : "LF";
        info.Refresh();
        return new TextFileData(text, encoding, newline, info.LastWriteTimeUtc.Ticks, info.Length);
    }
}
