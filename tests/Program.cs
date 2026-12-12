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

foreach (var (name, check) in checks)
{
    check();
    Console.WriteLine($"PASS: {name}");
}
Console.WriteLine($"{checks.Count} checks passed.");
