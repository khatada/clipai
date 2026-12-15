internal sealed class SettingsDialog : Form
{
    private readonly CheckBox dark = new() { Text = "ダークモード", AutoSize = true };
    private readonly CheckBox transparent = new() { Text = "背景透過", AutoSize = true };
    private readonly ComboBox provider = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly TextBox url = new() { Dock = DockStyle.Fill, AccessibleName = "API URL" };
    private readonly TextBox model = new() { Dock = DockStyle.Fill, AccessibleName = "モデル" };
    private readonly TextBox apiKey = new() { Dock = DockStyle.Fill, UseSystemPasswordChar = true, AccessibleName = "APIキー" };
    private readonly CheckBox clearKey = new() { Text = "保存済みのキーを削除", AutoSize = true };
    private readonly TextBox savedInstruction = new() { Dock = DockStyle.Fill, AccessibleName = "定型指示", Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, MinimumSize = new Size(0, 78) };
    private readonly Label validation = new() { AutoSize = true, MaximumSize = new Size(480, 0) };

    public AppSettings SelectedSettings { get; private set; }

    public SettingsDialog(AppSettings current, Func<string> installShortcut)
    {
        SelectedSettings = current;
        Text = "ClipAI 設定";
        ClientSize = new Size(535, 532);
        MinimumSize = new Size(470, 532);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MaximizeBox = MinimizeBox = false;

        dark.Checked = current.DarkMode;
        transparent.Checked = current.TransparentBackground;
        transparent.Enabled = WindowAppearance.SupportsBackdrop;
        provider.Items.AddRange(["OpenAI", "OpenRouter", "OpenAI互換（Responses）"]);
        provider.SelectedIndex = (int)current.Llm.Provider;
        url.Text = current.Llm.Url;
        model.Text = current.Llm.Model;
        savedInstruction.Text = current.SavedInstruction;
        clearKey.Visible = current.Llm.ApiKey.Length > 0;

        var controls = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 2 };
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var display = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        display.Controls.AddRange([dark, transparent]);
        var selection = new CheckBox { Text = "選択時の操作を表示", AutoSize = true, Checked = !current.HideSelectionTools };
        display.Controls.Add(selection);
        AddRow(controls, "表示", display);
        var copyMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = "コピーの既定動作" };
        copyMode.Items.AddRange(["本文全体", "選択範囲のみ", "コピーして戻る", "原文", "MarkdownをHTMLでコピー"]);
        copyMode.SelectedIndex = current.CopyMode;
        AddRow(controls, "コピー", copyMode);
        AddRow(controls, "LLMプロバイダ", provider);
        AddRow(controls, "API URL", url);
        AddRow(controls, "モデル", model);
        AddRow(controls, "APIキー", apiKey);
        AddRow(controls, "", clearKey);
        AddRow(controls, "定型指示\n1行につき1件", savedInstruction);

        var shortcut = new Button { Text = "ショートカットを設定", AutoSize = true };
        var shortcutStatus = new Label { Text = ClipboardActivation.ShortcutKeys, AutoSize = true };
        var shortcuts = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        shortcuts.Controls.AddRange([shortcut, shortcutStatus]);
        shortcut.Click += (_, _) => shortcutStatus.Text = installShortcut();
        AddRow(controls, "", shortcuts);
        AddRow(controls, "", validation);

        var ok = new Button { Text = "OK", AutoSize = true };
        var cancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, AutoSize = true };
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            Padding = new Padding(8),
            FlowDirection = FlowDirection.RightToLeft
        };
        actions.Controls.AddRange([cancel, ok]);
        Controls.Add(controls);
        Controls.Add(actions);
        AcceptButton = ok;
        CancelButton = cancel;

        LlmSettings Input() => new((LlmProvider)provider.SelectedIndex, url.Text.Trim(), model.Text.Trim());
        void RefreshHints()
        {
            var input = Input();
            url.PlaceholderText = input.DefaultUrl;
            model.PlaceholderText = input.DefaultModel;
            apiKey.PlaceholderText = current.Llm.ApiKey.Length > 0 && input.SameEndpoint(current.Llm)
                ? "空欄で保存済みのキーを保持" : "APIキーを入力";
        }

        provider.SelectedIndexChanged += (_, _) =>
        {
            url.Clear();
            model.Clear();
            apiKey.Clear();
            RefreshHints();
        };
        url.TextChanged += (_, _) => RefreshHints();
        clearKey.CheckedChanged += (_, _) => apiKey.Enabled = !clearKey.Checked;
        ok.Click += (_, _) =>
        {
            var input = Input();
            try
            {
                input.ResolveUrl();
                if (input.Model.Length == 0 && input.DefaultModel.Length == 0)
                    throw new InvalidOperationException("モデル名を入力してください。");
            }
            catch (InvalidOperationException ex)
            {
                validation.Text = ex.Message;
                return;
            }

            var key = clearKey.Checked ? "" : apiKey.Text.Trim();
            if (!clearKey.Checked && key.Length == 0 && input.SameEndpoint(current.Llm))
                key = current.Llm.ApiKey;

            SelectedSettings = current with { DarkMode = dark.Checked, TransparentBackground = transparent.Checked,
                Position = current.Position, CopyMode = copyMode.SelectedIndex, HideSelectionTools = !selection.Checked,
                Llm = input with { ApiKey = key },
                SavedInstruction = string.Join(Environment.NewLine, savedInstruction.Lines.Select(line => line.Trim()).Where(line => line.Length > 0).Distinct())
            };
            DialogResult = DialogResult.OK;
        };

        RefreshHints();
        WindowAppearance.ApplyPalette(this, current.DarkMode);
        Shown += (_, _) => WindowAppearance.ApplyTitleBar(this, current.DarkMode);
    }

    private static void AddRow(TableLayoutPanel table, string label, Control field)
    {
        var row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(0, 5, 4, 0) }, 0, row);
        table.Controls.Add(field, 1, row);
    }
}
