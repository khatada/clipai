/// <summary>Captures the API input and the text that must stay local, before an async edit.</summary>
internal sealed class TextEditScope
{
    private readonly string prefix;
    private readonly string suffix;

    public string Input { get; }
    public bool IsSelection { get; }

    private TextEditScope(string input, string prefix, string suffix, bool isSelection)
    {
        Input = input;
        this.prefix = prefix;
        this.suffix = suffix;
        IsSelection = isSelection;
    }

    public static TextEditScope Capture(string original, int selectionStart, int selectionLength, string selectedText)
    {
        if (selectionLength == 0 && selectedText.Length == 0)
            return new(original, "", "", false);

        if (selectionLength <= 0 || selectionLength != selectedText.Length ||
            selectionStart < 0 || selectionStart > original.Length - selectionLength ||
            !original.AsSpan(selectionStart, selectedText.Length).SequenceEqual(selectedText.AsSpan()))
            throw new ArgumentException("選択範囲を読み取れませんでした。原文を選び直してください。");

        var end = selectionStart + selectionLength;
        if (SplitsSurrogatePair(original, selectionStart) || SplitsSurrogatePair(original, end) ||
            SplitsCrLf(original, selectionStart) || SplitsCrLf(original, end))
            throw new ArgumentException("文字または改行の途中が選択されています。選び直してください。");

        return new(selectedText, original[..selectionStart], original[end..], true);
    }

    public string ComposeResult(string edited) => string.Concat(prefix, edited, suffix);

    private static bool SplitsSurrogatePair(string text, int index) =>
        index > 0 && index < text.Length && char.IsHighSurrogate(text[index - 1]) && char.IsLowSurrogate(text[index]);

    private static bool SplitsCrLf(string text, int index) =>
        index > 0 && index < text.Length && text[index - 1] == '\r' && text[index] == '\n';
}
