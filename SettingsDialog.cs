internal readonly record struct AppearanceSettings(bool DarkMode, bool TransparentBackground)
{
    public const string FileName = "settings.ini";

    public static AppearanceSettings? Load(string path)
    {
        if (!File.Exists(path))
            return null;

        var display = false;
        var dark = false;
        var transparent = false;
        foreach (var entry in File.ReadLines(path))
        {
            var line = entry.Trim();
            if (line.StartsWith('['))
            {
                display = line.Equals("[Appearance]", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            var separator = line.IndexOf('=');
            if (!display || separator < 0 || line.StartsWith(';') || line.StartsWith('#') ||
                !bool.TryParse(line[(separator + 1)..], out var value))
                continue;

            var key = line[..separator].Trim();
            if (key.Equals("DarkMode", StringComparison.OrdinalIgnoreCase))
                dark = value;
            else if (key.Equals("TransparentBackground", StringComparison.OrdinalIgnoreCase))
                transparent = value;
        }
        return new AppearanceSettings(dark, transparent);
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var contents = $"[Appearance]\nDarkMode={DarkMode.ToString().ToLowerInvariant()}\nTransparentBackground={TransparentBackground.ToString().ToLowerInvariant()}\n";
        WorkspaceStore.WriteAtomic(path, file => file.Write(System.Text.Encoding.UTF8.GetBytes(contents)));
    }
}

internal sealed class SettingsDialog : Form
{
    private readonly CheckBox dark = new() { Text = "ダークモード", AutoSize = true };
    private readonly CheckBox transparent = new() { Text = "背景透過", AutoSize = true };

    public AppearanceSettings SelectedSettings => new(dark.Checked, transparent.Checked);

    public SettingsDialog(AppearanceSettings current, Func<string> installShortcut)
    {
        Text = "ClipAI 設定";
        ClientSize = new Size(430, 205);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MaximizeBox = MinimizeBox = false;

        dark.Checked = current.DarkMode;
        transparent.Checked = current.TransparentBackground;
        transparent.Enabled = WindowAppearance.SupportsBackdrop;
        var shortcut = new Button { Text = "ショートカットを設定", AutoSize = true };
        var shortcutStatus = new Label { Text = ClipboardActivation.ShortcutKeys, AutoSize = true };
        shortcut.Click += (_, _) => shortcutStatus.Text = installShortcut();

        var content = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12),
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false
        };
        content.Controls.AddRange([dark, transparent, shortcut, shortcutStatus]);
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, AutoSize = true };
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            Padding = new Padding(8),
            FlowDirection = FlowDirection.RightToLeft
        };
        actions.Controls.AddRange([cancel, ok]);
        Controls.Add(content);
        Controls.Add(actions);
        AcceptButton = ok;
        CancelButton = cancel;
        WindowAppearance.ApplyPalette(this, current.DarkMode);
        Shown += (_, _) => WindowAppearance.ApplyTitleBar(this, current.DarkMode);
    }
}
