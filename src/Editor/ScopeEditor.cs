// The native multiline EDIT control has no managed SelectionChanged event.
internal sealed class ScopeEditor : TextBox
{
    internal Action<Graphics>? Overlay;
    internal event Action<bool>? ScopeChanged;
    internal event Action<int>? PositionChanged;
    internal event Action? Scrolled;
    private bool wasSelected;

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == 0x000F && IsHandleCreated && Overlay is not null)
        {
            using var graphics = CreateGraphics();
            Overlay(graphics);
        }
        if (m.Msg is 0x0115 or 0x020A or 0x00B6 or 0x00B7)
            Scrolled?.Invoke();
        // Keyboard, drag, programmatic selection, context-menu edits and focus changes.
        if (!IsHandleCreated || !(m.Msg is 0x0008 or 0x000C or 0x00B1 or 0x00C2 or
            0x0100 or 0x0101 or 0x0102 or 0x010F or 0x0201 or 0x0202 or 0x0203 or
            0x0300 or 0x0302 or 0x0303 or 0x0304 || (m.Msg == 0x0200 && ((long)m.WParam & 1) != 0)))
            return;
        var length = SelectionLength;
        var next = length > 0;
        PositionChanged?.Invoke(length);
        if (next != wasSelected)
        {
            wasSelected = next;
            ScopeChanged?.Invoke(next);
        }
    }
}
