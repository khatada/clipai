internal sealed class IconButton : Button
{
    private static readonly Font IconFont = new("Segoe MDL2 Assets", 12f);
    private static readonly ToolTip Descriptions = new();

    public IconButton(string glyph, string description)
    {
        Text = glyph;
        AccessibleName = description;
        Font = IconFont;
        Size = new Size(34, 32);
        Margin = new Padding(2);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Descriptions.SetToolTip(this, description);
    }

    public void SetDescription(string description) => Descriptions.SetToolTip(this, description);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            Descriptions.SetToolTip(this, null);
        base.Dispose(disposing);
    }
}

internal sealed class EditorTabs : TabControl
{
    private readonly ToolTip closeTip = new();
    private int hoveredClose = -1;
    public event Action<int>? CloseRequested;

    public EditorTabs()
    {
        DrawMode = TabDrawMode.OwnerDrawFixed;
        Padding = new Point(20, 5);
        AccessibleDescription = "Ctrl+Wで現在のタブを閉じる";
    }

    internal Rectangle CloseBounds(int index)
    {
        var bounds = GetTabRect(index);
        return new Rectangle(bounds.Right - bounds.Height, bounds.Top, bounds.Height, bounds.Height);
    }

    private int CloseAt(Point point)
    {
        if (!ClientRectangle.Contains(point))
            return -1;
        for (var i = 0; i < TabCount; i++)
            if (CloseBounds(i).Contains(point))
                return i;
        return -1;
    }

    protected override void WndProc(ref Message m)
    {
        const int LeftButtonDown = 0x0201;
        if (m.Msg == LeftButtonDown)
        {
            var coordinates = m.LParam.ToInt32();
            var index = CloseAt(new Point((short)coordinates, (short)(coordinates >> 16)));
            if (index >= 0)
            {
                CloseRequested?.Invoke(index);
                return;
            }
        }

        base.WndProc(ref m);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var index = CloseAt(e.Location);
        if (index == hoveredClose)
            return;

        hoveredClose = index;
        closeTip.SetToolTip(this, index >= 0 ? "タブを閉じる (Ctrl+W)" : null);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        hoveredClose = -1;
        closeTip.SetToolTip(this, null);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
            closeTip.Dispose();
    }
}
