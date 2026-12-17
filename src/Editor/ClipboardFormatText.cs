using System.Net;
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
        var fragment = value;
        var marker = value.IndexOf("<!--StartFragment-->", StringComparison.OrdinalIgnoreCase);
        if (marker >= 0)
        {
            marker += "<!--StartFragment-->".Length;
            var end = value.IndexOf("<!--EndFragment-->", marker, StringComparison.OrdinalIgnoreCase);
            fragment = end > marker ? value[marker..end] : value[marker..];
        }
        fragment = Regex.Replace(fragment, @"<(br|/p|/div|/li|/tr|/h[1-6])\b[^>]*>", Environment.NewLine,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        fragment = Regex.Replace(fragment, @"<li\b[^>]*>", "• ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        fragment = Regex.Replace(fragment, @"<[^>]+>", "", RegexOptions.CultureInvariant);
        return WebUtility.HtmlDecode(fragment).ReplaceLineEndings(Environment.NewLine).Trim();
    }
}
