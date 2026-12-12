static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new Exception($"Expected [{expected}], got [{actual}]");
}

static void Reject(Action operation)
{
    try { operation(); }
    catch (ArgumentException) { return; }
    throw new Exception("An invalid selection was accepted.");
}

var checks = new Dictionary<string, Action>
{
    ["whole text without selection"] = () =>
    {
        var edit = TextEditScope.Capture("原文", 1, "".Length, "");
        Equal(false, edit.IsSelection);
        Equal("原文", edit.Input);
        Equal("結果", edit.ComposeResult("結果"));
    },
    ["selection sends only the selected text and preserves both sides"] = () =>
    {
        var edit = TextEditScope.Capture("非送信🔒 [誤字] 非送信\r\n", "非送信🔒 [".Length, "誤字".Length, "誤字");
        Equal(true, edit.IsSelection);
        Equal("誤字", edit.Input);
        var edited = V4aPatch.Apply(edit.Input, "@@\n-誤字\n+訂正\n");
        Equal("非送信🔒 [訂正] 非送信\r\n", edit.ComposeResult(edited));
    },
    ["duplicate words edit only the selected occurrence"] = () =>
    {
        var edit = TextEditScope.Capture("same; same; same", 6, "same".Length, "same");
        Equal("same; changed; same", edit.ComposeResult("changed"));
    },
    ["multi-line selection preserves CRLF outside the selection"] = () =>
    {
        var edit = TextEditScope.Capture("前\r\n甲\r\n乙\r\n後\r\n", "前\r\n".Length, "甲\r\n乙".Length, "甲\r\n乙");
        var edited = V4aPatch.Apply(edit.Input, "@@\n 甲\n-乙\n+丙\n");
        Equal("前\r\n甲\r\n丙\r\n後\r\n", edit.ComposeResult(edited));
    },
    ["replaces selections at either document boundary and supports deletion"] = () =>
    {
        Equal("bc", TextEditScope.Capture("abc", 0, "a".Length, "a").ComposeResult(""));
        Equal("ab!", TextEditScope.Capture("abc", 2, "c".Length, "c").ComposeResult("!"));
        Equal("", TextEditScope.Capture("abc", 0, "abc".Length, "abc").ComposeResult(""));
    },
    ["rejects mismatched or out-of-range selected text without falling back to full text"] = () =>
    {
        Reject(() => TextEditScope.Capture("abc", 0, 1, ""));
        Reject(() => TextEditScope.Capture("abc", 0, "b".Length, "b"));
        Reject(() => TextEditScope.Capture("abc", 3, "b".Length, "b"));
        Reject(() => TextEditScope.Capture("abc", -1, "b".Length, "b"));
    },
    ["rejects breaking a UTF-16 character or CRLF pair"] = () =>
    {
        Reject(() => TextEditScope.Capture("a🙂b", 1, "\uD83D".Length, "\uD83D"));
        Reject(() => TextEditScope.Capture("a🙂b", 2, "\uDE42".Length, "\uDE42"));
        Reject(() => TextEditScope.Capture("a\r\nb", 1, "\r".Length, "\r"));
        Reject(() => TextEditScope.Capture("a\r\nb", 2, "\n".Length, "\n"));
    },
};

checks["shows separate additions and removals with unchanged lines between them"] = () =>
{
    var (lines, coarse) = TextDiff.Compare("先頭\r\n古い\r\n中間\r\n末尾", "先頭\n新しい\n中間\n手直し\n末尾");
    Equal(false, coarse);
    Equal("Context:先頭|Removed:古い|Added:新しい|Context:中間|Added:手直し|Context:末尾",
        string.Join("|", lines.Select(line => $"{line.Kind}:{line.Text}")));
};
checks["handles empty and unchanged text"] = () =>
{
    Equal(0, TextDiff.Compare("", "").Lines.Count);
    Equal(DiffKind.Removed, TextDiff.Compare("削除", "").Lines.Single().Kind);
    Equal(DiffKind.Added, TextDiff.Compare("", "追加").Lines.Single().Kind);
    Equal(true, TextDiff.Compare("原文\r\n", "原文\n").Lines.All(line => line.Kind == DiffKind.Context));
};
checks["bounds large changes while preserving matching boundaries"] = () =>
{
    var before = "開始\n" + string.Join("\n", Enumerable.Repeat("旧", 1000)) + "\n終了";
    var after = "開始\n" + string.Join("\n", Enumerable.Repeat("新", 1000)) + "\n終了";
    var (lines, coarse) = TextDiff.Compare(before, after);
    Equal(true, coarse);
    Equal(1000, lines.Count(line => line.Kind == DiffKind.Removed));
    Equal(1000, lines.Count(line => line.Kind == DiffKind.Added));
    Equal(new DiffLine(DiffKind.Context, "開始"), lines[0]);
    Equal(new DiffLine(DiffKind.Context, "終了"), lines[^1]);
};

foreach (var (name, check) in checks)
{
    check();
    Console.WriteLine($"PASS: {name}");
}
Console.WriteLine($"{checks.Count} checks passed.");
