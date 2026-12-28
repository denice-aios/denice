// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The start's timeline, counted from the moment the desktop starts booting (<c>main</c>, zero). Each moment is written
/// once, as one plain run-output line <c>startup event=&lt;name&gt; ms=&lt;elapsed&gt;</c>, and the start ends at ready:
/// any start moment recorded after it is ignored. The boot show's moments that follow ready, its thump and its end, are the
/// moments written after it; a start that failed has neither. Thread-safe.
/// </summary>
public interface IStartupTimeline
{
    /// <summary>Records <c>first-frame</c>: the window presented its first frame, ending the dark gap.</summary>
    void FirstFrame();

    /// <summary>Records <c>ready</c>: the screen's page has loaded, and the start is over.</summary>
    void Ready();

    /// <summary>Records <c>fallback</c>: the start fell back to the startup page with an error and is retrying.</summary>
    void FellBack();

    /// <summary>Records <c>failed</c>: the desktop run ended with a failure before ready.</summary>
    void Failed();

    /// <summary>
    /// Records <c>thump</c>: the boot show's jitter started, after ready (Tim: "The thump means all start steps are done"),
    /// what a diagnostics run starts from.
    /// </summary>
    void Thump();

    /// <summary>Records <c>show-finished</c>: the boot show reached idle's end, or handed the orb to its first showing, after ready.</summary>
    void ShowFinished();
}
