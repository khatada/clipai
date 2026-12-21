using KryptonButton = Krypton.Toolkit.KryptonButton;

internal sealed class SettingsDialog : Form
{
    private readonly CheckBox dark = new() { Text = "ダークモード", AutoSize = true };
    private readonly CheckBox transparent = new() { Text = "背景透過", AutoSize = true };
    private readonly ComboBox provider = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly TextBox url = new() { Dock = DockStyle.Fill, AccessibleName = "API URL" };
    private readonly TextBox model = new() { Dock = DockStyle.Fill, AccessibleName = "モデル" };
    private readonly TextBox apiKey = new() { Dock = DockStyle.Fill, UseSystemPasswordChar = true, AccessibleName = "APIキー" };
    private readonly CheckBox clearKey = new() { Text = "保存済みのキーを削除", AutoSize = true };
    private readonly CheckBox businessMode = new() { Text = "業務モード（許可した社内APIだけに送信）", AutoSize = true };
    private readonly TextBox approvedEndpoint = new() { Dock = DockStyle.Fill, AccessibleName = "業務モード許可URL" };
    private readonly TextBox savedInstruction = new() { Dock = DockStyle.Fill, AccessibleName = "定型指示", Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, MinimumSize = new Size(0, 78) };
    private readonly Label validation = new() { AutoSize = true, MaximumSize = new Size(480, 0) };

    public AppSettings SelectedSettings { get; private set; }

    public SettingsDialog(AppSettings current, Func<string> installShortcut)
    {
        SelectedSettings = current;
        Font = WindowAppearance.UiFont;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        KryptonButton ActionButton(string caption, int width, bool primary = false)
        {
            var button = new KryptonButton { Text = caption, Size = new Size(width, 32), AccessibleName = caption };
            if (SystemInformation.HighContrast) return button;
            var surface = primary ? WindowAppearance.Accent : current.DarkMode ? Color.FromArgb(49, 60, 78) : Color.White;
            var ink = primary || current.DarkMode ? Color.White : WindowAppearance.Ink;
            var edge = primary ? surface : current.DarkMode ? Color.FromArgb(79, 92, 113) : Color.FromArgb(194, 205, 222);
            var style = button.StateCommon;
            style.Back.Color1 = style.Back.Color2 = surface;
            style.Content.ShortText.Color1 = ink;
            style.Content.ShortText.Font = Font;
            style.Border.Color1 = style.Border.Color2 = edge;
            button.StateTracking.Back.Color1 = button.StateTracking.Back.Color2 =
                primary ? Color.FromArgb(23, 71, 186) : current.DarkMode ? Color.FromArgb(60, 78, 104) : Color.FromArgb(227, 237, 255);
            button.StatePressed.Back.Color1 = button.StatePressed.Back.Color2 = WindowAppearance.Accent;
            button.StatePressed.Content.ShortText.Color1 = Color.White;
            button.OverrideDefault.Back.Color1 = button.OverrideDefault.Back.Color2 = surface;
            button.OverrideDefault.Border.Color1 = button.OverrideDefault.Border.Color2 = edge;
            return button;
        }
        Text = "ClipAI 設定";
        ClientSize = new Size(610, 468);
        MinimumSize = new Size(490, 420);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MaximizeBox = MinimizeBox = false;

        dark.Checked = current.DarkMode;
        transparent.Checked = current.TransparentBackground;
        transparent.Enabled = WindowAppearance.SupportsBackdrop;
        provider.Items.AddRange(["OpenAI", "OpenRouter", "OpenAI互換（Responses）", "Gemini 3.8 Flash", "Gemini（独自・api-key）", "Claude Code（CLI）"]);
        int claudeIndex = provider.Items.Count - 1;
        bool UseCli() => provider.SelectedIndex == claudeIndex;
        provider.SelectedIndex = current.Llm.UseClaudeCode ? claudeIndex : (int)current.Llm.Provider;
        url.Text = UseCli() ? "" : current.Llm.Url;
        model.Text = UseCli() ? "" : current.Llm.Model;
        savedInstruction.Text = current.SavedInstruction;
        clearKey.Visible = current.Llm.ApiKey.Length > 0;
        businessMode.Checked = current.Llm.BusinessMode;
        approvedEndpoint.Text = current.Llm.ApprovedEndpoint;

        var pages = new TabControl { Dock = DockStyle.Fill, Padding = new Point(22, 7) };
        TableLayoutPanel Page(string title)
        {
            var page = new TabPage(title);
            var table = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(18, 12, 18, 6), ColumnCount = 2 };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            page.AutoScroll = true;
            page.Controls.Add(table);
            pages.TabPages.Add(page);
            return table;
        }
        var controls = Page("表示と操作");
        var ai = Page("AI");

        var display = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        display.Controls.AddRange([dark, transparent]);
        var selection = new CheckBox { Text = "選択時の操作を表示", AutoSize = true, Checked = !current.HideSelectionTools };
        display.Controls.Add(selection);
        AddRow(controls, "表示", display);
        var scheme = new ComboBox { AccessibleName = "カラースキーム", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        scheme.Items.AddRange(["標準", "Monokai", "Dracula", "Nord"]);
        scheme.SelectedItem = current.Scheme;
        scheme.SelectedIndexChanged += (_, _) => { if (scheme.SelectedIndex > 0) dark.Checked = true; };
        dark.CheckedChanged += (_, _) => { if (!dark.Checked) scheme.SelectedIndex = 0; };
        AddRow(controls, "カラースキーム", scheme);
        var wrap = new CheckBox { Text = "右端で折り返す", Checked = current.Wrap, AutoSize = true };
        var lines = new CheckBox { Text = "行番号を表示", Checked = current.LineNumbers, AutoSize = true };
        var editor = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        editor.Controls.AddRange([wrap, lines]);
        AddRow(controls, "本文", editor);

        var family = current.BodyFont;
        var font = ActionButton(family.Length == 0 ? "既定のフォント…" : family, 190);
        font.AccessibleName = "本文フォント";
        var points = new NumericUpDown { AccessibleName = "文字サイズ", Minimum = 7, Maximum = 48, Value = current.Points, Width = 60 };
        var fonts = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        fonts.Controls.AddRange([font, points, new Label { Text = "pt", AutoSize = true }]);
        AddRow(controls, "フォント", fonts);
        font.Click += (_, _) =>
        {
            using var sample = new Font(family.Length == 0 ? Font.Name : family, (float)points.Value);
            using var picker = new FontDialog { Font = sample, MinSize = 7, MaxSize = 48, ShowEffects = false, FontMustExist = true };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            family = picker.Font.Name;
            font.Text = family;
            points.Value = Math.Clamp((int)Math.Round(picker.Font.SizeInPoints), 7, 48);
        };
        var tabWidth = new NumericUpDown { AccessibleName = "タブ幅", Minimum = 1, Maximum = 16, Value = current.TabColumns, Width = 60 };
        AddRow(controls, "タブ幅", tabWidth);
        var copyMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = "コピーの既定動作" };
        copyMode.Items.AddRange(["本文全体", "選択範囲のみ", "コピーして戻る", "原文", "MarkdownをHTMLでコピー"]);
        copyMode.SelectedIndex = current.CopyMode;
        AddRow(controls, "コピー", copyMode);
        AddRow(ai, "LLMプロバイダ", provider);
        AddRow(ai, "API URL", url);
        AddRow(ai, "モデル", model);
        AddRow(ai, "APIキー", apiKey);
        AddRow(ai, "", clearKey);
        AddRow(ai, "安全", businessMode);
        AddRow(ai, "許可URL", approvedEndpoint);
        AddRow(ai, "定型指示\n1行につき1件", savedInstruction);
        AddRow(ai, "完了動作", new Label
        {
            Text = "行頭に [コピー] または [コピーして戻る] を付けると、候補採用後の動作を指定できます。",
            AutoSize = true, MaximumSize = new Size(390, 0)
        });

        var shortcut = ActionButton("ショートカットを設定", 176);
        var shortcutStatus = new Label { Text = ClipboardActivation.ShortcutKeys, AutoSize = true, Margin = new Padding(9, 10, 0, 0) };
        var shortcuts = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        shortcuts.Controls.AddRange([shortcut, shortcutStatus]);
        shortcut.Click += (_, _) => shortcutStatus.Text = installShortcut();
        AddRow(controls, "取り込み", shortcuts);
        AddRow(ai, "", validation);

        var ok = ActionButton("OK", 96, true);
        var cancel = ActionButton("キャンセル", 104);
        cancel.DialogResult = DialogResult.Cancel;
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            Padding = new Padding(8),
            FlowDirection = FlowDirection.RightToLeft
        };
        actions.Controls.AddRange([cancel, ok]);
        Controls.Add(pages);
        Controls.Add(actions);
        AcceptButton = ok;
        CancelButton = cancel;

        LlmSettings Input() => new((LlmProvider)provider.SelectedIndex, url.Text.Trim(), model.Text.Trim());
        void RefreshHints()
        {
            url.Enabled = !UseCli() && provider.SelectedIndex != (int)LlmProvider.Gemini;
            model.Enabled = url.Enabled && provider.SelectedIndex != (int)LlmProvider.CustomGemini;
            apiKey.Enabled = !UseCli() && !clearKey.Checked;
            approvedEndpoint.Enabled = businessMode.Checked;
            clearKey.Visible = !UseCli() && current.Llm.ApiKey.Length > 0;
            if (UseCli())
            {
                url.PlaceholderText = "claude.exe（外部AIに送信）";
                model.PlaceholderText = "Claude Code の既定モデル";
                apiKey.PlaceholderText = "Claude Code の認証を使用";
                return;
            }
            var input = Input();
            var custom = input.Provider == LlmProvider.CustomGemini;
            url.PlaceholderText = custom ? "https://…/models/…:generateContent（完全URL）" : input.DefaultUrl;
            model.PlaceholderText = custom ? "接続先のURLで指定" : input.DefaultModel;
            apiKey.PlaceholderText = current.Llm.ApiKey.Length > 0 && input.SameEndpoint(current.Llm)
                ? "空欄で保存済みのキーを保持" : "APIキーを入力";
        }

        provider.SelectedIndexChanged += (_, _) =>
        {
            validation.Text = "";
            bool saved = provider.SelectedIndex == (int)current.Llm.Provider;
            url.Text = saved ? current.Llm.Url : "";
            model.Text = saved ? current.Llm.Model : "";
            apiKey.Clear();
            RefreshHints();
        };
        url.TextChanged += (_, _) => RefreshHints();
        clearKey.CheckedChanged += (_, _) => RefreshHints();
        businessMode.CheckedChanged += (_, _) =>
        {
            RefreshHints();
            validation.Text = current.Llm.BusinessMode && !businessMode.Checked
                ? "業務モード解除後、自動保存・復元は次回起動から再開します。現在のタブは必要に応じて明示保存してください。"
                : "";
        };
        ok.Click += (_, _) =>
        {
            var input = UseCli() ? current.Llm : Input();
            try
            {
                input = input with { UseClaudeCode = UseCli(), BusinessMode = businessMode.Checked,
                    ApprovedEndpoint = approvedEndpoint.Text.Trim() };
                input.ResolveApprovedUrl();
                if (!UseCli() && input.Provider != LlmProvider.CustomGemini && input.Model.Length == 0 && input.DefaultModel.Length == 0)
                    throw new InvalidOperationException("モデル名を入力してください。");
            }
            catch (InvalidOperationException ex)
            {
                pages.SelectedIndex = 1;
                validation.Text = ex.Message;
                return;
            }

            var key = clearKey.Checked ? "" : apiKey.Text.Trim();
            if (!clearKey.Checked && key.Length == 0 && input.SameEndpoint(current.Llm))
                key = current.Llm.ApiKey;

            SelectedSettings = current with { Scheme = scheme.Text, DarkMode = dark.Checked, TransparentBackground = transparent.Checked,
                Wrap = wrap.Checked, LineNumbers = lines.Checked, TabColumns = (int)tabWidth.Value,
                BodyFont = family.Length == 0 && points.Value != current.Points ? Font.Name : family, Points = (int)points.Value,
                Position = current.Position, CopyMode = copyMode.SelectedIndex, HideSelectionTools = !selection.Checked,
                Llm = input with { ApiKey = UseCli() ? current.Llm.ApiKey : key, UseClaudeCode = UseCli(),
                    BusinessMode = businessMode.Checked, ApprovedEndpoint = approvedEndpoint.Text.Trim() },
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
        field.Margin = new Padding(3, 6, 3, 6);
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(0, 10, 4, 0) }, 0, row);
        table.Controls.Add(field, 1, row);
    }
}
