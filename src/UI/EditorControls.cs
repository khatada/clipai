internal sealed class IconButton : Button
{
    private static readonly Font IconFont = new("Segoe MDL2 Assets", 15f);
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

    protected override void OnPaint(PaintEventArgs e)
    {
        if (!Enabled && !SystemInformation.HighContrast && BackColor.GetBrightness() < 0.45f)
        {
            e.Graphics.Clear(BackColor);
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Color.FromArgb(150, 166, 189),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            return;
        }
        base.OnPaint(e);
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

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Color StripColor { get; set; } = SystemColors.Control;

    public EditorTabs()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
        DrawMode = TabDrawMode.OwnerDrawFixed;
        SizeMode = TabSizeMode.Fixed;
        ItemSize = new Size(168, 30);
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

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(StripColor);
        for (int i = 0; i < TabCount; i++)
        {
            var bounds = GetTabRect(i);
            if (bounds.Left >= ClientSize.Width) break;
            if (!bounds.IntersectsWith(e.ClipRectangle)) continue;
            var state = i == SelectedIndex && Focused ? DrawItemState.Focus : DrawItemState.None;
            using var item = new DrawItemEventArgs(e.Graphics, Font, bounds, i, state);
            OnDrawItem(item);
        }
    }

    protected override void OnSelectedIndexChanged(EventArgs e)
    {
        base.OnSelectedIndexChanged(e);
        Invalidate();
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
