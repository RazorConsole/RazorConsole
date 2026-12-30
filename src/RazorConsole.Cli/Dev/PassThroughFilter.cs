// Copyright (c) RazorConsole. All rights reserved.

using System.Text;

namespace RazorConsole.Cli.Dev;

/// <summary>
/// Prepares an app's terminal output for a real terminal that shows it on behalf of the session's own terminal.
/// </summary>
/// <remarks>
/// Left out is what only the session's terminal may answer or do:
/// <list type="bullet">
/// <item>Questions about the terminal. The session's terminal has answered them, and a second answer would reach the app
/// as if it had been typed.</item>
/// <item>Switches between the screens, and full resets. The real terminal stays on its alternate screen, so that the
/// shell's screen is safe; the caller draws the app's screen again instead.</item>
/// <item>Keyboard protocols that the session's terminal does not have. They would also change what the escape key
/// sends.</item>
/// </list>
/// </remarks>
internal sealed class PassThroughFilter
{
    // Longer strings are images or file transfers; no question is that long.
    private const int MaxHeldString = 4096;

    private readonly StringBuilder _sequence = new();
    private State _state;

    private enum State
    {
        Text,
        Escape,
        Control,
        String,
        StringEscape,
        LongString,
        LongStringEscape,
    }

    /// <summary>
    /// Filters the next part of the output. A sequence that is not complete yet is held for the next call.
    /// </summary>
    /// <param name="output">The app's output.</param>
    /// <returns>What to write, and whether the app's screen must be drawn again after it.</returns>
    public (string Text, bool Redraw) Filter(string output)
    {
        var text = new StringBuilder(output.Length);
        var redraw = false;
        foreach (var c in output)
        {
            switch (_state)
            {
                case State.Text when c != '\u001b':
                    text.Append(c);
                    break;
                case State.Text:
                    Begin();
                    break;

                case State.Escape:
                    _sequence.Append(c);
                    _state = c switch
                    {
                        '[' => State.Control,
                        ']' or 'P' or 'X' or '^' or '_' => State.String,
                        >= ' ' and <= '/' => State.Escape,
                        _ => State.Text,
                    };
                    if (c == '\u001b')
                    {
                        Begin();
                    }
                    else if (_state == State.Text)
                    {
                        // RIS is a reset, DECID a question.
                        redraw |= _sequence is { Length: 2 } && c == 'c';
                        if (_sequence.Length != 2 || c is not ('c' or 'Z'))
                        {
                            text.Append(_sequence);
                        }
                    }

                    break;

                case State.Control when c == '\u001b':
                    Begin();
                    break;
                case State.Control when c is '\u0018' or '\u001a':
                    _state = State.Text;
                    break;
                case State.Control when c < ' ':
                    // Control characters inside a sequence take effect at once.
                    text.Append(c);
                    break;
                case State.Control:
                    _sequence.Append(c);
                    if (c is >= '@' and <= '~')
                    {
                        _state = State.Text;
                        redraw |= AppendControl(text, _sequence.ToString(2, _sequence.Length - 3), c);
                    }

                    break;

                case State.String or State.StringEscape:
                    _sequence.Append(c);
                    if (c == '\u0007' || (_state == State.StringEscape && c == '\\'))
                    {
                        _state = State.Text;
                        if (!IsQuestion(_sequence.ToString()))
                        {
                            text.Append(_sequence);
                        }
                    }
                    else if (_sequence.Length > MaxHeldString)
                    {
                        text.Append(_sequence);
                        _state = c == '\u001b' ? State.LongStringEscape : State.LongString;
                    }
                    else
                    {
                        _state = c == '\u001b' ? State.StringEscape : State.String;
                    }

                    break;

                default:
                    text.Append(c);
                    _state = c == '\u0007' || (_state == State.LongStringEscape && c == '\\') ? State.Text
                        : c == '\u001b' ? State.LongStringEscape
                        : State.LongString;
                    break;
            }
        }

        return (text.ToString(), redraw);
    }

    private void Begin()
    {
        _sequence.Clear().Append('\u001b');
        _state = State.Escape;
    }

    // Returns whether the screen must be drawn again.
    private static bool AppendControl(StringBuilder text, string parameters, char final)
    {
        var prefix = parameters.Length > 0 && parameters[0] is >= '<' and <= '?' ? parameters[0] : '\0';
        if (prefix == '?' && final is 'h' or 'l')
        {
            return AppendModes(text, parameters[1..], final);
        }

        var drop = final switch
        {
            // Device attributes, status and position reports, mode and version questions, terminal parameters.
            'c' or 'n' or 'x' => true,
            'p' => parameters.EndsWith('$'),
            'q' => prefix == '>',

            // Keyboard protocols of kitty and xterm.
            'u' => prefix != '\0',
            'm' => prefix != '\0',

            // Window operations, except saving and restoring the title.
            't' => !parameters.StartsWith("22", StringComparison.Ordinal) && !parameters.StartsWith("23", StringComparison.Ordinal),
            _ => false,
        };
        if (!drop)
        {
            text.Append("\u001b[").Append(parameters).Append(final);
        }

        return false;
    }

    private static bool AppendModes(StringBuilder text, string parameters, char final)
    {
        var modes = parameters.Split(';');

        // 9001 is the Windows console's own keyboard protocol.
        var kept = modes.Where(static mode => mode is not ("47" or "1047" or "1049" or "9001")).ToList();
        if (kept.Count > 0)
        {
            text.Append("\u001b[?").AppendJoin(';', kept).Append(final);
        }

        return modes.Any(static mode => mode is "47" or "1047" or "1049");
    }

    // Colors, the clipboard, settings and terminfo entries can be asked for with the sequences that also set them.
    private static bool IsQuestion(string sequence) => sequence[1] switch
    {
        ']' => sequence.Contains(";?", StringComparison.Ordinal)
            && sequence[2..sequence.IndexOf(';', StringComparison.Ordinal)] is "4" or "5" or "10" or "11" or "12" or "13" or "14" or "15" or "16" or "17" or "18" or "19" or "52",
        'P' => sequence.StartsWith("\u001bP$q", StringComparison.Ordinal) || sequence.StartsWith("\u001bP+q", StringComparison.Ordinal),
        _ => false,
    };
}
