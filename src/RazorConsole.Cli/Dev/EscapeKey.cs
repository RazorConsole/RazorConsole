// Copyright (c) RazorConsole. All rights reserved.

namespace RazorConsole.Cli.Dev;

/// <summary>
/// The key that leaves the app's screen.
/// </summary>
/// <param name="Character">What the terminal sends for it.</param>
/// <param name="Name">How it is shown, such as <c>Ctrl+]</c>.</param>
internal readonly record struct EscapeKey(char Character, string Name)
{
    public static EscapeKey Default { get; } = new('\u001d', "Ctrl+]");

    /// <summary>
    /// Reads <c>Ctrl+&lt;key&gt;</c>, ignoring case. The keys that a terminal cannot tell from Tab, Enter, Backspace and
    /// Escape are refused.
    /// </summary>
    public static bool TryParse(string text, out EscapeKey key)
    {
        key = default;
        if (text.Length != 6 || !text.StartsWith("ctrl+", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var name = char.ToUpperInvariant(text[5]);
        if (name is not (>= 'A' and <= 'Z' or '\\' or ']' or '^' or '_') || name is 'H' or 'I' or 'J' or 'M')
        {
            return false;
        }

        key = new EscapeKey((char)(name & 0x1f), $"Ctrl+{name}");
        return true;
    }
}
