using System.Drawing.Imaging;
using System.Text;

internal sealed partial class PreviewForm
{
    internal static void ExportFile(string path, string? text, Image? image,
        string encodingName = "utf-8", string newLine = "CRLF")
    {
        var temp = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
        var created = false;
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                if (image is not null) image.Save(file, ImageFormat.Png);
                else
                {
                    Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                    var encoding = encodingName switch
                    {
                        "utf-8-bom" => new UTF8Encoding(true, true),
                        "utf-16le" => new UnicodeEncoding(false, true, true),
                        "shift_jis" => Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
                        _ => new UTF8Encoding(false, true)
                    };
                    var normalized = (text ?? "").ReplaceLineEndings(newLine == "LF" ? "\n" : "\r\n");
                    using var writer = new StreamWriter(file, encoding, leaveOpen: true);
                    writer.Write(normalized);
                }
                file.Flush(flushToDisk: true);
            }
            File.Move(temp, path, true);
            created = false;
        }
        finally { if (created) File.Delete(temp); }
    }
}
