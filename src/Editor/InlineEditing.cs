using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using Microsoft.VisualBasic;
using System.Text;
using System.Text.Json;

internal sealed partial class TextItemView
{
    private FlowLayoutPanel? findBar;
    private Action<bool>? navigate;
    private Font? editorFont;
    private string? importedHtml;
    private string? importedRtf;
    private int tabColumns = 4;
    internal bool IsTemporary;
    internal PreviewForm? OwnerWindow;
    internal string Body => result.Text;
    internal string Feedback => status.Text;
    internal void FocusPrompt() => instruction.Focus();
    internal void RefreshSide(Image image) { if (side is not null) side.Image = image; }

    internal void SetCompact(bool value)
    {
        if (result.Parent?.Parent is not TableLayoutPanel layout) return;
        if (value) HideSearch();
        layout.GetControlFromPosition(0, 1)!.Visible = !value;
        layout.GetControlFromPosition(0, 2)!.Visible = !value;
        layout.RowStyles[1].Height = value ? 0 : Math.Max(40, (1 + instruction.GetLineFromCharIndex(instruction.TextLength)) * instruction.Font.Height + 21);
    }

    internal void Append(string separator)
    {
        if (Processing || difference is not null) return;
        try
        {
            var append = Clipboard.GetText();
            if (append.Length == 0) { status.Text = "追加する文章がありません"; return; }
            RecordPendingManualEdit();
            var text = result.Text;
            var joined = text + (text.Length == 0 ? "" : separator) + append;
            ApplyChange(joined, joined.Length, 0);
            result.ScrollToCaret();
        }
        catch (ExternalException) { status.Text = "読み込みに失敗しました"; }
    }

    internal void OfferFormat(string format)
    {
        var button = new IconButton("\uE8C8", "取り込み形式で原文をコピー");
        button.Click += (_, _) =>
        {
            try
            {
                OwnerWindow?.WriteClipboard(() => Clipboard.SetData(format, original), IsTemporary);
                status.Text = format + " の原文をコピーしました";
            }
            catch (Exception ex) when (ex is ExternalException or ArgumentException)
            { status.Text = "コピーできません"; }
        };
        ActionBar.Controls.Add(button);
    }

    internal void OfferFormats(string plain, IReadOnlyDictionary<string, string> formats)
    {
        if (formats.Count == 0) return;
        formats.TryGetValue(DataFormats.Html, out importedHtml);
        formats.TryGetValue(DataFormats.Rtf, out importedRtf);
        var button = new IconButton("\uE8D2", "取り込み形式を切り替え");
        button.SetDescription("同じクリップボード項目のテキスト・HTML・RTFを切り替え");
        button.Click += (_, _) =>
        {
            var menu = MenuForActions();
            void Add(string title, string value, string? rawFormat = null)
            {
                menu.Items.Add(title + "を本文に表示", null, (_, _) =>
                {
                    var converted = rawFormat == DataFormats.Html ? ClipboardFormatText.FromHtml(value)
                        : rawFormat == DataFormats.Rtf ? ClipboardFormatText.FromRtf(value) : value;
                    RecordPendingManualEdit();
                    ApplyChange(converted, 0, 0);
                    status.Text = title + "へ切り替えました  ·  Ctrl+Zで戻せます";
                });
                if (rawFormat is not null)
                    menu.Items.Add(title + "の原データをコピー", null, (_, _) =>
                    {
                        try
                        {
                            OwnerWindow?.WriteClipboard(() => Clipboard.SetData(rawFormat, value), IsTemporary);
                            status.Text = title + "の原データをコピーしました";
                        }
                        catch (Exception ex) when (ex is ExternalException or ArgumentException)
                        { status.Text = "コピーできません"; }
                    });
            }
            Add("プレーンテキスト", plain);
            if (formats.TryGetValue(DataFormats.Html, out var html)) Add("HTML", html, DataFormats.Html);
            if (formats.TryGetValue(DataFormats.Rtf, out var rtf)) Add("RTF", rtf, DataFormats.Rtf);
            menu.Show(button, 0, button.Height);
        };
        ActionBar.Controls.Add(button);
    }

    internal void ConvertImportedHtmlToMarkdown()
    {
        if (Processing || difference is not null || suggestion is not null || string.IsNullOrEmpty(importedHtml)) return;
        var converted = ClipboardFormatText.HtmlToMarkdown(importedHtml);
        if (converted == result.Text) { status.Text = "Markdownへの変換結果は同じです"; return; }
        ShowSuggestion(result.Text, converted, "HTMLをローカルでMarkdown化", 0, 0, CompletionAction.Stay,
            local: true, additionalWarning: ClipboardFormatText.MarkdownLossWarning(importedHtml));
    }

    internal void ConvertImportedRtfToMarkdown()
    {
        if (Processing || difference is not null || suggestion is not null || string.IsNullOrEmpty(importedRtf)) return;
        if (!ClipboardFormatText.TryRtfToMarkdown(importedRtf, out var converted))
        { status.Text = "RTFをMarkdownへ変換できません"; return; }
        if (converted == result.Text) { status.Text = "Markdownへの変換結果は同じです"; return; }
        ShowSuggestion(result.Text, converted, "RTFをローカルでMarkdown化", 0, 0, CompletionAction.Stay,
            local: true, additionalWarning: ClipboardFormatText.RtfMarkdownLossWarning(importedRtf));
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SetStops(IntPtr window, int message, IntPtr count, ref int stop);
    private void ApplyTabWidth()
    {
        int stop = tabColumns * 4;
        SetStops(result.Handle, 0x00CB, (IntPtr)1, ref stop);
        result.Invalidate();
    }

    internal void ApplyEditorOptions(AppSettings options, bool defaults)
    {
        if (options.BodyFont.Length > 0 || result.Font.SizeInPoints != options.Points)
            ChangeFont(options.BodyFont.Length == 0 ? WindowAppearance.BodyFont.Name : options.BodyFont, options.Points);
        tabColumns = options.TabColumns;
        if (result.IsHandleCreated) ApplyTabWidth();
        if (defaults)
        {
            if (result.WordWrap != options.Wrap) ToggleWrap();
            if ((numbers is not null) != options.LineNumbers) ToggleNumbers();
            if (numbers is not null) numbers.Visible = difference is null;
        }
    }

    private void ChangeFont(string name, float points)
    {
        var old = editorFont;
        try
        {
            editorFont = new Font(name, Math.Clamp(points, 7, 48), FontStyle.Regular, GraphicsUnit.Point);
            result.Font = editorFont;
            old?.Dispose();
            if (numbers is not null)
            {
                numbers.Width = GutterWidth();
                numbers.Invalidate();
            }
        }
        catch (ArgumentException) { status.Text = "フォントを使用できません"; }
    }

    private void HideSearch()
    {
        findBar?.Dispose();
        findBar = null;
        navigate = null;
    }

    internal void InlineSearch(bool replace)
    {
        if (Processing || difference is not null) return;
        HideSearch();
        var bar = findBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        var query = new TextBox { Width = 150, AccessibleName = "検索語", Text = search };
        var value = new TextBox { Width = 130, AccessibleName = "置換後", Visible = replace };
        var exact = new CheckBox { Text = "Aa", AutoSize = true, AccessibleName = "大文字小文字を区別" };
        var regex = new CheckBox { Text = ".*", AutoSize = true, AccessibleName = "正規表現" };
        int start = result.SelectionStart, length = result.SelectionLength;
        var selected = new CheckBox { Text = "選択内", AutoSize = true, Enabled = length > 0 };
        var total = new Label { AutoSize = true, Padding = new Padding(0, 6, 0, 0) };
        bar.Controls.AddRange([query, exact, regex, selected, total]);
        void ButtonFor(string label, Action action)
        {
            var b = new Button { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Text = label };
            b.Click += (_, _) => action();
            bar.Controls.Add(b);
        }

        string? previous = null;
        bool applying = false;
        void Scan(int step = 0, int change = 0)
        {
            if (Processing || difference is not null || applying) return;
            search = query.Text;
            if (search.Length == 0) { total.Text = ""; return; }
            var body = result.Text;
            if (previous != body && previous is not null && selected.Enabled)
            {
                selected.Enabled = false;
                if (selected.Checked) { total.Text = "範囲を再指定"; return; }
            }
            if (selected.Checked && !selected.Enabled) { total.Text = "範囲を再指定"; return; }
            previous = body;
            var offset = selected.Checked ? start : 0;
            var input = selected.Checked ? body.Substring(start, length) : body;
            try
            {
                var matcher = new Regex(regex.Checked ? search : Regex.Escape(search),
                    RegexOptions.CultureInvariant | (exact.Checked ? RegexOptions.None : RegexOptions.IgnoreCase),
                    TimeSpan.FromMilliseconds(120));
                var matches = new List<Match>();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                for (var m = matcher.Match(input); m.Success; m = m.NextMatch())
                {
                    if (matches.Count >= 20000 || clock.ElapsedMilliseconds > 250)
                    { total.Text = "対象を絞ってください"; return; }
                    matches.Add(m);
                }
                if (matches.Count == 0) { total.Text = "0 件"; return; }
                int anchor = result.SelectionStart - offset;
                var index = step < 0 ? matches.FindLastIndex(m => m.Index < anchor) :
                    matches.FindIndex(m => step > 0 ? m.Index > anchor : m.Index >= anchor);
                if (index < 0) index = step < 0 ? matches.Count - 1 : 0;
                var hit = matches[index];
                total.Text = $"{index + 1}/{matches.Count}";
                if (change == 0)
                {
                    result.Select(offset + hit.Index, hit.Length);
                    result.ScrollToCaret();
                    return;
                }
                var output = new StringBuilder();
                int cursor = 0;
                foreach (var m in matches)
                {
                    if (change == 1 && m != hit) continue;
                    var replacement = regex.Checked ? m.Result(value.Text) : value.Text;
                    if (output.Length + (long)replacement.Length + m.Index - cursor > 8_000_000 ||
                        replacement.Contains('\0')) { total.Text = "置換を中止"; return; }
                    output.Append(input, cursor, m.Index - cursor).Append(replacement);
                    cursor = m.Index + m.Length;
                }
                output.Append(input, cursor, input.Length - cursor);
                var next = body.Remove(offset, input.Length).Insert(offset, output.ToString());
                if (next == body) return;
                RecordPendingManualEdit();
                applying = true;
                try
                {
                    int caret = change == 1 ? offset + hit.Index + hit.Length + next.Length - body.Length : offset;
                    ApplyChange(next, caret, 0);
                    previous = next;
                    if (selected.Checked) length = output.Length;
                    else selected.Enabled = false;
                    total.Text = $"{(change == 1 ? 1 : matches.Count)} 件置換";
                }
                finally { applying = false; }
            }
            catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
            { total.Text = "検索式を確認"; }
        }
        ButtonFor("↑", () => Scan(-1));
        ButtonFor("↓", () => Scan(1));
        if (replace)
        {
            bar.Controls.Add(value);
            ButtonFor("置換", () => Scan(0, 1));
            ButtonFor("全置換", () => Scan(0, 2));
        }
        ButtonFor("×", () => { HideSearch(); result.Focus(); });
        query.TextChanged += (_, _) => Scan();
        exact.CheckedChanged += (_, _) => Scan();
        regex.CheckedChanged += (_, _) => Scan();
        selected.CheckedChanged += (_, _) => Scan();
        query.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Scan(e.Shift ? -1 : 1); } };
        navigate = reverse => Scan(reverse ? -1 : 1);
        WindowAppearance.ApplyPalette(bar, Host is { DarkMode: true });
        canvas.Controls.Add(bar);
        bar.SendToBack();
        previous = result.Text;
        query.Focus();
        query.SelectAll();
        Scan();
    }

    private static readonly string[] Extras = ["全角", "半角", "ひらがな", "カタカナ", "行頭に追加", "行末に追加",
        "インデント増", "インデント減", "Base64変換", "Base64復号", "JSONエスケープ解除", "HTMLエンティティ変換",
        "HTMLエンティティ解除", "CSVからTSV", "TSVからCSV", "Markdown表", "UUID生成", "Unix時刻変換"];

    internal void PromptTsvColumnExtraction()
    {
        var (reference, width) = TsvColumnReference();
        var specification = QuickDialog.InputWithReference(this, "TSVの列を抽出", "列番号を順番に入力（例: 1,3）",
            reference, value => ValidateTsvColumnSpecification(value, width));
        if (specification is not null) ExtractTsvColumns(specification);
    }

    internal (string Reference, int Width) TsvColumnReference()
    {
        int start = result.SelectionLength > 0 ? result.SelectionStart : 0;
        int length = result.SelectionLength > 0 ? result.SelectionLength : result.TextLength;
        try
        {
            var rows = ParseDelimited(result.Text.Substring(start, length), '\t');
            var first = rows.FirstOrDefault() ?? [];
            int width = rows.Count == 0 ? 0 : rows.Max(row => row.Count);
            var lines = Enumerable.Range(0, width)
                .Select(index => $"{index + 1}  {ReferenceCell(index < first.Count ? first[index] : "")}");
            return ($"先頭行のセル（参考）{Environment.NewLine}{string.Join(Environment.NewLine, lines)}", width);
        }
        catch (FormatException)
        {
            return ("先頭行のセルを読み取れません（TSVの引用符を確認してください）", 0);
        }
    }

    private static string ReferenceCell(string value)
    {
        if (value.Length == 0) return "[空欄]";
        var display = value.Replace("\r\n", " ↵ ", StringComparison.Ordinal)
            .Replace("\r", " ↵ ", StringComparison.Ordinal).Replace("\n", " ↵ ", StringComparison.Ordinal)
            .Replace("\t", " ⇥ ", StringComparison.Ordinal);
        return display.Length <= 80 ? display : display[..77] + "…";
    }

    private static bool TryParseTsvColumnSpecification(string specification, out List<int> columns)
    {
        columns = [];
        if (!Regex.IsMatch(specification, @"^\s*[1-9]\d*\s*(?:,\s*[1-9]\d*\s*)*$", RegexOptions.CultureInvariant))
            return false;
        foreach (var part in specification.Split(','))
        {
            if (!int.TryParse(part.Trim(), out int column)) return false;
            columns.Add(column - 1);
        }
        return columns.Count > 0;
    }

    private static string? ValidateTsvColumnSpecification(string specification, int width)
    {
        if (!TryParseTsvColumnSpecification(specification, out var columns))
            return "列番号は 1,3 の形式で入力してください";
        if (width <= 0) return "先頭行を読み取れません";
        return columns.Any(column => column >= width) ? $"列は1〜{width}で指定してください" : null;
    }

    internal void ExtractTsvColumns(string specification)
    {
        if (Processing || difference is not null || suggestion is not null) return;
        if (!TryParseTsvColumnSpecification(specification, out var columns))
        { status.Text = "列番号は 1,3 の形式で入力してください"; return; }
        int start = result.SelectionLength > 0 ? result.SelectionStart : 0;
        int length = result.SelectionLength > 0 ? result.SelectionLength : result.TextLength;
        var input = result.Text.Substring(start, length);
        try
        {
            var rows = ParseDelimited(input, '\t');
            int width = rows.Count == 0 ? 0 : rows.Max(row => row.Count);
            if (columns.Any(column => column >= width))
            { status.Text = $"列は1〜{width}で指定してください"; return; }
            var selected = rows.Select(row => columns.Select(column => column < row.Count ? row[column] : "").ToArray()).ToArray();
            var converted = WriteDelimited(selected, '\t');
            var after = result.Text.Remove(start, length).Insert(start, converted);
            if (after == result.Text) { status.Text = "抽出結果は同じです"; return; }
            var warnings = new List<string>();
            if (rows.Select(row => row.Count).Distinct().Skip(1).Any()) warnings.Add("列数が不揃いの行は不足セルを空欄にしました");
            if (selected.SelectMany(row => row).Any(IsFormulaLike)) warnings.Add("=、+、-、@で始まるセルがあります（値は実行せず保持）");
            ShowSuggestion(result.Text, after, $"TSV列 {string.Join(",", columns.Select(column => column + 1))} を抽出",
                start, length, CompletionAction.Stay, local: true, additionalWarning: string.Join("  ·  ", warnings));
        }
        catch (FormatException) { status.Text = "TSVの引用符を確認してください"; }
    }

    internal void PromptTsvRowExtraction()
    {
        var columnText = QuickDialog.Input(this, "TSVの行を抽出", "完全一致で調べる列番号（先頭行は見出しとして残します）");
        if (columnText is null) return;
        var value = QuickDialog.Input(this, "TSVの行を抽出", "残す値（空欄の行を残す場合は空のままOK）");
        if (value is not null) ExtractTsvRows(columnText, value);
    }

    internal void ExtractTsvRows(string columnText, string value)
    {
        if (Processing || difference is not null || suggestion is not null) return;
        if (!int.TryParse(columnText.Trim(), out int column) || column <= 0)
        { status.Text = "列番号を確認してください"; return; }
        int start = result.SelectionLength > 0 ? result.SelectionStart : 0;
        int length = result.SelectionLength > 0 ? result.SelectionLength : result.TextLength;
        var input = result.Text.Substring(start, length);
        try
        {
            var rows = ParseDelimited(input, '\t');
            int width = rows.Count == 0 ? 0 : rows.Max(row => row.Count);
            if (column > width)
            { status.Text = $"列は1〜{width}で指定してください"; return; }
            var selected = rows.Take(1).Concat(rows.Skip(1).Where(row =>
                string.Equals(column <= row.Count ? row[column - 1] : "", value, StringComparison.Ordinal))).ToArray();
            var converted = WriteDelimited(selected, '\t');
            var after = result.Text.Remove(start, length).Insert(start, converted);
            if (after == result.Text) { status.Text = "抽出結果は同じです"; return; }
            var warnings = new List<string>();
            if (rows.Select(row => row.Count).Distinct().Skip(1).Any())
                warnings.Add("列数が不揃いの行は不足セルを空欄として比較しました");
            if (selected.SelectMany(row => row).Any(IsFormulaLike))
                warnings.Add("=、+、-、@で始まるセルがあります（値は実行せず保持）");
            warnings.Add($"{Math.Max(0, rows.Count - selected.Length)} 行を候補から除外");
            ShowSuggestion(result.Text, after, $"TSV列 {column} が「{value}」の行を抽出",
                start, length, CompletionAction.Stay, local: true, additionalWarning: string.Join("  ·  ", warnings));
        }
        catch (FormatException) { status.Text = "TSVの引用符を確認してください"; }
    }

    internal void PromptTsvRowSort()
    {
        var columnText = QuickDialog.Input(this, "TSVの行を並べ替え", "文字列順で比べる列番号（先頭行は見出しとして残します）");
        if (columnText is null) return;
        QuickDialog.Choose(this, "TSVの並べ替え順", [
            ("昇順（文字列）", () => SortTsvRows(columnText, descending: false)),
            ("降順（文字列）", () => SortTsvRows(columnText, descending: true))
        ]);
    }

    internal void SortTsvRows(string columnText, bool descending)
    {
        if (Processing || difference is not null || suggestion is not null) return;
        if (!int.TryParse(columnText.Trim(), out int column) || column <= 0)
        { status.Text = "列番号を確認してください"; return; }
        int start = result.SelectionLength > 0 ? result.SelectionStart : 0;
        int length = result.SelectionLength > 0 ? result.SelectionLength : result.TextLength;
        var input = result.Text.Substring(start, length);
        try
        {
            var rows = ParseDelimited(input, '\t');
            int width = rows.Count == 0 ? 0 : rows.Max(row => row.Count);
            if (column > width)
            { status.Text = $"列は1〜{width}で指定してください"; return; }
            var indexed = rows.Skip(1).Select((row, index) => (Row: row, Index: index));
            var ordered = descending
                ? indexed.OrderByDescending(item => column <= item.Row.Count ? item.Row[column - 1] : "", StringComparer.Ordinal)
                    .ThenBy(item => item.Index)
                : indexed.OrderBy(item => column <= item.Row.Count ? item.Row[column - 1] : "", StringComparer.Ordinal)
                    .ThenBy(item => item.Index);
            var sorted = rows.Take(1).Concat(ordered.Select(item => item.Row)).ToArray();
            var converted = WriteDelimited(sorted, '\t');
            var after = result.Text.Remove(start, length).Insert(start, converted);
            if (after == result.Text) { status.Text = "すでに指定した順序です"; return; }
            var warnings = new List<string> { "文字列順です（数値・日付へ変換しません）" };
            if (rows.Select(row => row.Count).Distinct().Skip(1).Any())
                warnings.Add("列数が不揃いの行は不足セルを空欄として比較しました");
            if (sorted.SelectMany(row => row).Any(IsFormulaLike))
                warnings.Add("=、+、-、@で始まるセルがあります（値は実行せず保持）");
            ShowSuggestion(result.Text, after, $"TSV列 {column} を文字列{(descending ? "降順" : "昇順")}で並べ替え",
                start, length, CompletionAction.Stay, local: true, additionalWarning: string.Join("  ·  ", warnings));
        }
        catch (FormatException) { status.Text = "TSVの引用符を確認してください"; }
    }

    private string Extra(string name, string input)
    {
        if (name is "全角" or "半角" or "ひらがな" or "カタカナ")
            return Strings.StrConv(input, name switch { "全角" => VbStrConv.Wide, "半角" => VbStrConv.Narrow,
                "ひらがな" => VbStrConv.Hiragana, _ => VbStrConv.Katakana }, 1041) ?? input;
        if (name is "行頭に追加" or "行末に追加" or "インデント増" or "インデント減")
        {
            var affix = name.StartsWith("行", StringComparison.Ordinal) ? QuickDialog.Input(this, name, "") : "";
            if (affix is null) return input;
            return string.Join(input.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n",
                input.ReplaceLineEndings("\n").Split('\n').Select(line => name switch
                {
                    "行頭に追加" => affix + line, "行末に追加" => line + affix, "インデント増" => "\t" + line,
                    _ => line.StartsWith('\t') ? line[1..] : line[Math.Min(tabColumns, line.Length - line.TrimStart(' ').Length)..]
                }));
        }
        return name switch
        {
            "Base64変換" => Convert.ToBase64String(Encoding.UTF8.GetBytes(input)),
            "Base64復号" => new UTF8Encoding(false, true).GetString(Convert.FromBase64String(input)),
            "JSONエスケープ解除" => JsonSerializer.Deserialize<string>(input.StartsWith('"') ? input : "\"" + input + "\"") ?? "",
            "HTMLエンティティ変換" => System.Net.WebUtility.HtmlEncode(input),
            "HTMLエンティティ解除" => System.Net.WebUtility.HtmlDecode(input),
            "CSVからTSV" or "TSVからCSV" or "Markdown表" => ConvertTable(name, input),
            "UUID生成" => Guid.NewGuid().ToString(),
            "Unix時刻変換" => long.TryParse(input, out var unix)
                ? (Math.Abs((double)unix) >= 100000000000 ? DateTimeOffset.FromUnixTimeMilliseconds(unix) :
                    DateTimeOffset.FromUnixTimeSeconds(unix)).ToString("O")
                : DateTimeOffset.Parse(input).ToUnixTimeSeconds().ToString(),
            _ => input
        };
    }

    private static string ConvertTable(string name, string input)
    {
        bool md = name == "Markdown表";
        char outputDelimiter = name == "CSVからTSV" ? '\t' : ',';
        char inputDelimiter = name == "TSVからCSV" || md && input.Contains('\t') ? '\t' : ',';
        var parsed = ParseDelimited(input, inputDelimiter);
        var rows = new List<string>();
        foreach (var fields in parsed)
        {
            if (md)
            {
                rows.Add("| " + string.Join(" | ", fields.Select(f => f.Replace("|", "\\|").ReplaceLineEndings("<br>"))) + " |");
                if (rows.Count == 1) rows.Add("| " + string.Join(" | ", fields.Select(_ => "---")) + " |");
            }
            else rows.Add(WriteDelimited([fields], outputDelimiter));
        }
        return string.Join(Environment.NewLine, rows);
    }

    private static List<List<string>> ParseDelimited(string input, char delimiter)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        bool quoted = false, fieldStart = true, afterRecord = false;
        for (int index = 0; index < input.Length; index++)
        {
            char current = input[index];
            if (quoted)
            {
                if (current == '"')
                {
                    if (index + 1 < input.Length && input[index + 1] == '"') { field.Append('"'); index++; }
                    else quoted = false;
                }
                else field.Append(current);
                continue;
            }
            if (current == '"' && fieldStart) { quoted = true; fieldStart = false; afterRecord = false; continue; }
            if (current == delimiter)
            {
                row.Add(field.ToString()); field.Clear(); fieldStart = true; afterRecord = false; continue;
            }
            if (current is '\r' or '\n')
            {
                if (current == '\r' && index + 1 < input.Length && input[index + 1] == '\n') index++;
                row.Add(field.ToString()); field.Clear(); rows.Add(row); row = []; fieldStart = true; afterRecord = true; continue;
            }
            field.Append(current); fieldStart = false; afterRecord = false;
        }
        if (quoted) throw new FormatException("Unclosed quoted field");
        if (!afterRecord || row.Count > 0 || field.Length > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows;
    }

    private static string WriteDelimited(IEnumerable<IReadOnlyList<string>> rows, char delimiter) =>
        string.Join(Environment.NewLine, rows.Select(row => string.Join(delimiter, row.Select(field =>
            field.IndexOfAny([delimiter, '"', '\r', '\n']) >= 0 ? "\"" + field.Replace("\"", "\"\"") + "\"" : field))));

    private static bool IsFormulaLike(string value)
    {
        var trimmed = value.TrimStart();
        return trimmed.Length > 0 && trimmed[0] is '=' or '+' or '-' or '@';
    }
}
