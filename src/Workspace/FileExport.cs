using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

internal sealed partial class PreviewForm
{
    private void SaveTabAs()
    {
        var page = tabs.SelectedTab;
        var editor = page?.Controls.OfType<TextItemView>().FirstOrDefault();
        var picture = page?.Controls.OfType<ImageItemView>().FirstOrDefault();
        if (editor is null && picture is null) return;
        using var dialog = new SaveFileDialog
        {
            Title = "名前を付けて保存", AddExtension = true, OverwritePrompt = true, RestoreDirectory = true,
            Filter = picture is null ? "テキスト (*.txt)|*.txt|Markdown (*.md)|*.md" : "PNG (*.png)|*.png",
            FileName = "ClipAI"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK || page!.IsDisposed || editor?.IsDisposed == true ||
            picture?.IsDisposed == true) return;
        try { ExportFile(dialog.FileName, editor?.ExportText, picture?.Image); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException or
            ArgumentException or NotSupportedException or OutOfMemoryException)
        {
            MessageBox.Show(this, ex.Message, "保存できませんでした", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    internal static void ExportFile(string path, string? text, Image? image)
    {
        var temp = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
        using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            try
            {
                if (image is not null) image.Save(file, ImageFormat.Png);
                else
                {
                    using var writer = new StreamWriter(file, new UTF8Encoding(false, true), leaveOpen: true);
                    writer.Write(text);
                }
            }
            catch
            {
                file.Dispose();
                File.Delete(temp);
                throw;
            }
        }
        try { File.Move(temp, path, true); }
        finally { File.Delete(temp); }
    }
}
