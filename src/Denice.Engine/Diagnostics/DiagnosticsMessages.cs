// Copyright (c) Denice.ai. All rights reserved.

using Denice.Engine.Messages;

namespace Denice.Engine.Diagnostics;

/// <summary>
/// The Diagnostics topic of the core↔screen channel. The core sends the facts the cards draw, the run's snapshots and what
/// the display holds (all retained, so a page that loads later draws the same), and asks the screen to open and close
/// Diagnostics, to show each card and to say when it has drawn what was sent, each answered once the screen has done it.
/// Nothing the screen sends can load or change a script: the command line is the only way to load one.
/// </summary>
public static class DiagnosticsMessages
{
    /// <summary>Gets the facts every card draws.</summary>
    public static EventMessage<DiagnosticsFacts> Facts { get; } = MessageType.Event("diagnostics.facts", MessageSide.Core, ScreenJson.Default.DiagnosticsFacts, retained: true);

    /// <summary>Gets the run's latest snapshot.</summary>
    public static EventMessage<DiagnosticsRun> Run { get; } = MessageType.Event("diagnostics.run", MessageSide.Core, ScreenJson.Default.DiagnosticsRun, retained: true);

    /// <summary>Gets what the display holds: drawn at once, with no entrance, by a page that loads later.</summary>
    public static EventMessage<DiagnosticsView> View { get; } = MessageType.Event("diagnostics.view", MessageSide.Core, ScreenJson.Default.DiagnosticsView, retained: true);

    /// <summary>Gets the request to open Diagnostics, answered once it is open (after the display's slide).</summary>
    public static RequestMessage<Empty, Empty> Open { get; } = MessageType.Request("diagnostics.open", MessageSide.Core, ScreenJson.Default.Empty, ScreenJson.Default.Empty);

    /// <summary>Gets the request to close Diagnostics, answered once it is closed (after the display's slide).</summary>
    public static RequestMessage<Empty, Empty> Close { get; } = MessageType.Request("diagnostics.close", MessageSide.Core, ScreenJson.Default.Empty, ScreenJson.Default.Empty);

    /// <summary>Gets the request to show a card, answered once its entrance has ended.</summary>
    public static RequestMessage<ShownCard, Empty> Show { get; } = MessageType.Request("diagnostics.show", MessageSide.Core, ScreenJson.Default.ShownCard, ScreenJson.Default.Empty);

    /// <summary>
    /// Gets the request answered once the screen has drawn everything sent before it: it answers after its next animation
    /// frame has been drawn. A step runs only once the screen has drawn it Running.
    /// </summary>
    public static RequestMessage<Empty, Empty> Drawn { get; } = MessageType.Request("diagnostics.drawn", MessageSide.Core, ScreenJson.Default.Empty, ScreenJson.Default.Empty);

    /// <summary>Gets every Diagnostics message.</summary>
    internal static IEnumerable<MessageType> All => [Facts, Run, View, Open, Close, Show, Drawn];
}
