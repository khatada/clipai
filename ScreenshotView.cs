using System.Drawing.Drawing2D;

internal sealed class ScreenshotView : PictureBox
{
    private double zoom;
    private PointF offset;
    private Point down;
    private PointF initial;
    private bool selecting;
    internal Rectangle RegionPixels { get; private set; }
    internal event Action<string>? Changed;
    internal Rectangle Target => RegionPixels.IsEmpty ? new Rectangle(Point.Empty, Image!.Size) : RegionPixels;

    private double ScaleFactor => zoom > 0 ? zoom :
        Math.Min((double)Math.Max(1, Width) / Image!.Width, (double)Math.Max(1, Height) / Image.Height);
    private Point Center => new(Width / 2, Height / 2);

    internal Bitmap Snapshot(Rectangle area)
    {
        if (Image is Bitmap bitmap)
            return bitmap.Clone(area, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var copy = new Bitmap(area.Width, area.Height);
        using var graphics = Graphics.FromImage(copy);
        graphics.DrawImage(Image!, new Rectangle(Point.Empty, area.Size), area, GraphicsUnit.Pixel);
        return copy;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Image is null)
            return;
        var scale = (float)ScaleFactor;
        if (zoom == 0)
            base.OnPaint(e);
        else
        {
            if (scale >= 1)
                e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
            e.Graphics.DrawImage(Image, offset.X, offset.Y, Image.Width * scale, Image.Height * scale);
        }
        var r = RegionPixels;
        if (!r.IsEmpty)
        {
            using var pen = new Pen(Color.DodgerBlue, 2);
            e.Graphics.DrawRectangle(pen, offset.X + r.X * scale, offset.Y + r.Y * scale,
                r.Width * scale, r.Height * scale);
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (Image is not null)
            Position(offset);
    }

    private void Position(PointF next)
    {
        var width = (float)(Image!.Width * ScaleFactor);
        var height = (float)(Image.Height * ScaleFactor);
        offset = new PointF(width <= Width ? (Width - width) / 2 : Math.Clamp(next.X, Width - width, 0),
            height <= Height ? (Height - height) / 2 : Math.Clamp(next.Y, Height - height, 0));
        Invalidate();
    }

    internal void ZoomAt(Point point, double value)
    {
        var old = ScaleFactor;
        zoom = value == 0 ? 0 : Math.Clamp(value, 0.01, 16);
        var ratio = (float)(ScaleFactor / old);
        Position(new PointF(point.X - (point.X - offset.X) * ratio, point.Y - (point.Y - offset.Y) * ratio));
        Describe();
    }

    internal void Describe() => Changed?.Invoke($"{ScaleFactor:P0}  ·  " +
        (RegionPixels.IsEmpty ? $"全体 {Image!.Width} × {Image.Height}  ·  左ドラッグで選択、右で移動、Ctrl+ホイールで拡大縮小"
            : $"選択 {RegionPixels.Width} × {RegionPixels.Height} px  ·  コピー・OCRは選択部分のみ  ·  Escで解除"));

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (ModifierKeys.HasFlag(Keys.Control))
            ZoomAt(e.Location, ScaleFactor * Math.Pow(1.2, e.Delta / 120d));
        else
            Position(new PointF(offset.X, offset.Y + e.Delta));
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button == MouseButtons.Left)
            ZoomAt(e.Location, zoom == 0 ? 1 : 0);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        down = e.Location;
        initial = offset;
        selecting = e.Button == MouseButtons.Left && !ModifierKeys.HasFlag(Keys.Shift);
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!Capture || e.Button == MouseButtons.None)
            return;
        if (!selecting)
            Position(new PointF(initial.X + e.X - down.X, initial.Y + e.Y - down.Y));
        else
            SelectPixels(down, e.Location);
    }

    internal void SelectPixels(Point a, Point b)
    {
        var scale = ScaleFactor;
        int X(int x) => Math.Clamp((int)Math.Round((x - offset.X) / scale), 0, Image!.Width);
        int Y(int y) => Math.Clamp((int)Math.Round((y - offset.Y) / scale), 0, Image!.Height);
        var area = Rectangle.FromLTRB(X(Math.Min(a.X, b.X)), Y(Math.Min(a.Y, b.Y)),
            X(Math.Max(a.X, b.X)), Y(Math.Max(a.Y, b.Y)));
        if (area.Width <= 0 || area.Height <= 0 || area == RegionPixels)
            return;
        RegionPixels = area;
        Describe();
        Invalidate();
    }

    internal void ResetSelection()
    {
        RegionPixels = Rectangle.Empty;
        Describe();
        Invalidate();
    }

    internal void ToggleScale() => ZoomAt(Center, zoom == 0 ? 1 : 0);
}
