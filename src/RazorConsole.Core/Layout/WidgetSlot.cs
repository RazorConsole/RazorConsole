// Copyright (c) RazorConsole. All rights reserved.

namespace RazorConsole.Core.Layout;

/// <summary>
/// The widget a node was last translated to, and the snapshot node it was translated from. A live node shares its slot
/// with every snapshot copy of it; only layout reads and writes it.
/// </summary>
internal sealed class WidgetSlot
{
    public Vdom.VNode? Source { get; set; }

    public Widget? Widget { get; set; }
}
