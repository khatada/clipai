using System.Drawing.Imaging;
using System.Runtime.InteropServices;

internal sealed class MixedNote : RichTextBox
{
    internal MixedNote(string? rtf = null)
    {
        Dock = DockStyle.Fill;
        AccessibleName = "画像メモ本文";
        DetectUrls = false;
        AcceptsTab = true;
        Font = WindowAppearance.BodyFont;
        if (rtf is not null) Rtf = rtf;
        ClearUndo();
    }

    internal WorkspaceItem CaptureWorkspaceItem(string title) =>
        new(title, "", "", "", false, null, NoteRtf: Rtf);

    internal void PasteContent()
    {
        try
        {
            using var image = Clipboard.GetImage();
            if (image is null)
            {
                SelectedText = Clipboard.GetText();
                return;
            }

            using var png = new MemoryStream();
            image.Save(png, ImageFormat.Png);
            var scale = Math.Min(1d, Math.Max(100, ClientSize.Width - 32) / (double)image.Width);
            var width = (int)Math.Max(1, image.Width * scale * 1440 / DeviceDpi);
            var height = (int)Math.Max(1, image.Height * scale * 1440 / DeviceDpi);
            SelectedRtf = FormattableString.Invariant(
                $@"{{\rtf1\ansi{{\pict\pngblip\picw{image.Width}\pich{image.Height}\picwgoal{width}\pichgoal{height}
{Convert.ToHexString(png.GetBuffer().AsSpan(0, (int)png.Length))}}}}}");
        }
        catch (ExternalException)
        {
            System.Media.SystemSounds.Beep.Play();
        }
    }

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
        if (keyData is (Keys.Control | Keys.V) or (Keys.Shift | Keys.Insert))
        {
            PasteContent();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}
