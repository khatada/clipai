using System.Net;
using System.Text;
using System.Text.RegularExpressions;

internal static class ClipboardFormatText
{
    internal static string FromRtf(string value)
    {
        try
        {
            using var box = new RichTextBox();
            box.Rtf = value;
            return box.Text;
        }
        catch (ArgumentException) { return value; }
    }

    internal static string FromHtml(string value)
    {
        var fragment = HtmlFragment(value);
        fragment = Regex.Replace(fragment, @"<(br|/p|/div|/li|/tr|/h[1-6])\b[^>]*>", Environment.NewLine,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        fragment = Regex.Replace(fragment, @"<li\b[^>]*>", "• ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        fragment = Regex.Replace(fragment, @"<[^>]+>", "", RegexOptions.CultureInvariant);
        return WebUtility.HtmlDecode(fragment).ReplaceLineEndings(Environment.NewLine).Trim();
    }

    internal static string HtmlToMarkdown(string value)
    {
        var html = Regex.Replace(HtmlFragment(value), @"<(script|style)\b[^>]*>[\s\S]*?</\1\s*>", "",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var output = new StringBuilder();
        var lists = new Stack<(bool Ordered, int Index)>();
        var links = new Stack<string>();
        static bool IsTag(string token, string name, bool closing = false) =>
            Regex.IsMatch(token, $@"^<\s*{(closing ? "/" : "")}{name}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        void NewLine()
        {
            while (output.Length > 0 && output[^1] == ' ') output.Length--;
            if (output.Length > 0 && output[^1] != '\n') output.Append('\n');
        }
        foreach (Match match in Regex.Matches(html, @"<[^>]*>|[^<]+", RegexOptions.CultureInvariant))
        {
            var token = match.Value;
            if (token[0] != '<')
            {
                var text = Regex.Replace(WebUtility.HtmlDecode(token).Replace('\u00a0', ' '), @"\s+", " ", RegexOptions.CultureInvariant);
                if (text.Length > 0 && !(text == " " && (output.Length == 0 || output[^1] is '\n' or ' '))) output.Append(text);
                continue;
            }
            if (IsTag(token, "br")) { NewLine(); continue; }
            if (IsTag(token, "ul")) { lists.Push((false, 0)); NewLine(); continue; }
            if (IsTag(token, "ol")) { lists.Push((true, 0)); NewLine(); continue; }
            if (IsTag(token, "ul", true) || IsTag(token, "ol", true)) { if (lists.Count > 0) lists.Pop(); NewLine(); continue; }
            if (IsTag(token, "li"))
            {
                NewLine();
                if (lists.Count == 0) lists.Push((false, 0));
                var list = lists.Pop(); list.Index++; lists.Push(list);
                output.Append(new string(' ', Math.Max(0, lists.Count - 1) * 2));
                output.Append(list.Ordered ? $"{list.Index}. " : "- ");
                continue;
            }
            if (IsTag(token, "li", true)) { NewLine(); continue; }
            if (IsTag(token, "strong") || IsTag(token, "b")) { output.Append("**"); continue; }
            if (IsTag(token, "strong", true) || IsTag(token, "b", true)) { output.Append("**"); continue; }
            if (IsTag(token, "em") || IsTag(token, "i")) { output.Append('*'); continue; }
            if (IsTag(token, "em", true) || IsTag(token, "i", true)) { output.Append('*'); continue; }
            if (IsTag(token, "a"))
            {
                var href = Regex.Match(token, @"\bhref\s*=\s*(?:""(?<v>[^""]*)""|'(?<v>[^']*)'|(?<v>[^\s>]+))",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Groups["v"].Value;
                links.Push(WebUtility.HtmlDecode(href)); output.Append('['); continue;
            }
            if (IsTag(token, "a", true))
            {
                var href = links.Count > 0 ? links.Pop() : "";
                output.Append("](").Append(href.Replace("\\", "\\\\").Replace(")", "\\)")).Append(')');
                continue;
            }
            var heading = Regex.Match(token, @"^<\s*(/?)h([1-6])\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (heading.Success)
            {
                NewLine();
                if (heading.Groups[1].Length == 0) output.Append(new string('#', int.Parse(heading.Groups[2].Value))).Append(' ');
                continue;
            }
            if (Regex.IsMatch(token, @"^<\s*/?\s*(p|div|blockquote)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) NewLine();
        }
        var result = output.ToString().ReplaceLineEndings("\n");
        result = Regex.Replace(result, @"[ \t]+\n", "\n", RegexOptions.CultureInvariant);
        result = Regex.Replace(result, @"\n{3,}", "\n\n", RegexOptions.CultureInvariant);
        return result.Trim().ReplaceLineEndings(Environment.NewLine);
    }

    internal static string MarkdownLossWarning(string value)
    {
        var fragment = HtmlFragment(value);
        var losses = new List<string>();
        void Detect(string label, string tags)
        {
            if (Regex.IsMatch(fragment, $@"<\s*(?:{tags})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                losses.Add(label);
        }
        Detect("画像・埋め込み", "img|picture|svg|object|embed|iframe|video|audio");
        Detect("表", "table|thead|tbody|tfoot|tr|th|td");
        Detect("コード書式", "pre|code|kbd|samp");
        Detect("引用・上付き等", "blockquote|del|s|strike|sub|sup");
        if (Regex.IsMatch(fragment, @"\sstyle\s*=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            losses.Add("色・サイズ等の装飾");
        return losses.Count == 0 ? "" : "Markdown変換で保持されない可能性: " + string.Join("、", losses.Distinct());
    }

    internal static bool TryRtfToMarkdown(string value, out string markdown)
    {
        markdown = "";
        try
        {
            using var box = new RichTextBox();
            box.Rtf = value;
            var output = new StringBuilder();
            FontStyle active = FontStyle.Regular;
            bool lineStart = true;

            static void CloseStyle(StringBuilder text, FontStyle style)
            {
                if (style.HasFlag(FontStyle.Italic)) text.Append('*');
                if (style.HasFlag(FontStyle.Bold)) text.Append("**");
            }
            static void OpenStyle(StringBuilder text, FontStyle style)
            {
                if (style.HasFlag(FontStyle.Bold)) text.Append("**");
                if (style.HasFlag(FontStyle.Italic)) text.Append('*');
            }
            static string Escape(char c) => c switch
            {
                '\\' or '*' or '_' or '[' or ']' or '`' => "\\" + c,
                _ => c.ToString()
            };

            for (int index = 0; index < box.TextLength; index++)
            {
                char current = box.Text[index];
                if (current is '\r' or '\n')
                {
                    CloseStyle(output, active);
                    active = FontStyle.Regular;
                    if (current == '\r' && index + 1 < box.TextLength && box.Text[index + 1] == '\n') index++;
                    output.AppendLine();
                    lineStart = true;
                    continue;
                }

                box.Select(index, 1);
                if (lineStart)
                {
                    if (box.SelectionBullet) output.Append("- ");
                    lineStart = false;
                }
                var style = box.SelectionFont?.Style & (FontStyle.Bold | FontStyle.Italic) ?? FontStyle.Regular;
                if (style != active)
                {
                    CloseStyle(output, active);
                    OpenStyle(output, style);
                    active = style;
                }
                output.Append(Escape(current));
            }
            CloseStyle(output, active);
            markdown = output.ToString().TrimEnd().ReplaceLineEndings(Environment.NewLine);
            return true;
        }
        catch (ArgumentException) { return false; }
    }

    internal static string RtfMarkdownLossWarning(string value)
    {
        var losses = new List<string>();
        void Detect(string label, string pattern)
        {
            if (Regex.IsMatch(value, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) losses.Add(label);
        }
        Detect("画像・埋め込み", @"\\(?:pict|object)\b");
        Detect("表", @"\\(?:trowd|cellx|cell)\b");
        Detect("リンク先", @"(?:HYPERLINK|\\field\b)");
        Detect("下線・色・サイズ等", @"\\(?:ul|cf\d+|highlight\d+|fs\d+)\b");
        return losses.Count == 0 ? "" : "Markdown変換で保持されない可能性: " + string.Join("、", losses.Distinct());
    }

    private static string HtmlFragment(string value)
    {
        var fragment = value;
        var marker = value.IndexOf("<!--StartFragment-->", StringComparison.OrdinalIgnoreCase);
        if (marker >= 0)
        {
            marker += "<!--StartFragment-->".Length;
            var end = value.IndexOf("<!--EndFragment-->", marker, StringComparison.OrdinalIgnoreCase);
            fragment = end > marker ? value[marker..end] : value[marker..];
        }
        return fragment;
    }
}
