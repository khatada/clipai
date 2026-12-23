using System.Text;
using Markdig;

internal sealed partial class TextItemView
{
    private PreviewForm? Host => OwnerWindow ?? FindForm() as PreviewForm;
    private ContextMenuStrip? popup;
    private PictureBox? side;
    private IconButton? sourceButton, sideButton;
    private List<DiffLine>? review;
    private string reviewBase = "";
    private readonly List<(int Start, int End, int Row)> changes = [];
    // Text of suggestion blocks already reviewed as accepted. This keeps them resolved
    // when another block is discarded and the remaining diff is recalculated.
    private readonly HashSet<string> acceptedSuggestionBlocks = new(StringComparer.Ordinal);
    private int currentChange = -1;
    private bool coarseReview;

    internal string Snippet()
    {
        var body = history.Current.Text;
        return body[..Math.Min(300, body.Length)];
    }

    internal void FocusBody() => result.Focus();

    internal void ConnectSource(TabPage source, ImageItemView origin)
    {
        sourceButton = new IconButton("\uE91B", "元画像へ");
        sideButton = new IconButton("\uE8A1", "元画像と並べる");
        sourceButton.Click += (_, _) =>
        {
            if (source.Parent is TabControl tabs)
                tabs.SelectedTab = source;
        };
        sideButton.Click += (_, _) =>
        {
            if (side is not null)
            {
                side.Dispose();
                side = null;
                return;
            }
            if (origin.IsDisposed) return;
            if (difference is not null) ShowDiff();
            CloseRevisions();
            CloseSide();
            side = new PictureBox { Image = origin.Image, Dock = DockStyle.Right, Width = canvas.Width / 2,
                SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = "OCR元画像" };
            canvas.Controls.Add(side);
            side.SendToBack();
        };
        ActionBar.Controls.AddRange([sourceButton, sideButton]);
    }

    internal void DisconnectSource()
    {
        side?.Dispose();
        side = null;
        sourceButton?.Dispose();
        sideButton?.Dispose();
    }

    internal void QuickActions()
    {
        var actions = new List<(string, Action)>
        {
            ("誤字・脱字を修正（AI送信）", proofread.PerformClick),
            ("要約（AI送信）", () => _ = RunEditAsync("簡潔に要約してください")),
            ("英訳（AI送信）", () => _ = RunEditAsync("英語に翻訳してください")),
            ("Markdown化（AI送信）", () => _ = RunEditAsync(MarkdownInstruction)),
            ("指示を入力", () => instruction.Focus())
        };
        if (!string.IsNullOrEmpty(importedHtml))
            actions.Insert(0, ("取り込んだHTMLをMarkdown化（ローカル）", ConvertImportedHtmlToMarkdown));
        if (!string.IsNullOrEmpty(importedRtf))
            actions.Insert(0, ("取り込んだRTFをMarkdown化（ローカル）", ConvertImportedRtfToMarkdown));
        if (result.Text.Contains('\t'))
        {
            actions.Insert(0, ("TSVの行を並べ替え（ローカル）", PromptTsvRowSort));
            actions.Insert(0, ("TSVの行を抽出（ローカル）", PromptTsvRowExtraction));
            actions.Insert(0, ("TSVの列を抽出（ローカル）", PromptTsvColumnExtraction));
        }
        foreach (var preset in presets.Reverse())
            actions.Insert(0, ("★ " + preset.Label, () => _ = RunEditAsync(preset.Prompt, completion: preset.Completion)));
        QuickDialog.Choose(this, "変換レンズ", actions, prompt => _ = RunEditAsync(prompt));
    }

    private ContextMenuStrip MenuForActions()
    {
        popup?.Dispose();
        popup = new ContextMenuStrip { ShowImageMargin = false };
        return popup;
    }

    private void CopyMenu(Control anchor)
    {
        var menu = MenuForActions();
        menu.Items.Add("本文全体", null, (_, _) => CopyResult());
        menu.Items.Add("選択範囲", null, (_, _) => CopyResult(1)).Enabled = result.SelectionLength > 0 && difference is null;
        menu.Items.Add("コピーして戻る", null, (_, _) => Host?.CopyAndReturn());
        menu.Items.Add("取り込んだ原文", null, (_, _) => CopyResult(3));
        menu.Items.Add("書式なしの本文", null, (_, _) => CopyResult());
        menu.Items.Add("MarkdownをHTMLでコピー", null, (_, _) => CopyResult(4));
        menu.Show(anchor, 0, anchor.Height);
    }

    internal static void CopyMarkdown(string source)
    {
        var pipeline = new MarkdownPipelineBuilder().DisableHtml().UsePipeTables().Build();
        var fragment = Markdown.ToHtml(source, pipeline);
        const string prefix = "<html><body><!--StartFragment-->";
        const string suffix = "<!--EndFragment--></body></html>";
        static string Header(int start, int end, int first, int last) =>
            $"Version:1.0\r\nStartHTML:{start:D10}\r\nEndHTML:{end:D10}\r\nStartFragment:{first:D10}\r\nEndFragment:{last:D10}\r\n";
        var start = Header(0, 0, 0, 0).Length;
        var first = start + prefix.Length;
        var last = first + Encoding.UTF8.GetByteCount(fragment);
        var data = new DataObject();
        data.SetData(DataFormats.Html, Header(start, last + suffix.Length, first, last) + prefix + fragment + suffix);
        data.SetText(source, TextDataFormat.UnicodeText);
        Clipboard.SetDataObject(data, true);
    }

    private void SelectionTools(object? sender, MouseEventArgs e)
    {
        if (Processing || difference is not null || Host?.Options.HideSelectionTools == true ||
            e.Button != MouseButtons.Left || result.SelectionLength == 0)
            return;
        int start = result.SelectionStart, length = result.SelectionLength;
        var menu = MenuForActions();
        menu.LayoutStyle = ToolStripLayoutStyle.HorizontalStackWithOverflow;
        void Add(string label, Action action)
        {
            var button = new ToolStripButton(label);
            button.Click += (_, _) =>
            {
                menu.Close();
                if (!Processing && result.SelectionStart == start && result.SelectionLength == length)
                    action();
            };
            menu.Items.Add(button);
        }
        Add("AI指示", () => instruction.Focus());
        Add("AI校正", proofread.PerformClick);
        if (presets.Length > 0) Add("定型", RunPreset);
        Add("コピー", () => CopyResult(1));
        Add("変換…", () =>
        {
            var conversions = MenuForActions();
            ConversionMenu(new MenuEntries(conversions.Items));
            conversions.Show(result, e.X, e.Y);
        });
        menu.Show(result, e.X, e.Y + result.Font.Height);
    }

    private void ClearReview()
    {
        result.Overlay = null;
        review = null;
        reviewBase = "";
        changes.Clear();
        currentChange = -1;
        result.Invalidate();
    }

    private void MarkChanges(string before, string after)
    {
        ClearReview();
        if (before == after) return;
        reviewBase = before;
        (review, coarseReview) = TextDiff.Compare(before, after);
        int position = 0;
        for (int row = 0; row < review.Count;)
        {
            var first = row;
            int start = position;
            bool changed = review[row].Kind != DiffKind.Context;
            do
            {
                var line = review[row++];
                if (line.Kind != DiffKind.Removed)
                {
                    position = Math.Min(after.Length, position + line.Text.Length);
                    if (position < after.Length && after[position] == '\r') position++;
                    if (position < after.Length && after[position] == '\n') position++;
                }
            } while (changed && row < review.Count && review[row].Kind != DiffKind.Context);
            if (changed)
            {
                var signature = ChangeSignature(first, review);
                if (!acceptedSuggestionBlocks.Contains(signature))
                    changes.Add((start, position, first));
            }
        }
        if (changes.Count > 0) result.Overlay = PaintChanges;
        if (changes.Count > 0)
            status.Text = $"{changes.Count}か所変更  ·  F7 / Shift+F7 で移動  ·  右クリックで戻す";
        result.Invalidate();
    }

    private void PaintChanges(Graphics graphics)
    {
        if (changes.Count == 0 || result.TextLength == 0) return;
        var top = Math.Min(result.TextLength - 1, result.GetCharIndexFromPosition(Point.Empty));
        var bottom = result.GetCharIndexFromPosition(new Point(result.ClientSize.Width - 1, result.ClientSize.Height - 1));
        using var tint = new SolidBrush(Color.FromArgb(35, Color.CornflowerBlue));
        using var bar = new SolidBrush(Color.DodgerBlue);
        foreach (var block in changes)
        {
            if (block.End < top) continue;
            if (block.Start > bottom + 1 && bottom > top) break;
            var a = result.GetPositionFromCharIndex(Math.Clamp(block.Start, top, result.TextLength - 1));
            var b = result.GetPositionFromCharIndex(Math.Clamp(block.End - 1, top, result.TextLength - 1));
            var height = Math.Max(result.Font.Height, b.Y - a.Y + result.Font.Height);
            graphics.FillRectangle(tint, 0, a.Y, result.ClientSize.Width, height);
            graphics.FillRectangle(bar, 0, a.Y, 3, height);
        }
    }

    internal void GoToChange(bool reverse)
    {
        if (changes.Count == 0 || difference is not null) return;
        currentChange = (currentChange < 0 ? (reverse ? changes.Count - 1 : 0)
            : (currentChange + (reverse ? -1 : 1) + changes.Count) % changes.Count);
        result.Focus();
        var block = changes[currentChange];
        result.Select(block.Start, Math.Max(0, block.End - block.Start));
        result.ScrollToCaret();
        status.Text = suggestion is null
            ? $"変更 {currentChange + 1}/{changes.Count}  ·  Ctrl+R で戻す"
            : $"候補 {currentChange + 1}/{changes.Count}  ·  Ctrl+Shift+A 採用  ·  Ctrl+R 破棄";
    }

    private void ChangeMenu(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Right || review is null || Processing) return;
        int index = result.GetCharIndexFromPosition(e.Location);
        var hit = changes.FindIndex(c => c.Start <= index && index < Math.Max(c.End, c.Start + 1));
        if (hit < 0) return;
        var menu = MenuForActions();
        if (suggestion is not null)
            menu.Items.Add("この変更を採用", null, (_, _) => AcceptMarked(hit));
        menu.Items.Add("この変更だけ戻す", null, (_, _) => RestoreMarked(hit));
        menu.Items.Add("コピー", null, (_, _) => result.Copy());
        result.ContextMenuStrip = menu;
        menu.Closed += (_, _) => result.ContextMenuStrip = null;
    }

    private void RestoreMarked(int index)
    {
        if (review is null || index < 0 || index >= changes.Count || Processing) return;
        var before = reviewBase;
        RestoreHunk(review, result.Text, before, changes[index].Row, previewOnly: suggestion is not null);
        MarkChanges(before, result.Text);
    }

    private void AcceptMarked(int index)
    {
        if (suggestion is null || review is null || index < 0 || index >= changes.Count) return;
        var block = changes[index];
        acceptedSuggestionBlocks.Add(ChangeSignature(block.Row, review));
        changes.RemoveAt(index);
        currentChange = Math.Min(currentChange, changes.Count - 1);
        if (changes.Count == 0) result.Overlay = null;
        result.Invalidate();
        status.Text = changes.Count == 0 ? "すべての変更ブロックを確認しました  ·  Enterで候補全体を採用"
            : $"この変更を採用しました  ·  残り {changes.Count}か所";
    }

    private static string ChangeSignature(int row, IReadOnlyList<DiffLine> lines)
    {
        var value = ChangeSignatureValue(row, lines);
        var occurrence = 0;
        for (var previous = 0; previous < row;)
        {
            if (lines[previous].Kind == DiffKind.Context) { previous++; continue; }
            if (ChangeSignatureValue(previous, lines) == value) occurrence++;
            while (previous < row && lines[previous].Kind != DiffKind.Context) previous++;
        }
        return occurrence + "\0" + value;
    }

    private static string ChangeSignatureValue(int row, IReadOnlyList<DiffLine> lines)
    {
        var value = new StringBuilder();
        while (row < lines.Count && lines[row].Kind != DiffKind.Context)
        {
            value.Append((int)lines[row].Kind).Append(':').Append(lines[row].Text).Append('\n');
            row++;
        }
        return value.ToString();
    }
}
