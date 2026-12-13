internal static class V4aPatch
{
    public static string Apply(string original, string diff)
    {
        var newline = original.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var normalized = Normalize(original);
        var trailingNewline = normalized.EndsWith('\n');
        var lines = normalized.Length == 0
            ? new List<string>()
            : normalized.TrimEndOne(trailingNewline).Split('\n').ToList();
        var patch = Normalize(diff).Split('\n');
        var end = patch.Length - (patch[^1] == "" ? 1 : 0);
        var index = 0;
        var cursor = 0;
        var changed = false;

        while (index < end)
        {
            var header = patch[index++];
            if (header != "@@" && !header.StartsWith("@@ ", StringComparison.Ordinal))
                throw new FormatException("Expected a V4A hunk starting with @@.");

            var hasAnchor = header.Length > 2;
            if (hasAnchor)
                cursor = Find(lines, [header[3..]], cursor, false) + 1;

            var before = new List<string>();
            var after = new List<string>();
            var hasEdit = false;
            while (index < end && !patch[index].StartsWith("@@", StringComparison.Ordinal)
                   && patch[index] != "*** End of File")
            {
                var line = patch[index++];
                if (line.Length == 0 || line[0] is not (' ' or '-' or '+'))
                    throw new FormatException("Each hunk line must start with space, - or +.");
                if (line[0] != '+')
                    before.Add(line[1..]);
                if (line[0] != '-')
                    after.Add(line[1..]);
                hasEdit |= line[0] != ' ';
            }

            var atEnd = index < end && patch[index] == "*** End of File";
            if (atEnd)
                index++;
            if (!hasEdit)
                throw new FormatException("A V4A hunk contains no edits.");

            int start;
            if (before.Count == 0 && (lines.Count == 0 || atEnd))
                start = lines.Count;
            else if (before.Count == 0 && hasAnchor)
                start = cursor;
            else
                start = Find(lines, before, cursor, atEnd);
            lines.RemoveRange(start, before.Count);
            lines.InsertRange(start, after);
            cursor = start + after.Count;
            changed = true;
        }

        if (!changed)
            throw new FormatException("The V4A diff is empty.");
        if (lines.Count == 0)
            return "";
        return string.Join(newline, lines) + (trailingNewline ? newline : "");
    }

    private static int Find(List<string> lines, List<string> context, int start, bool atEnd)
    {
        if (context.Count == 0)
            throw new FormatException("Include an unchanged context line for insertions.");
        var last = lines.Count - context.Count;
        var match = -1;
        for (var offset = atEnd ? Math.Max(start, last) : start; offset <= last; offset++)
        {
            var length = 0;
            while (length < context.Count && lines[offset + length] == context[length])
                length++;
            if (length != context.Count)
                continue;
            if (match >= 0)
                throw new FormatException("Ambiguous V4A context. Include more surrounding lines.");
            match = offset;
        }
        if (match < 0)
            throw new FormatException("V4A context did not match. Use exact original lines.");
        return match;
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    private static string TrimEndOne(this string text, bool trailingNewline)
        => trailingNewline ? text[..^1] : text;
}
