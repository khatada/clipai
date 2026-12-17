using System.Text.RegularExpressions;

internal static partial class CriticalChangeGuard
{
    private static readonly (string Label, Regex Pattern)[] Rules =
    [
        ("URL", new Regex(@"https?://[^\s<>\""']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)),
        ("メールアドレス", new Regex(@"\b[\w.+-]+@[\w.-]+\.[A-Za-z]{2,}\b", RegexOptions.CultureInvariant)),
        ("日付", new Regex(@"(?<!\d)(?:\d{4}[-/.年]\d{1,2}(?:[-/.月]\d{1,2}日?)?|\d{1,2}[-/.月]\d{1,2}日?)(?!\d)", RegexOptions.CultureInvariant)),
        ("数字", new Regex(@"(?<![\p{L}\p{N}_])[-+]?\d[\d,.:%]*(?![\p{L}\p{N}_])", RegexOptions.CultureInvariant)),
        ("固有名詞候補", new Regex(@"\b[A-Z][A-Za-z0-9_-]{2,}\b", RegexOptions.CultureInvariant))
    ];

    internal static string Describe(string before, string after)
    {
        var changed = new List<string>();
        foreach (var (label, pattern) in Rules)
        {
            var left = Counts(pattern, before);
            var right = Counts(pattern, after);
            if (left.Count != right.Count || left.Any(pair => !right.TryGetValue(pair.Key, out var count) || count != pair.Value))
                changed.Add(label);
        }
        return changed.Count == 0 ? "" : string.Join("・", changed) + "が変更されています";
    }

    private static Dictionary<string, int> Counts(Regex pattern, string value)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (Match match in pattern.Matches(value))
            result[match.Value] = result.GetValueOrDefault(match.Value) + 1;
        return result;
    }
}
