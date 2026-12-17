using System.Runtime.InteropServices;
using System.Text.Json;

internal sealed partial class ImageItemView : UserControl
{
    internal bool Processing { get; private set; }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool KeepPixels { get; set; }
    private readonly ScreenshotView preview;
    private readonly Label feedback;
    private bool copyOcrAndReturn;
    internal bool ConsumeOcrCopyAndReturn()
    {
        var value = copyOcrAndReturn;
        copyOcrAndReturn = false;
        return value;
    }
    internal bool ImageKey(Keys key)
    {
        if (key == (Keys.Control | Keys.Z)) Replay(cursor - 1);
        else if (key == (Keys.Control | Keys.Y)) Replay(cursor + 1);
        else if (key is Keys.A or Keys.R or Keys.H or Keys.T or Keys.B or Keys.N or Keys.C)
            Annotate(key switch { Keys.A => "矢印", Keys.R => "四角形", Keys.H => "蛍光ペン", Keys.T => "文字", Keys.B => "黒塗り", Keys.N => "連番", _ => "切り抜き" });
        else if (key == Keys.Escape) preview.ResetSelection();
        else if (key == (Keys.Control | Keys.C)) CopyImage();
        else if (key == (Keys.Control | Keys.D0)) preview.ToggleScale();
        else return false;
        return true;
    }

    internal bool CopyImage()
    {
        if (preview.InvalidSelection)
        {
            feedback.Text = "範囲を選択し直すか Esc で解除してください";
            return false;
        }
        try
        {
            void Write(Image pixels)
            {
                if (OwnerWindow is null) Clipboard.SetImage(pixels);
                else OwnerWindow.WriteClipboard(() => Clipboard.SetImage(pixels), IsTemporary);
            }
            if (preview.RegionPixels.IsEmpty)
                Write(Image);
            else
            {
                using var cropped = preview.Snapshot(preview.Target);
                Write(cropped);
            }
            feedback.Text = preview.RegionPixels.IsEmpty ? "画像をコピーしました" : "選択範囲をコピーしました";
            return true;
        }
        catch (Exception ex) when (ex is ExternalException or ArgumentException or OutOfMemoryException)
        {
            feedback.Text = "クリップボードにコピーできませんでした";
            return false;
        }
    }

    public Guid Id { get; private set; }
    public Image Image { get; private set; }
    internal FlowLayoutPanel ActionBar { get; } = new()
    {
        AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(8, 0, 0, 0)
    };

    private readonly CancellationTokenSource lifetime = new();

    public ImageItemView(Image image, Func<LlmSettings> getSettings,
        Func<byte[], LlmSettings, CancellationToken, Task<string>> readImageText, Action<ImageItemView, string> showText, Guid? id = null)
    {
        Id = id ?? Guid.NewGuid();
        Image = image;
        Dock = DockStyle.Fill;
        preview = new ScreenshotView
        {
            Dock = DockStyle.Fill,
            Image = image,
            SizeMode = PictureBoxSizeMode.Zoom,
            AccessibleName = "クリップボードの画像"
        };
        var copy = new IconButton("\uE8C8", "画像をコピー");
        var dimensions = $"{image.Width} × {image.Height} px";
        var status = new Label { Text = dimensions, Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(8, 3, 0, 3) };
        feedback = status;
        preview.Changed += message => status.Text = message;
        preview.HandleCreated += (_, _) => preview.Describe();
        var ocr = new IconButton("\uE8A1", "AIで文字抽出");
        var ocrReturn = new IconButton("\uE8A7", "文字抽出してコピーして戻る");
        var cancel = new IconButton("\uE71A", "処理を中止") { Visible = false };
        CancellationTokenSource? activeRequest = null;
        cancel.Click += (_, _) =>
        {
            cancel.Enabled = false;
            status.Text = "中止しています…";
            activeRequest?.Cancel();
        };
        copy.SetDescription("画像をコピー (Ctrl+Shift+C)");
        ocr.Margin = new Padding(12, 2, 2, 2);
        ActionBar.Controls.AddRange([copy, ocr, ocrReturn, cancel]);
        ocrReturn.SetDescription("AIで文字抽出し、結果をコピーして元アプリへ戻る");
        ocrReturn.Click += (_, _) =>
        {
            copyOcrAndReturn = true;
            ocr.PerformClick();
        };
        ContextMenuStrip? cropMenu = null;
        preview.Selected += () =>
        {
            cropMenu?.Dispose();
            cropMenu = new ContextMenuStrip();
            cropMenu.Items.Add("選択範囲をコピー", null, (_, _) => CopyImage());
            cropMenu.Items.Add("選択範囲をOCR…", null, (_, _) => ocr.PerformClick()).Enabled = ocr.Enabled;
            foreach (var kind in Actions)
                cropMenu.Items.Add(kind, null, (_, _) => Annotate(kind));
            cropMenu.Show(preview, new Point(preview.SelectionCorner.X, Math.Max(0, preview.SelectionCorner.Y - 50)));
        };
        Disposed += (_, _) => cropMenu?.Dispose();
        Controls.Add(preview);
        Controls.Add(status);

        copy.Click += (_, _) => CopyImage();
        ocr.Click += async (_, _) =>
        {
            var returnAfter = copyOcrAndReturn;
            copyOcrAndReturn = false;
            // Capture the same connection used by text editing. Only this approved connection
            // is used for this image, even if settings are changed while the request is running.
            if (preview.InvalidSelection)
            {
                status.Text = "範囲を選択し直すか Esc で解除してください";
                return;
            }
            var settings = getSettings();
            if (IsTemporary) AiTrace.ExcludeCurrentOperation();
            Uri? endpoint;
            try { endpoint = settings.UseClaudeCode ? null : settings.ResolveUrl(); }
            catch (InvalidOperationException ex)
            {
                status.Text = AiTrace.Failure("画像OCR", ex);
                return;
            }

            var area = preview.Target;
            Bitmap thumbnail;
            try { thumbnail = preview.Thumbnail(area); }
            catch (Exception ex) when (ex is ArgumentException or OutOfMemoryException or ExternalException)
            {
                status.Text = "画像をプレビューできないため送信を中止しました";
                return;
            }
            using var consent = new ImageOcrConsentDialog(endpoint, FindForm() is PreviewForm { DarkMode: true },
                preview.RegionPixels.IsEmpty ? "いま開いている画像全体" : $"選択範囲のみ（左上 {area.X}, {area.Y}・{area.Width}×{area.Height} px）");
            using (thumbnail)
            {
                consent.ShowTarget(thumbnail);
                if (consent.ShowDialog(this) != DialogResult.OK)
                    return;
            }
            if (IsDisposed)
                return;

            var lifetimeToken = lifetime.Token;
            using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken);
            Processing = true;
            activeRequest = request;
            Parent?.Parent?.Invalidate();
            var token = request.Token;
            ocr.Enabled = ocrReturn.Enabled = false;
            cancel.Visible = cancel.Enabled = true;
            status.Text = "AIで文字を抽出中…";
            usage = RequestUsage.Start();
            string? extracted = null;
            string message;
            try
            {
                using var snapshot = preview.Snapshot(area);
                var png = await Task.Run(() =>
                {
                    using var stream = new MemoryStream();
                    snapshot.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                    return stream.ToArray();
                }, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var text = await readImageText(png, settings, token).ConfigureAwait(false);
                extracted = string.IsNullOrWhiteSpace(text) ? null : text;
                message = extracted is null ? "読み取れる文字がありませんでした" : "抽出テキストを開きました";
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                message = "文字抽出を中止しました";
            }
            catch (Exception ex)
            {
                message = AiTrace.Failure("画像OCR", ex);
            }

            usage.Stop();
            try
            {
                await InvokeAsync(() =>
                {
                    if (lifetimeToken.IsCancellationRequested || IsDisposed)
                        return;

                    Processing = false;
                    activeRequest = null;
                    Parent?.Parent?.Invalidate();
                    cancel.Visible = false;
                    ocr.Enabled = ocrReturn.Enabled = true;
                    if (token.IsCancellationRequested)
                        status.Text = "文字抽出を中止しました";
                    else
                    {
                        if (extracted is not null)
                        {
                            copyOcrAndReturn = returnAfter;
                            showText(this, extracted);
                        }
                        else
                            copyOcrAndReturn = false;
                        status.Text = message;
                    }
                }, lifetimeToken);
            }
            catch (Exception) when (lifetimeToken.IsCancellationRequested || IsDisposed) { }
        };
        Disposed += (_, _) =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
            ActionBar.Dispose();
            if (source != Image) source?.Dispose();
            if (!KeepPixels) Image.Dispose();
        };
    }
}
