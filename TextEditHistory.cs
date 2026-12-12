internal readonly record struct TextEditState(string Text, bool HasResult);

internal sealed class TextEditHistory
{
    private const int MaxStates = 65;
    private const long MaxCharacters = 2_000_000;

    private readonly List<TextEditState> states;
    private int position;
    private long characters;

    public TextEditHistory() : this(new TextEditState("", false)) { }

    public TextEditHistory(TextEditState initial)
    {
        states = [initial];
        characters = initial.Text.Length;
    }

    public TextEditState Current => states[position];
    public bool CanUndo => position > 0;
    public bool CanRedo => position + 1 < states.Count;

    public void Record(TextEditState state)
    {
        if (state == Current)
            return;

        for (var i = states.Count - 1; i > position; i--)
        {
            characters -= states[i].Text.Length;
            states.RemoveAt(i);
        }

        states.Add(state);
        characters += state.Text.Length;
        position++;

        // Keep at least the previous state, even for a very large edit.
        while (states.Count > 2 && (states.Count > MaxStates || characters > MaxCharacters))
        {
            characters -= states[0].Text.Length;
            states.RemoveAt(0);
            position--;
        }
    }

    public void Undo()
    {
        if (CanUndo)
            position--;
    }

    public void Redo()
    {
        if (CanRedo)
            position++;
    }
}
