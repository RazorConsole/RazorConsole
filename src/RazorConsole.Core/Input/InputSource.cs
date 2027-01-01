// Copyright (c) RazorConsole. All rights reserved.

namespace RazorConsole.Core.Input;

/// <summary>Where input came from, for the diagnostics event log. It changes nothing about how input is handled.</summary>
internal enum InputSource
{
    /// <summary>The app's own terminal, which includes input a session host writes to a pseudoterminal.</summary>
    Terminal,

    /// <summary>A web terminal connected to the app without a pseudoterminal.</summary>
    Browser,

    /// <summary>Code: the diagnostics endpoint, or a test.</summary>
    Agent,
}

/// <summary>Told about every input event the <see cref="InputRouter"/> dispatches, right before its handlers run.</summary>
internal interface IInputObserver
{
    void OnInput(TerminalInputEvent inputEvent, InputSource source);
}
