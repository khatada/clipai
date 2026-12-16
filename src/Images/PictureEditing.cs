using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

internal sealed partial class ImageItemView
{
    private sealed record Stroke(string Kind, Rectangle Area, string Text);
    private readonly List<Stroke> strokes = [];
    private int cursor;
    private Image? source;
    internal PreviewForm? OwnerWindow;
    internal bool IsTemporary;
    private static readonly string[] Actions = ["黒塗り", "白塗り", "モザイク", "ぼかし", "矢印", "四角形", "蛍光ペン", "文字", "連番", "切り抜き"];

    internal void SetCompact(bool value) => feedback.Visible = !value;

    internal void ReplaceFromFile(Image replacement)
    {
        if (Processing) { replacement.Dispose(); return; }
        var old = Image;
        var oldSource = source;
        Image = replacement;
        source = null;
        strokes.Clear();
        cursor = 0;
        Id = Guid.NewGuid();
        preview.Image = Image;
        preview.ResetSelection();
        preview.ZoomAt(Point.Empty, 0);
        OwnerWindow?.PictureChanged(this, old);
        if (oldSource is not null && !ReferenceEquals(oldSource, old)) oldSource.Dispose();
        old.Dispose();
        feedback.Text = "ファイルを再読み込みしました";
    }

    internal void Annotate(string kind)
    {
        if (Processing || preview.InvalidSelection || preview.RegionPixels.IsEmpty)
        { feedback.Text = "先に編集範囲をドラッグしてください"; return; }
        var text = kind == "文字" ? QuickDialog.Input(this, "注釈", "") :
            (strokes.Take(cursor).Count(s => s.Kind == "連番") + 1).ToString();
        if (string.IsNullOrEmpty(text)) return;
        if (cursor >= 100) { feedback.Text = "編集は100件までです"; return; }
        strokes.RemoveRange(cursor, strokes.Count - cursor);
        strokes.Add(new Stroke(kind, preview.RegionPixels, text));
        Replay(cursor + 1);
    }

    internal void Replay(int count)
    {
        if (Processing || count < 0 || count > strokes.Count || cursor == count) return;
        source ??= Image;
        Bitmap? next = null;
        try
        {
            next = new Bitmap(source);
            for (int i = 0; i < count; i++)
            {
                var s = strokes[i];
                if (s.Kind == "切り抜き")
                {
                    var cropped = next.Clone(s.Area, PixelFormat.Format32bppArgb);
                    next.Dispose();
                    next = cropped;
                }
                else Draw(next, s);
            }
            var old = Image;
            Image = next;
            next = null;
            cursor = count;
            Id = Guid.NewGuid();
            preview.Image = Image;
            preview.ResetSelection();
            preview.ZoomAt(Point.Empty, 0);
            OwnerWindow?.PictureChanged(this, old);
            if (!ReferenceEquals(source, old)) old.Dispose();
            feedback.Text = $"画像編集 {cursor} 件  ·  Ctrl+Z / Ctrl+Y";
        }
        catch (Exception ex) when (ex is ArgumentException or ExternalException or OutOfMemoryException)
        { feedback.Text = "画像編集に失敗しました"; }
        finally { next?.Dispose(); }
    }

    private static void Draw(Bitmap bitmap, Stroke stroke)
    {
        var r = stroke.Area;
        if (stroke.Kind is "モザイク" or "ぼかし")
        {
            int factor = stroke.Kind == "モザイク" ? 14 : 8;
            using var small = new Bitmap(Math.Max(1, r.Width / factor), Math.Max(1, r.Height / factor));
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.DrawImage(bitmap, new Rectangle(Point.Empty, small.Size), r, GraphicsUnit.Pixel);
            }
            using var scale = Graphics.FromImage(bitmap);
            scale.InterpolationMode = factor == 14 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
            scale.PixelOffsetMode = PixelOffsetMode.Half;
            scale.DrawImage(small, r);
            return;
        }
        using var graphics = Graphics.FromImage(bitmap);
        using var pen = new Pen(Color.OrangeRed, Math.Clamp(bitmap.Width / 450f, 2, 9));
        using var tint = new SolidBrush(Color.FromArgb(95, Color.Yellow));
        switch (stroke.Kind)
        {
            case "黒塗り": graphics.FillRectangle(Brushes.Black, r); break;
            case "白塗り": graphics.FillRectangle(Brushes.White, r); break;
            case "蛍光ペン": graphics.FillRectangle(tint, r); break;
            case "四角形": graphics.DrawRectangle(pen, r); break;
            case "矢印":
                pen.EndCap = LineCap.ArrowAnchor;
                graphics.DrawLine(pen, r.Left, r.Top, r.Right, r.Bottom);
                break;
            default:
                using (var font = new Font(FontFamily.GenericSansSerif, Math.Clamp(r.Height * .65f, 10, 100), GraphicsUnit.Pixel))
                {
                    if (stroke.Kind == "連番") graphics.FillEllipse(Brushes.OrangeRed, r);
                    using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    graphics.DrawString(stroke.Text, font, stroke.Kind == "連番" ? Brushes.White : Brushes.Red, r, format);
                }
                break;
        }
    }

    private void Export()
    {
        string? input = QuickDialog.Input(this, "横幅 px または 50% / 75% / 100%", "100%");
        if (input is null || !int.TryParse(input.TrimEnd('%'), out var value)) return;
        long width = input.EndsWith('%') ? (long)Image.Width * value / 100 : value;
        if (width is < 1 or > 16384) { feedback.Text = "幅を確認してください"; return; }
        long height = Math.Max(1, width * Image.Height / Image.Width);
        if (height > 16384 || width * height > 32_000_000) { feedback.Text = "画像が大きすぎます"; return; }
        using var dialog = new SaveFileDialog { Filter = "PNG|*.png|JPEG|*.jpg", AddExtension = true, OverwritePrompt = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            using var bitmap = new Bitmap(Image, (int)width, (int)height);
            using var buffer = new MemoryStream();
            bitmap.Save(buffer, dialog.FilterIndex == 1 ? ImageFormat.Png : ImageFormat.Jpeg);
            if (MessageBox.Show(this, $"{width} × {height} px  ·  {buffer.Length:N0} bytes を保存しますか？",
                "画像の保存", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            WorkspaceStore.WriteAtomic(dialog.FileName, file => buffer.WriteTo(file));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or ExternalException or OutOfMemoryException or UnauthorizedAccessException)
        { feedback.Text = "画像を保存できませんでした"; }
    }
}

internal sealed partial class PreviewForm
{
    internal void PictureChanged(ImageItemView view, Image old)
    {
        MarkImageDirty(view);
        HideThumbnail();
        foreach (var pair in sources.Where(p => View(p.Value) == view))
            if (View(pair.Key) is TextItemView text) text.RefreshSide(view.Image);
        ScheduleWorkspaceSave();
    }

    private void JoinImages(TabPage[] pages, bool vertical)
    {
        if (pages.Length < 2 || pages.Any(p => View(p) is not ImageItemView && p.Tag is not WorkspaceItem { ImageId: not null }))
        { status.Text = "画像を2枚以上選択してください"; return; }
        var answer = QuickDialog.Input(this, "余白 px, 統一幅 px（0で元の幅）", "8,0")?.Split(',');
        if (answer is not { Length: 2 } || !int.TryParse(answer[0], out int gap) || !int.TryParse(answer[1], out int width)
            || gap is < 0 or > 500 || width is < 0 or > 16384) return;
        Bitmap? joined = null;
        try
        {
            var sizes = new List<Size>();
            Image Read(TabPage p, out Bitmap? owned)
            {
                owned = null;
                if (View(p) is ImageItemView picture) return picture.Image;
                return owned = workspace!.LoadImage(((WorkspaceItem)p.Tag!).ImageId!.Value);
            }
            foreach (var page in pages)
            {
                var image = Read(page, out var owned);
                using (owned)
                {
                    var h = width == 0 ? image.Height : Math.Max(1, (long)image.Height * width / image.Width);
                    if (h > 16384) throw new ArgumentException();
                    sizes.Add(new Size(width == 0 ? image.Width : width, (int)h));
                }
            }
            long w = vertical ? sizes.Max(s => s.Width) : sizes.Sum(s => (long)s.Width) + (pages.Length - 1L) * gap;
            long hTotal = vertical ? sizes.Sum(s => (long)s.Height) + (pages.Length - 1L) * gap : sizes.Max(s => s.Height);
            if (w > 16384 || hTotal > 16384 || w * hTotal > 32_000_000) throw new ArgumentException();
            joined = new Bitmap((int)w, (int)hTotal);
            using (var g = Graphics.FromImage(joined))
            {
                g.Clear(Color.White);
                int offset = 0;
                for (int i = 0; i < pages.Length; i++)
                {
                    var image = Read(pages[i], out var owned);
                    using (owned)
                        g.DrawImage(image, new Rectangle(vertical ? new Point(0, offset) : new Point(offset, 0), sizes[i]));
                    offset += gap + (vertical ? sizes[i].Height : sizes[i].Width);
                }
            }
            AddItem("結合", CreateImageView(joined), temporary: pages.Any(Temporary));
            joined = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or ExternalException or OutOfMemoryException)
        { status.Text = "結合できません。画像と出力サイズを確認してください"; }
        finally { joined?.Dispose(); }
    }
}
