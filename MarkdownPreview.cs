using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

internal sealed class MarkdownPreview : Form
{
    private static readonly MarkdownPipeline Pipeline =
        new MarkdownPipelineBuilder().DisableHtml().UsePipeTables().Build();

    public MarkdownPreview(string markdown, bool dark)
    {
        Text = "Markdown プレビュー";
        ClientSize = new Size(760, 510);
        MinimumSize = new Size(420, 240);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;

        var preview = new RichTextBox
        {
            Dock = DockStyle.Fill,
            DetectUrls = false,
            AccessibleName = "Markdownの整形表示"
        };
        var close = new Button { Text = "閉じる", Dock = DockStyle.Bottom, DialogResult = DialogResult.Cancel };
        Controls.Add(preview);
        Controls.Add(close);
        CancelButton = close;
        WindowAppearance.ApplyPalette(this, dark);
        Shown += (_, _) => WindowAppearance.ApplyTitleBar(this, dark);

        using var renderer = new PreviewRenderer(preview);
        foreach (var block in Markdown.Parse(markdown, Pipeline))
            renderer.RenderBlock(block);
        preview.ReadOnly = true;
        preview.Select(0, 0);
        preview.ScrollToCaret();
    }

    private sealed class PreviewRenderer(RichTextBox view) : IDisposable
    {
        private readonly Dictionary<(FontStyle Style, float Size, bool Code), Font> fonts = new();

        public void RenderBlock(Block block, int depth = 0)
        {
            switch (block)
            {
                case HeadingBlock heading:
                    RenderInline(heading.Inline, FontStyle.Bold, 8 - heading.Level);
                    Append("\n\n");
                    break;
                case ParagraphBlock paragraph:
                    RenderInline(paragraph.Inline);
                    Append("\n\n");
                    break;
                case CodeBlock code:
                    Append(code.Lines.ToString(), code: true);
                    Append("\n\n");
                    break;
                case ListBlock list:
                    var number = int.TryParse(list.OrderedStart, out var start) ? start : 1;
                    foreach (var item in list.OfType<ListItemBlock>())
                    {
                        Append(new string(' ', depth * 2));
                        Append(list.IsOrdered ? $"{number++}. " : "• ");
                        foreach (var child in item)
                        {
                            if (child is ParagraphBlock text)
                            {
                                RenderInline(text.Inline);
                                Append("\n");
                            }
                            else
                                RenderBlock(child, depth + 1);
                        }
                    }
                    Append("\n");
                    break;
                case QuoteBlock quote:
                    foreach (var child in quote)
                    {
                        Append("│ ");
                        RenderBlock(child, depth);
                    }
                    break;
                case Table table:
                    foreach (var row in table.OfType<TableRow>())
                    {
                        var first = true;
                        foreach (var cell in row.OfType<TableCell>())
                        {
                            if (!first)
                                Append("  │  ");
                            first = false;
                            foreach (var paragraph in cell.OfType<ParagraphBlock>())
                                RenderInline(paragraph.Inline, row.IsHeader ? FontStyle.Bold : FontStyle.Regular);
                        }
                        Append("\n");
                    }
                    Append("\n");
                    break;
                case ThematicBreakBlock:
                    Append("────────────\n\n");
                    break;
            }
        }

        private void RenderInline(ContainerInline? container, FontStyle style = FontStyle.Regular, float extraSize = 0)
        {
            for (var inline = container?.FirstChild; inline is not null; inline = inline.NextSibling)
            {
                switch (inline)
                {
                    case LiteralInline literal:
                        Append(literal.Content.ToString(), style, extraSize);
                        break;
                    case HtmlEntityInline entity:
                        Append(entity.Transcoded.ToString(), style, extraSize);
                        break;
                    case CodeInline code:
                        Append(code.Content, style, extraSize, code: true);
                        break;
                    case LineBreakInline lineBreak:
                        Append(lineBreak.IsHard ? "\n" : " ", style, extraSize);
                        break;
                    case EmphasisInline emphasis:
                        var emphasisStyle = emphasis.DelimiterCount == 2 ? FontStyle.Bold : FontStyle.Italic;
                        RenderInline(emphasis, style | emphasisStyle, extraSize);
                        break;
                    case LinkInline link:
                        if (link.IsImage)
                            Append("[画像] ", style, extraSize);
                        RenderInline(link, style | (link.IsImage ? FontStyle.Regular : FontStyle.Underline), extraSize);
                        break;
                    case ContainerInline nested:
                        RenderInline(nested, style, extraSize);
                        break;
                }
            }
        }

        private void Append(string value, FontStyle style = FontStyle.Regular, float extraSize = 0, bool code = false)
        {
            if (value.Length == 0)
                return;

            var key = (style, view.Font.Size + extraSize, code);
            if (!fonts.TryGetValue(key, out var font))
            {
                font = new Font(code ? FontFamily.GenericMonospace : view.Font.FontFamily, key.Item2, style);
                fonts.Add(key, font);
            }

            view.Select(view.TextLength, 0);
            view.SelectionFont = font;
            view.SelectedText = value;
        }

        public void Dispose()
        {
            foreach (var font in fonts.Values)
                font.Dispose();
        }
    }
}
