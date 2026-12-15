internal enum DiffKind { Context, Removed, Added }

internal readonly record struct DiffLine(DiffKind Kind, string Text);

internal static class TextDiff
{
    // Bound the LCS matrix to about 4 MB for large clipboard contents.
    private const long MaxCells = 1_000_000;

    public static (List<DiffLine> Lines, bool IsCoarse) Compare(string original, string edited)
    {
        var before = SplitLines(original);
        var after = SplitLines(edited);
        var commonLimit = Math.Min(before.Length, after.Length);
        var prefix = 0;
        while (prefix < commonLimit && before[prefix] == after[prefix])
            prefix++;

        var suffix = 0;
        while (prefix + suffix < commonLimit && before[before.Length - suffix - 1] == after[after.Length - suffix - 1])
            suffix++;

        var lines = new List<DiffLine>();
        AddLines(lines, before, 0, prefix, DiffKind.Context);
        var originalCount = before.Length - prefix - suffix;
        var editedCount = after.Length - prefix - suffix;
        var coarse = originalCount > 0 && editedCount > 0 &&
            (originalCount + 1L) * (editedCount + 1L) > MaxCells;

        if (coarse || originalCount == 0 || editedCount == 0)
        {
            AddLines(lines, before, prefix, originalCount, DiffKind.Removed);
            AddLines(lines, after, prefix, editedCount, DiffKind.Added);
        }
        else
        {
            AddChanges(lines, before.AsSpan(prefix, originalCount), after.AsSpan(prefix, editedCount));
        }

        AddLines(lines, before, before.Length - suffix, suffix, DiffKind.Context);
        return (lines, coarse);
    }

    private static string[] SplitLines(string text) =>
        text.Length == 0 ? [] : text.ReplaceLineEndings("\n").Split('\n');

    private static void AddLines(List<DiffLine> output, string[] lines, int start, int count, DiffKind kind)
    {
        for (var index = start; index < start + count; index++)
            output.Add(new DiffLine(kind, lines[index]));
    }

    private static void AddChanges(List<DiffLine> output, ReadOnlySpan<string> before, ReadOnlySpan<string> after)
    {
        var matches = new int[before.Length + 1, after.Length + 1];
        for (var i = before.Length - 1; i >= 0; i--)
            for (var j = after.Length - 1; j >= 0; j--)
                matches[i, j] = before[i] == after[j]
                    ? 1 + matches[i + 1, j + 1]
                    : Math.Max(matches[i + 1, j], matches[i, j + 1]);

        var original = 0;
        var edited = 0;
        while (original < before.Length || edited < after.Length)
        {
            if (original < before.Length && edited < after.Length && before[original] == after[edited])
            {
                output.Add(new DiffLine(DiffKind.Context, before[original++]));
                edited++;
            }
            else if (original < before.Length &&
                     (edited == after.Length || matches[original + 1, edited] >= matches[original, edited + 1]))
                output.Add(new DiffLine(DiffKind.Removed, before[original++]));
            else
                output.Add(new DiffLine(DiffKind.Added, after[edited++]));
        }
    }
}
