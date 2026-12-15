using System.Globalization;
using DiffPlex;

internal static class InlineDiff
{
    internal readonly record struct Span(int Row, int Offset, int Length);

    // DiffPlex indices refer to chunks. Keep UTF-16 offsets for RichTextBox.
    private sealed class Graphemes : IChunker
    {
        public IReadOnlyList<string> Chunk(string text)
        {
            var starts = StringInfo.ParseCombiningCharacters(text);
            var pieces = new string[starts.Length];
            for (int i = 0; i < pieces.Length; i++)
                pieces[i] = text[starts[i]..(i + 1 < starts.Length ? starts[i + 1] : text.Length)];
            return pieces;
        }
    }

    internal static List<Span> Compare(List<DiffLine> lines)
    {
        var spans = new List<Span>();
        var differ = new Differ();
        var chunker = new Graphemes();
        int budget = 300_000;
        for (int row = 0; row < lines.Count;)
        {
            if (lines[row].Kind != DiffKind.Removed) { row++; continue; }
            int first = row;
            while (row < lines.Count && lines[row].Kind == DiffKind.Removed) row++;
            int added = row;
            while (row < lines.Count && lines[row].Kind == DiffKind.Added) row++;
            // Unequal blocks have no reliable one-to-one alignment.
            if (added - first != row - added) continue;
            for (int i = 0; i < row - added; i++)
            {
                string left = lines[first + i].Text, right = lines[added + i].Text;
                if (left.Length is 0 or > 1024 || right.Length is 0 or > 1024) continue;
                int cost = left.Length * right.Length;
                if (cost > budget) continue;
                budget -= cost;
                var diff = differ.CreateDiffs(left, right, false, false, chunker);
                var oldOffsets = Offsets(diff.PiecesOld);
                var newOffsets = Offsets(diff.PiecesNew);
                foreach (var block in diff.DiffBlocks)
                {
                    if (spans.Count >= 256) return spans;
                    if (block.DeleteCountA > 0)
                        spans.Add(Range(first + i, oldOffsets, block.DeleteStartA, block.DeleteCountA));
                    if (block.InsertCountB > 0)
                        spans.Add(Range(added + i, newOffsets, block.InsertStartB, block.InsertCountB));
                }
            }
        }
        return spans;
    }

    private static Span Range(int row, int[] offsets, int start, int count) =>
        new(row, offsets[start], offsets[start + count] - offsets[start]);

    private static int[] Offsets(IReadOnlyList<string> pieces)
    {
        var offsets = new int[pieces.Count + 1];
        for (int i = 0; i < pieces.Count; i++)
            offsets[i + 1] = offsets[i] + pieces[i].Length;
        return offsets;
    }
}
