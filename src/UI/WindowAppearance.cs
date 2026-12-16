using System.Runtime.InteropServices;

internal static class WindowAppearance
{
    internal static readonly Font UiFont = new("Yu Gothic UI", 9.5f);
    internal static readonly Font BodyFont = new("Yu Gothic UI", 12f);
    internal static readonly Color Accent = Color.FromArgb(36, 88, 203);
    internal static readonly Color Ink = Color.FromArgb(31, 47, 73);
    private static readonly Color LightSurface = Color.FromArgb(244, 247, 252);
    internal static readonly Color DarkSurface = Color.FromArgb(20, 21, 25);
    private static readonly Color DarkEditor = Color.FromArgb(15, 16, 20);
    private static readonly Color DarkText = Color.FromArgb(240, 240, 240);
    private const int ImmersiveDarkMode = 20;
    private const int SystemBackdropType = 38;
    private const int NoBackdrop = 1;
    private const int AcrylicBackdrop = 3;

    public static bool SupportsBackdrop => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621);

    internal const int FrameWidth = 4;

    public static bool ApplyBackdrop(Form window, bool enabled)
    {
        if (!SupportsBackdrop)
            return false;

        enabled &= !SystemInformation.HighContrast;
        var backdrop = enabled ? AcrylicBackdrop : NoBackdrop;
        var margins = enabled ? new Margins { Left = FrameWidth, Right = FrameWidth, Top = FrameWidth, Bottom = FrameWidth } : default;
        if (DwmSetWindowAttribute(window.Handle, SystemBackdropType, ref backdrop, sizeof(int)) != 0)
            return false;

        if (DwmExtendFrameIntoClientArea(window.Handle, ref margins) == 0)
            return enabled;

        backdrop = NoBackdrop;
        DwmSetWindowAttribute(window.Handle, SystemBackdropType, ref backdrop, sizeof(int));
        return false;
    }

    public static void ApplyTitleBar(Form window, bool dark)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            return;

        var enabled = dark ? 1 : 0;
        DwmSetWindowAttribute(window.Handle, ImmersiveDarkMode, ref enabled, sizeof(int));
    }

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SetWindowTheme(IntPtr window, string? theme, string? subId);

    private static void ThemeScroll(object? sender, EventArgs args)
    {
        if (sender is TextBoxBase box && box.IsHandleCreated)
            SetWindowTheme(box.Handle, box.BackColor.GetBrightness() < 0.45f && !SystemInformation.HighContrast ? "DarkMode_Explorer" : null, null);
    }

    internal readonly record struct Palette(Color Surface, Color Editor, Color Text, Color Tab, Color Selected, Color Highlight);
    internal static Palette Colors(string scheme) => scheme switch
    {
        "Monokai" => new(Color.FromArgb(30,31,28), Color.FromArgb(39,40,34), Color.FromArgb(248,248,242),
            Color.FromArgb(47,48,42), Color.FromArgb(73,72,62), Color.FromArgb(166,226,46)),
        "Dracula" => new(Color.FromArgb(33,34,44), Color.FromArgb(40,42,54), Color.FromArgb(248,248,242),
            Color.FromArgb(48,50,65), Color.FromArgb(68,71,90), Color.FromArgb(189,147,249)),
        "Nord" => new(Color.FromArgb(36,41,51), Color.FromArgb(46,52,64), Color.FromArgb(236,239,244),
            Color.FromArgb(59,66,82), Color.FromArgb(76,86,106), Color.FromArgb(136,192,208)),
        _ => new(DarkSurface, DarkEditor, DarkText, Color.FromArgb(32,32,37), Color.FromArgb(70,63,99), Color.FromArgb(190,171,255))
    };

    public static void ApplyPalette(Control control, bool dark) =>
        ApplyPalette(control, dark, Colors((control.FindForm() as PreviewForm)?.Options.Scheme ?? "標準"));

    private static void ApplyPalette(Control control, bool dark, Palette palette)
    {
        bool contrast = SystemInformation.HighContrast;
        dark &= !contrast;
        control.ForeColor = contrast ? SystemColors.ControlText : dark ? palette.Text : Ink;
        control.BackColor = control switch
        {
            TextBoxBase => dark ? palette.Editor : SystemColors.Window,
            PictureBox => dark ? palette.Editor : SystemColors.Control,
            _ => contrast ? SystemColors.Control : dark ? palette.Surface : LightSurface
        };

        if (control is TextBoxBase { Multiline: true } && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            control.HandleCreated -= ThemeScroll;
            control.HandleCreated += ThemeScroll;
            ThemeScroll(control, EventArgs.Empty);
        }
        if (control is EditorTabs tabs)
        {
            tabs.StripColor = contrast ? SystemColors.Control : dark ? palette.Surface : LightSurface;
            tabs.Invalidate();
        }
        if (control is MenuStrip menu)
        {
            if (dark && menu.Renderer is not DarkMenuRenderer)
                menu.Renderer = new DarkMenuRenderer();
            else if (!dark && menu.Renderer is DarkMenuRenderer)
                menu.RenderMode = ToolStripRenderMode.ManagerRenderMode;
        }
        if (control is IconButton icon)
        {
            icon.FlatAppearance.MouseOverBackColor = SystemInformation.HighContrast ? SystemColors.ControlLight :
                dark ? Color.FromArgb(53, 59, 70) : Color.FromArgb(220, 229, 248);
            icon.FlatAppearance.MouseDownBackColor = SystemInformation.HighContrast ? SystemColors.ControlDark :
                dark ? Color.FromArgb(64, 73, 91) : Color.FromArgb(194, 211, 246);
            if (!contrast && icon.AccessibleName is "AI編集" or "AIで文字抽出")
            {
                icon.BackColor = dark ? palette.Highlight : Accent;
                icon.ForeColor = dark ? palette.Editor : Color.White;
                icon.FlatAppearance.MouseOverBackColor = dark ? Color.FromArgb(208, 191, 255) : Color.FromArgb(28, 71, 178);
                icon.FlatAppearance.MouseDownBackColor = dark ? Color.FromArgb(167, 147, 241) : Color.FromArgb(19, 51, 145);
            }
        }
        else if (control is Button button)
        {
            button.FlatStyle = dark ? FlatStyle.Flat : FlatStyle.Standard;
            button.UseVisualStyleBackColor = !dark;
            if (!contrast && button.Tag is "ActiveRevision")
            {
                button.FlatStyle = FlatStyle.Flat;
                button.BackColor = dark ? Color.FromArgb(51, 46, 71) : Color.FromArgb(228, 225, 255);
                button.FlatAppearance.BorderSize = 1;
                button.FlatAppearance.BorderColor = dark ? Color.FromArgb(192, 172, 255) : Accent;
            }
        }

        foreach (Control child in control.Controls)
            ApplyPalette(child, dark, palette);
    }

    private sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            if (e.ToolStrip is MenuStrip && e.Item.Enabled)
                e.TextColor = e.Item.Selected || e.Item.Pressed ? Ink : DarkText;
            base.OnRenderItemText(e);
        }
    }

    private struct Margins
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr window, ref Margins margins);
}
