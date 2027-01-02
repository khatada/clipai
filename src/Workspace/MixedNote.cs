using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

internal sealed class MixedNote : RichTextBox
{
    private const int MaxEmbeddedRtfCharacters = 4 * 1024 * 1024;
    private string? savedRtf;
    private string? findQuery;

    internal bool CanFindAgain => findQuery is not null;
    internal bool IsTemporary;
    internal Action<TimeSpan, TimeSpan, TimeSpan>? PicturePasteMeasured;
    internal MixedNote(string? rtf = null)
    {
        Dock = DockStyle.Fill;
        AccessibleName = "画像メモ本文";
        DetectUrls = false;
        AcceptsTab = true;
        Font = WindowAppearance.BodyFont;
        if (rtf is not null) Rtf = rtf;
        savedRtf = rtf;
        TextChanged += (_, _) => savedRtf = null;
        ClearUndo();
        var menu = new ContextMenuStrip();
        var copyPicture = menu.Items.Add("選択した画像を原寸でコピー");
        copyPicture.Click += (_, _) =>
        {
            if (!CopySelectedPicture()) System.Media.SystemSounds.Beep.Play();
        };
        menu.Opening += (_, _) => copyPicture.Enabled = SelectionLength == 1;
        ContextMenuStrip = menu;
        Disposed += (_, _) => menu.Dispose();
    }

    internal WorkspaceItem CaptureWorkspaceItem(string title) =>
        new(title, "", "", "", false, null, NoteRtf: DocumentRtf);

    internal string DocumentRtf => savedRtf ??= CaptureRtf();

    private string CaptureRtf()
    {
        using var stream = new MemoryStream();
        SaveFile(stream, RichTextBoxStreamType.RichText);
        var bytes = stream.GetBuffer().AsSpan(0, checked((int)stream.Length));
        // Preserve the framework's native code-page handling for non-ASCII output.
        if (!Ascii.IsValid(bytes))
            return Rtf ?? throw new InvalidOperationException("画像メモを取得できません。");
        return Encoding.ASCII.GetString(bytes);
    }

    internal bool CopySelectedPicture()
    {
        if (SelectionLength != 1 || SelectedRtf is not { } rtf) return false;
        try
        {
            var picture = Regex.Match(rtf, @"\\pngblip(?:\\[a-z]+-?\d*\s*|\s)*(?<hex>89504e470d0a1a0a[0-9a-f\s]*)\}",
                RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking, TimeSpan.FromSeconds(1));
            if (!picture.Success) return false;
            var hex = picture.Groups["hex"].Value;
            using var source = new MemoryStream(Convert.FromHexString(string.Concat(hex.Where(c => !char.IsWhiteSpace(c)))));
            using var image = Image.FromStream(source);
            WriteClipboard(() => Clipboard.SetImage(image));
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or ExternalException or RegexMatchTimeoutException or InvalidOperationException)
        {
            return false;
        }
    }

    private void WriteClipboard(Action write)
    {
        if (FindForm() is PreviewForm owner)
            owner.WriteClipboard(write, IsTemporary);
        else if (!IsTemporary)
            write();
        else
            throw new InvalidOperationException("一時画像メモの履歴除外を設定できませんでした。");
    }

    private void CopyTemporarySelection(bool cut)
    {
        if (SelectionLength == 0) return;
        try
        {
            if (!CopySelectedPicture())
            {
                var data = new DataObject();
                data.SetData(DataFormats.UnicodeText, SelectedText);
                if (SelectedRtf is { } rtf) data.SetData(DataFormats.Rtf, rtf);
                WriteClipboard(() => Clipboard.SetDataObject(data, true));
            }
            if (cut && !ReadOnly) SelectedText = "";
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException)
        {
            System.Media.SystemSounds.Beep.Play();
        }
    }

    internal void ShowFind()
    {
        var selected = SelectedText.Trim();
        var initial = selected.Length > 0 ? selected : findQuery ?? "";
        if (QuickDialog.Input(this, "画像メモを検索", initial) is not { Length: > 0 } query)
            return;
        findQuery = query;
        FindAgain();
    }

    internal void FindAgain()
    {
        if (findQuery is { } query && !FindNextText(query))
            MessageBox.Show(this, "一致する文章が見つかりませんでした。", "画像メモを検索",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    internal void FindPrevious()
    {
        if (findQuery is not { } query || TextLength == 0) return;
        Focus();
        var end = SelectionStart;
        if (end > 0 && Find(query, 0, end, RichTextBoxFinds.Reverse) >= 0)
            return;
        if (Find(query, RichTextBoxFinds.Reverse) < 0)
            MessageBox.Show(this, "一致する文章が見つかりませんでした。", "画像メモを検索",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    internal bool FindNextText(string query)
    {
        if (query.Length == 0) return false;
        findQuery = query;
        if (TextLength == 0) return false;
        Focus();
        var start = SelectionStart + SelectionLength;
        if (start < TextLength && Find(query, start, RichTextBoxFinds.None) >= 0)
            return true;
        return start > 0 && Find(query, RichTextBoxFinds.None) >= 0;
    }

    internal void PasteContent()
    {
        try
        {
            using var image = Clipboard.GetImage();
            if (image is null)
            {
                var text = Clipboard.GetText();
                if (text.Length > 0) SelectedText = text;
                return;
            }

            if (!TryPastePicture(image)) ShowPictureLimit();
        }
        catch (ExternalException)
        {
            System.Media.SystemSounds.Beep.Play();
        }
    }

    internal bool TryPastePicture(Image image)
    {
        if ((long)image.Width * image.Height > 32_000_000) return false;
        var measure = PicturePasteMeasured;
        var started = measure is null ? 0 : Stopwatch.GetTimestamp();
        using var png = new MemoryStream();
        image.Save(png, ImageFormat.Png);
        var encoded = measure is null ? 0 : Stopwatch.GetTimestamp();
        // Leave room for hex encoding, line breaks, and picture properties.
        var estimatedRtfLength = png.Length * 3 + 1024;
        if (estimatedRtfLength > MaxEmbeddedRtfCharacters ||
            DocumentRtf.Length + estimatedRtfLength > MaxEmbeddedRtfCharacters) return false;
        var checkedCapacity = measure is null ? 0 : Stopwatch.GetTimestamp();
        var scale = Math.Min(1d, Math.Max(100, ClientSize.Width - 32) / (double)image.Width);
        var width = (int)Math.Max(1, image.Width * scale * 1440 / DeviceDpi);
        var height = (int)Math.Max(1, image.Height * scale * 1440 / DeviceDpi);
        SelectedRtf = FormattableString.Invariant(
            $@"{{\rtf1\ansi{{\pict\pngblip\picw{image.Width}\pich{image.Height}\picwgoal{width}\pichgoal{height}
{Convert.ToHexString(png.GetBuffer().AsSpan(0, (int)png.Length))}}}}}");
        measure?.Invoke(Stopwatch.GetElapsedTime(started, encoded),
            Stopwatch.GetElapsedTime(encoded, checkedCapacity), Stopwatch.GetElapsedTime(checkedCapacity));
        return true;
    }

    private void ShowPictureLimit() => MessageBox.Show(this,
        "画像メモの容量上限に達するため、貼り付けを中止しました。切り抜く範囲を小さくするか、別の画像メモに貼り付けてください。",
        "画像を貼り付けられません", MessageBoxButtons.OK, MessageBoxIcon.Information);

    protected override void WndProc(ref Message m)
    {
        if (IsTemporary && m.Msg is 0x0300 or 0x0301) // WM_CUT / WM_COPY
        {
            CopyTemporarySelection(cut: m.Msg == 0x0300);
            return;
        }
        if (m.Msg == 0x0301 && CopySelectedPicture()) // WM_COPY
            return;
        if (m.Msg == 0x0302) // WM_PASTE
        {
            PasteContent();
            return;
        }
        base.WndProc(ref m);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.F))
        {
            ShowFind();
            return true;
        }
        if (keyData == (Keys.Shift | Keys.F3) && CanFindAgain)
        {
            FindPrevious();
            return true;
        }
        if (keyData == Keys.F3 && CanFindAgain)
        {
            FindAgain();
            return true;
        }
        if (IsTemporary && keyData is (Keys.Control | Keys.C) or (Keys.Control | Keys.Insert) or
            (Keys.Control | Keys.X) or (Keys.Shift | Keys.Delete))
        {
            CopyTemporarySelection(cut: keyData is (Keys.Control | Keys.X) or (Keys.Shift | Keys.Delete));
            return true;
        }
        if ((keyData is (Keys.Control | Keys.C) or (Keys.Control | Keys.Insert)) && CopySelectedPicture())
            return true;
        if (keyData is (Keys.Control | Keys.V) or (Keys.Shift | Keys.Insert))
        {
            PasteContent();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}
