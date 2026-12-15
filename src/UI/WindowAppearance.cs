using System.Runtime.InteropServices;

internal static class WindowAppearance
{
    private static readonly Color DarkSurface = Color.FromArgb(32, 32, 32);
    private static readonly Color DarkEditor = Color.FromArgb(43, 43, 43);
    private static readonly Color DarkText = Color.FromArgb(240, 240, 240);
    private const int ImmersiveDarkMode = 20;
    private const int SystemBackdropType = 38;
    private const int NoBackdrop = 1;
    private const int AcrylicBackdrop = 3;

    public static bool SupportsBackdrop => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621);

    public static bool ApplyBackdrop(Form window, bool enabled)
    {
        if (!SupportsBackdrop)
            return false;

        var backdrop = enabled ? AcrylicBackdrop : NoBackdrop;
        var margins = enabled ? new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 } : default;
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

    public static void ApplyPalette(Control control, bool dark)
    {
        control.ForeColor = dark ? DarkText : SystemColors.ControlText;
        control.BackColor = control switch
        {
            TextBoxBase => dark ? DarkEditor : SystemColors.Window,
            PictureBox => dark ? DarkEditor : SystemColors.Control,
            _ => dark ? DarkSurface : SystemColors.Control
        };

        if (control is IconButton icon)
        {
            icon.FlatAppearance.MouseOverBackColor = SystemInformation.HighContrast ? SystemColors.ControlLight :
                dark ? Color.FromArgb(53, 59, 70) : Color.FromArgb(220, 229, 248);
            icon.FlatAppearance.MouseDownBackColor = SystemInformation.HighContrast ? SystemColors.ControlDark :
                dark ? Color.FromArgb(64, 73, 91) : Color.FromArgb(194, 211, 246);
        }
        else if (control is Button button)
        {
            button.FlatStyle = dark ? FlatStyle.Flat : FlatStyle.Standard;
            button.UseVisualStyleBackColor = !dark;
        }

        foreach (Control child in control.Controls)
            ApplyPalette(child, dark);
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
