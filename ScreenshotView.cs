using System.Drawing.Drawing2D;

internal sealed class ScreenshotView : PictureBox
{
    private double zoom;
    private PointF offset;
    private Point down;
    private PointF initial;
    private bool selecting;
    private Rectangle previous;
    private int grip;
    internal bool InvalidSelection { get; private set; }
    internal event Action? Selected;
    private Rectangle BoundsOf(Rectangle r) => new((int)(offset.X + r.Left * ScaleFactor),
        (int)(offset.Y + r.Top * ScaleFactor), Math.Max(1, (int)Math.Round(r.Width * ScaleFactor)),
        Math.Max(1, (int)Math.Round(r.Height * ScaleFactor)));

    private static Point[] Handles(Rectangle r)
    {
        int x = r.Left + r.Width / 2, y = r.Top + r.Height / 2;
        return [new(r.Left,r.Top), new(x,r.Top), new(r.Right,r.Top), new(r.Right,y),
            new(r.Right,r.Bottom), new(x,r.Bottom), new(r.Left,r.Bottom), new(r.Left,y)];
    }

    internal Point SelectionCorner => BoundsOf(RegionPixels).Location;
    internal Bitmap Thumbnail(Rectangle area)
    {
        var factor = Math.Min(1d, Math.Min(460d / area.Width, 180d / area.Height));
        var small = new Bitmap(Math.Max(1, (int)(area.Width * factor)), Math.Max(1, (int)(area.Height * factor)));
        using var g = Graphics.FromImage(small);
        g.DrawImage(Image!, new Rectangle(Point.Empty, small.Size), area, GraphicsUnit.Pixel);
        return small;
    }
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
            var box = BoundsOf(r);
            using var shade = new SolidBrush(Color.FromArgb(105, Color.Black));
            using var outside = new Region(ClientRectangle);
            outside.Exclude(box);
            e.Graphics.FillRegion(shade, outside);
            using var pen = new Pen(Color.DodgerBlue, 2);
            foreach (var h in Handles(box))
            {
                e.Graphics.FillRectangle(Brushes.White, h.X - 4, h.Y - 4, 8, 8);
                e.Graphics.DrawRectangle(pen, h.X - 4, h.Y - 4, 8, 8);
            }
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
        previous = RegionPixels;
        grip = -1;
        if (selecting && !previous.IsEmpty)
        {
            var r = BoundsOf(previous);
            grip = Array.FindIndex(Handles(r), h => Math.Abs(h.X - e.X) <= 5 && Math.Abs(h.Y - e.Y) <= 5);
            if (grip == -1 && r.Contains(e.Location)) grip = 8;
        }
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
            DragTo(e.Location);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!selecting) return;
        selecting = false;
        if (e.Location == down) return;
        DragTo(e.Location);
        if (!InvalidSelection) Selected?.Invoke();
    }

    private void DragTo(Point point)
    {
        if (grip < 0)
        {
            SelectPixels(down, point);
            return;
        }
        int dx = (int)Math.Round((point.X - down.X) / ScaleFactor);
        int dy = (int)Math.Round((point.Y - down.Y) / ScaleFactor);
        if (grip == 8)
        {
            SetArea(new Rectangle(Math.Clamp(previous.X + dx, 0, Image!.Width - previous.Width),
                Math.Clamp(previous.Y + dy, 0, Image.Height - previous.Height), previous.Width, previous.Height));
            return;
        }
        var left = previous.Left + (grip is 0 or 6 or 7 ? dx : 0);
        var right = previous.Right + (grip is 2 or 3 or 4 ? dx : 0);
        var top = previous.Top + (grip is 0 or 1 or 2 ? dy : 0);
        var bottom = previous.Bottom + (grip is 4 or 5 or 6 ? dy : 0);
        SetArea(Rectangle.Intersect(new Rectangle(Point.Empty, Image!.Size), Rectangle.FromLTRB(left, top, right, bottom)));
    }

    internal void SelectPixels(Point a, Point b)
    {
        var scale = ScaleFactor;
        int X(int x) => Math.Clamp((int)Math.Round((x - offset.X) / scale), 0, Image!.Width);
        int Y(int y) => Math.Clamp((int)Math.Round((y - offset.Y) / scale), 0, Image!.Height);
        var area = Rectangle.FromLTRB(X(Math.Min(a.X, b.X)), Y(Math.Min(a.Y, b.Y)),
            X(Math.Max(a.X, b.X)), Y(Math.Max(a.Y, b.Y)));
        SetArea(area);
    }

    private void SetArea(Rectangle area)
    {
        if (area.Width <= 0 || area.Height <= 0)
        {
            InvalidSelection = true;
            Changed?.Invoke("範囲が無効です。選択し直すか、Escで全体に戻してください");
            return;
        }
        if (area == RegionPixels && !InvalidSelection) return;
        InvalidSelection = false;
        var old = RegionPixels;
        RegionPixels = area;
        Describe();
        if (old.IsEmpty) Invalidate();
        else
        {
            var dirty = Rectangle.Union(BoundsOf(old), BoundsOf(area));
            dirty.Inflate(7, 7);
            Invalidate(dirty);
        }
    }

    internal void ResetSelection()
    {
        InvalidSelection = false;
        RegionPixels = Rectangle.Empty;
        Describe();
        Invalidate();
    }

    internal void ToggleScale() => ZoomAt(Center, zoom == 0 ? 1 : 0);
}
