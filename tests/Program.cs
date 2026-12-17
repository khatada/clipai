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

checks["inserts after an exact unique V4A anchor"] = () =>
{
    var original = "見出し\r\n本文\r\n結論\r\n";
    var diff = "@@ 見出し\n+概要\n@@ 本文\n+補足\n";
    Equal("見出し\r\n概要\r\n本文\r\n補足\r\n結論\r\n", V4aPatch.Apply(original, diff));
    Equal("見出し\r\n本文\r\n結論\r\n追記\r\n",
        V4aPatch.Apply(original, "@@ 見出し\n+追記\n*** End of File\n"));
};

checks["rejects insertions without a safe V4A location"] = () =>
{
    foreach (var (original, patch) in new[]
    {
        ("見出し\n本文\n見出し", "@@ 見出し\n+概要\n"),
        ("見出し\n本文", "@@ 不明\n+概要\n"),
        ("見出し\n本文", "@@\n+概要\n")
    })
    {
        try { V4aPatch.Apply(original, patch); }
        catch (FormatException) { continue; }
        throw new Exception("An insertion without a safe location was accepted.");
    }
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

checks["manual edits and a multi-patch AI result undo and redo as separate steps"] = () =>
{
    var history = new TextEditHistory();
    history.Record(new TextEditState("手入力", true));
    var edited = V4aPatch.Apply("誤字", "@@\n-誤字\n+訂正\n");
    edited = V4aPatch.Apply(edited, "@@\n-訂正\n+訂正済み\n");
    history.Record(new TextEditState(edited, true));
    history.Record(new TextEditState("手直し", true));
    history.Undo();
    Equal("訂正済み", history.Current.Text);
    history.Undo();
    Equal("手入力", history.Current.Text);
    history.Undo();
    Equal(new TextEditState("", false), history.Current);
    Equal(false, history.CanUndo);
    history.Redo();
    history.Redo();
    Equal("訂正済み", history.Current.Text);
    history.Redo();
    Equal("手直し", history.Current.Text);
    Equal(false, history.CanRedo);
};
checks["new changes discard redo without affecting another tab"] = () =>
{
    var first = new TextEditHistory();
    var second = new TextEditHistory();
    first.Record(new TextEditState("A", true));
    first.Record(new TextEditState("B", true));
    second.Record(new TextEditState("別タブ", true));
    first.Undo();
    first.Record(first.Current);
    Equal(true, first.CanRedo);
    first.Record(new TextEditState("", true));
    Equal(false, first.CanRedo);
    Equal(new TextEditState("", true), first.Current);
    Equal("別タブ", second.Current.Text);
};
checks["history retains the most recent edit when its size limit is exceeded"] = () =>
{
    var history = new TextEditHistory();
    var large = new string('x', 2_000_000);
    history.Record(new TextEditState(large, true));
    history.Record(new TextEditState("second", true));
    history.Record(new TextEditState("third", true));
    history.Undo();
    Equal("second", history.Current.Text);
    Equal(false, history.CanUndo);
    history.Redo();
    Equal("third", history.Current.Text);
};

checks["warns when AI changes critical numbers dates URLs and names"] = () =>
{
    var before = "ClipAI は 2026-12-17 に https://example.com で 12.5% を確認";
    var after = "ClipAI は 2026-12-18 に https://example.net で 15% を確認";
    var warning = CriticalChangeGuard.Describe(before, after);
    Equal(true, warning.Contains("URL", StringComparison.Ordinal));
    Equal(true, warning.Contains("日付", StringComparison.Ordinal));
    Equal(true, warning.Contains("数字", StringComparison.Ordinal));
    Equal(true, warning.Contains("固有名詞候補", StringComparison.Ordinal) == false);
    Equal("", CriticalChangeGuard.Describe(before, before));
};

foreach (var (name, check) in checks)
{
    check();
    Console.WriteLine($"PASS: {name}");
}
Console.WriteLine($"{checks.Count} checks passed.");
