// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The start's timeline, counted from the moment the desktop starts booting (<c>main</c>, zero). Each moment is written
/// once, as one plain run-output line <c>startup event=&lt;name&gt; ms=&lt;elapsed&gt;</c>, and the start ends at ready:
/// any start moment recorded after it is ignored. Ready and the thump are written only for the start's one committed
/// transition to Online, the <see cref="IStartupOnline"/> the composition binds; nothing else can write them. The boot show's end follows them; a start that
/// failed has neither. Thread-safe.
/// </summary>
public interface IStartupTimeline
{
    /// <summary>Gets the committed boundary's moment in host nanoseconds, once the start went Online; null before.</summary>
    long? OnlineAtNanoseconds { get; }

    /// <summary>Records <c>first-frame</c>: the window presented its first frame, ending the dark gap.</summary>
    void FirstFrame();

    /// <summary>Records <c>fallback</c>: the start fell back to the startup page with an error and is retrying.</summary>
    void FellBack();

    /// <summary>Records <c>failed</c>: the desktop run ended with a failure before ready.</summary>
    void Failed();

    /// <summary>Records <c>show-finished</c>: the boot show reached idle's end, or handed the orb to its first showing, after ready.</summary>
    void ShowFinished();
}
