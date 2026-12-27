using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

internal sealed class MixedNote : RichTextBox
{
    private const int MaxEmbeddedRtfCharacters = 4 * 1024 * 1024;
    private string? savedRtf;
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
        foreach (var value in bytes)
            if (value > 127)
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
            Clipboard.SetImage(image);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or ExternalException or RegexMatchTimeoutException)
        {
            return false;
        }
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
        using var png = new MemoryStream();
        image.Save(png, ImageFormat.Png);
        // Leave room for hex encoding, line breaks, and picture properties.
        var estimatedRtfLength = png.Length * 3 + 1024;
        if (estimatedRtfLength > MaxEmbeddedRtfCharacters ||
            DocumentRtf.Length + estimatedRtfLength > MaxEmbeddedRtfCharacters) return false;
        var scale = Math.Min(1d, Math.Max(100, ClientSize.Width - 32) / (double)image.Width);
        var width = (int)Math.Max(1, image.Width * scale * 1440 / DeviceDpi);
        var height = (int)Math.Max(1, image.Height * scale * 1440 / DeviceDpi);
        SelectedRtf = FormattableString.Invariant(
            $@"{{\rtf1\ansi{{\pict\pngblip\picw{image.Width}\pich{image.Height}\picwgoal{width}\pichgoal{height}
{Convert.ToHexString(png.GetBuffer().AsSpan(0, (int)png.Length))}}}}}");
        return true;
    }

    private void ShowPictureLimit() => MessageBox.Show(this,
        "画像メモの容量上限に達するため、貼り付けを中止しました。切り抜く範囲を小さくするか、別の画像メモに貼り付けてください。",
        "画像を貼り付けられません", MessageBoxButtons.OK, MessageBoxIcon.Information);

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0302) // WM_PASTE
        {
            PasteContent();
            return;
        }
        base.WndProc(ref m);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.C) && CopySelectedPicture()) return true;
        if (keyData is (Keys.Control | Keys.V) or (Keys.Shift | Keys.Insert))
        {
            PasteContent();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}
