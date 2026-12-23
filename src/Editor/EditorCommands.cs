using System.Text.Json;

internal sealed partial class TextItemView
{
    private string search = "";
    private Panel? numbers;
    private readonly List<string> prompts = [];
    private int promptIndex = -1;
    private string draft = "";
    private string comparison = "";
    private enum CompletionAction { Stay, Copy, CopyAndReturn }
    private sealed record PresetCommand(string Label, string Prompt, CompletionAction Completion);
    private PresetCommand[] presets = [];

    private static PresetCommand ParsePreset(string value)
    {
        const string copyReturn = "[コピーして戻る]";
        const string copy = "[コピー]";
        if (value.StartsWith(copyReturn, StringComparison.OrdinalIgnoreCase))
        {
            var prompt = value[copyReturn.Length..].Trim();
            return new(prompt, prompt, CompletionAction.CopyAndReturn);
        }
        if (value.StartsWith(copy, StringComparison.OrdinalIgnoreCase))
        {
            var prompt = value[copy.Length..].Trim();
            return new(prompt, prompt, CompletionAction.Copy);
        }
        return new(value, value, CompletionAction.Stay);
    }

    internal string SuggestedTitle()
    {
        var value = original.AsSpan().TrimStart();
        var end = value.IndexOfAny('\r', '\n');
        if (end >= 0)
            value = value[..end];
        if (value.Length > 40)
            value = value[..(char.IsHighSurrogate(value[39]) ? 39 : 40)];
        return value.ToString().Trim().Replace('\t', ' ');
    }

    internal void ConversionMenu(MenuEntries commands)
    {
        if (!CanEditBody) return;
        foreach (var name in new[] { "前後の空白削除", "空行削除", "改行削除", "重複行削除", "JSON整形", "URLエンコード",
            "URLデコード", "大文字", "小文字", "行の並べ替え" })
            commands.Add(name, () => Transform(name));
        commands.Divide();
        foreach (var name in Extras) commands.Add(name, () => Transform(name));
        commands.Add("TSVの列を抽出…", PromptTsvColumnExtraction);
        commands.Add("TSVの行を抽出…", PromptTsvRowExtraction);
        commands.Add("TSVの行を並べ替え…", PromptTsvRowSort);
    }

    private void RunPreset()
    {
        if (presets.Length == 1)
            _ = RunEditAsync(presets[0].Prompt, completion: presets[0].Completion);
        else
        {
            var actions = new List<(string, Action)>();
            foreach (var preset in presets)
                actions.Add((preset.Label, () => _ = RunEditAsync(preset.Prompt, completion: preset.Completion)));
            QuickDialog.Choose(this, "定型指示を選んでAIに送信", actions);
        }
    }

    private void Recall(int step)
    {
        if (prompts.Count == 0)
            return;
        if (promptIndex < 0)
            draft = instruction.Text;
        promptIndex = Math.Clamp(promptIndex + step, -1, prompts.Count - 1);
        instruction.Text = promptIndex < 0 ? draft : prompts[promptIndex];
        instruction.SelectionStart = instruction.TextLength;
    }

    internal void FindText(bool ask, bool backwards = false)
    {
        if (ask || search.Length == 0)
        {
            var query = QuickDialog.Input(this, "本文を検索  ·  F3 / Shift+F3", result.SelectionLength > 0 ? result.SelectedText : search);
            if (string.IsNullOrEmpty(query))
                return;
            search = query;
        }
        FindNext(search, backwards);
    }

    internal void FindNext(string query, bool backwards)
    {
        if (query.Length == 0)
            return;
        var body = result.Text;
        var start = result.SelectionStart;
        var rule = StringComparison.OrdinalIgnoreCase;
        int index;
        if (backwards)
        {
            index = start == 0 ? -1 : body.LastIndexOf(query, start - 1, rule);
            if (index < 0)
                index = body.LastIndexOf(query, rule);
        }
        else
        {
            index = body.IndexOf(query, start + result.SelectionLength, rule);
            if (index < 0)
                index = body.IndexOf(query, rule);
        }
        if (index < 0)
        {
            status.Text = "見つかりません";
            return;
        }
        result.Focus();
        result.Select(index, query.Length);
        result.ScrollToCaret();
        status.Text = "次へ F3  /  前へ Shift+F3";
    }

    private void ToggleWrap()
    {
        var start = result.SelectionStart;
        var length = result.SelectionLength;
        result.WordWrap = !result.WordWrap;
        result.Select(start, length);
        result.ScrollToCaret();
        numbers?.Invalidate();
    }

    private int GutterWidth() => TextRenderer.MeasureText("00000", result.Font).Width;

    private void ToggleNumbers()
    {
        if (numbers is not null)
        {
            numbers.Dispose();
            numbers = null;
            return;
        }
        numbers = new Panel { Dock = DockStyle.Left, Width = GutterWidth(), AccessibleName = "行番号" };
        numbers.Paint += (sender, e) =>
        {
            if (!result.IsHandleCreated || !result.Visible)
                return;
            var first = result.GetLineFromCharIndex(result.GetCharIndexFromPosition(Point.Empty));
            var textLength = result.TextLength;
            for (var i = first; i <= first + result.Height / result.Font.Height + 1; i++)
            {
                var index = result.GetFirstCharIndexFromLine(i);
                if (index < 0)
                    break;
                // EM_POSFROMCHAR returns no coordinates one past the last character.
                var y = index == textLength && index > 0
                    ? result.GetPositionFromCharIndex(index - 1).Y + result.Font.Height
                    : result.GetPositionFromCharIndex(index).Y;
                TextRenderer.DrawText(e.Graphics, (i + 1).ToString(), result.Font,
                    new Rectangle(0, y + 2, ((Panel)sender!).Width - 4, result.Font.Height),
                    result.ForeColor, TextFormatFlags.Right | TextFormatFlags.NoPadding);
            }
        };
        canvas.Controls.Add(numbers);
        numbers.SendToBack();
    }

    internal void Transform(string name)
    {
        if (Processing || difference is not null)
            return;
        RecordPendingManualEdit();
        var body = result.Text;
        var selected = result.SelectionLength > 0;
        var start = selected ? result.SelectionStart : 0;
        var input = selected ? result.SelectedText : body;
        if (!selected && name == "UUID生成") { start = result.SelectionStart; input = ""; }
        var newline = input.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string Lines(Func<IEnumerable<string>, IEnumerable<string>> map) =>
            string.Join(newline, map(input.ReplaceLineEndings("\n").Split('\n')));
        try
        {
            var output = name switch
            {
                "前後の空白削除" => input.Trim(),
                "空行削除" => Lines(lines => lines.Where(line => !string.IsNullOrWhiteSpace(line))),
                "改行削除" => input.ReplaceLineEndings(""),
                "重複行削除" => Lines(lines => lines.Distinct(StringComparer.Ordinal)),
                "JSON整形" => FormatJson(input),
                "URLエンコード" => Uri.EscapeDataString(input),
                "URLデコード" => Uri.UnescapeDataString(input),
                "大文字" => input.ToUpperInvariant(),
                "小文字" => input.ToLowerInvariant(),
                "行の並べ替え" => Lines(lines => lines.Order(StringComparer.Ordinal)),
                _ => Extra(name, input)
            };
            if (output.Contains('\0'))
                throw new ArgumentException();
            if (input != output)
                ApplyChange(body.Remove(start, input.Length).Insert(start, output), start, selected ? output.Length : 0);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or FormatException)
        {
            status.Text = "変換できません。入力を確認してください";
        }
    }

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private static string FormatJson(string input)
    {
        using var document = JsonDocument.Parse(input);
        return JsonSerializer.Serialize(document.RootElement, Indented).ReplaceLineEndings();
    }

    private void ApplyChange(string text, int start, int length)
    {
        history.Record(new TextEditState(text, true));
        RestoreResult(start, length);
        UpdateResultActions();
        WorkspaceChanged?.Invoke();
    }

    private void ComparePrevious()
    {
        var source = original;
        if (aiVersions is { Length: > 0 } versionsList)
        {
            var index = versionsList.Length - 1;
            if (versionsList[index].Text == result.Text)
                index--;
            if (index >= 0)
                source = versionsList[index].Text;
        }
        ShowDiff(source, "直前の版");
    }

    internal void RevertChange()
    {
        if (difference is not { } display)
            return;
        var line = display.GetLineFromCharIndex(display.SelectionStart);
        var body = result.Text;
        var lines = review is not null && comparison == reviewBase ? review : TextDiff.Compare(comparison, body).Lines;
        RestoreHunk(lines, body, comparison, line);
    }

    private void RestoreHunk(List<DiffLine> lines, string body, string baseline, int line, bool previewOnly = false)
    {
        if (line >= lines.Count || lines[line].Kind == DiffKind.Context)
        {
            status.Text = "赤または緑の行を選んで Ctrl+R";
            return;
        }
        while (line > 0 && lines[line - 1].Kind != DiffKind.Context)
            line--;
        var first = line;
        var before = 0;
        var after = 0;
        for (var i = 0; i < first; i++)
        {
            if (lines[i].Kind != DiffKind.Added) before++;
            if (lines[i].Kind != DiffKind.Removed) after++;
        }
        var removed = 0;
        var added = 0;
        while (line < lines.Count && lines[line].Kind != DiffKind.Context)
        {
            if (lines[line].Kind == DiffKind.Removed)
                removed++;
            else
                added++;
            line++;
        }
        var restored = RestoreBlock(body, after, added, baseline, before, removed, line == lines.Count);
        if (difference is not null) ShowDiff();
        var caret = Math.Min(result.SelectionStart, restored.Length);
        if (previewOnly)
        {
            previewingSuggestion = restoringResult = true;
            try
            {
                result.Text = restored;
                result.Select(caret, 0);
                result.ClearUndo();
            }
            finally { restoringResult = previewingSuggestion = false; }
            status.Text = "この候補ブロックを破棄しました";
        }
        else
        {
            ApplyChange(restored, caret, 0);
            status.Text = "選んだ変更を戻しました  ·  Ctrl+Z で取り消し";
        }
    }

    // Preserve the precise original line endings on both sides, including a final newline.
    private static string RestoreBlock(string body, int after, int count, string source, int before, int oldCount, bool atEnd)
    {
        static (int Start, int End) SpanOf(string text, int first, int length, bool tail)
        {
            if (tail && length == 0)
                return (text.Length, text.Length);
            int start = 0, row = 0;
            if (tail && first == 0)
                return (0, text.Length);
            if (first + length == 0)
                return (0, 0);
            foreach (var part in System.Text.RegularExpressions.Regex.EnumerateMatches(text, @"\r\n|[\r\n\u0085\u000B\u000C\u2028\u2029]"))
            {
                row++;
                var next = part.Index + part.Length;
                if (row == first)
                {
                    if (tail)
                        return (part.Index, text.Length);
                    start = next;
                }
                if (row == first + length)
                    return (start, next);
            }
            return (start, text.Length);
        }
        var a = SpanOf(body, after, count, atEnd);
        var b = SpanOf(source, before, oldCount, atEnd);
        return body[..a.Start] + source[b.Start..b.End] + body[a.End..];
    }
}
