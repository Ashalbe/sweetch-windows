namespace Sweetch.App.Speech;

/// <summary>One recognition segment replaces only its slot inside the user's editable draft.</summary>
internal sealed class DictationDraft
{
    private string _before = "", _after = "", _original = "";
    public void Begin(string text, int selectionStart, int selectionLength)
    {
        var start = Math.Clamp(selectionStart, 0, text.Length);
        var length = Math.Clamp(selectionLength, 0, text.Length - start);
        _original = text;
        _before = text[..start];
        _after = text[(start + length)..];
    }

    public (string Text, int Caret) Render(string recognition)
    {
        var words = recognition.Trim();
        if (words.Length == 0) return (_original, _before.Length);
        var leftSpace = _before.Length > 0 && !char.IsWhiteSpace(_before[^1]) && _before[^1] is not ('(' or '[' or '{' or '«')
            && !char.IsPunctuation(words[0]) ? " " : "";
        var rightSpace = _after.Length > 0 && !char.IsWhiteSpace(_after[0]) && char.IsLetterOrDigit(_after[0]) ? " " : "";
        var inserted = leftSpace + words + rightSpace;
        return (_before + inserted + _after, _before.Length + inserted.Length);
    }
}

internal static class DictationTargetPolicy
{
    // Terminal text ranges describe the rendered screen, not an ordinary editable input document.
    public static bool IsTerminal(string processName) => processName.Equals("Tabby", StringComparison.OrdinalIgnoreCase)
        || processName.Equals("WindowsTerminal", StringComparison.OrdinalIgnoreCase);
}
