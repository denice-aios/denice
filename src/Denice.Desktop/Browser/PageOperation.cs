// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Browser;

/// <summary>The Diagnostics browser module's named operations (<see cref="PageModule"/>), the only ones Denice calls.</summary>
internal enum PageOperation
{
    /// <summary>Plays one tone on a fresh 48 kHz context and closes it once the tone's source ended.</summary>
    Tone,

    /// <summary>Schedules a sequence's segments on one context and answers at once: the scheduling acknowledgement.</summary>
    Schedule,

    /// <summary>Waits for a scheduled sequence's sources to end, closing its context unless it is kept open.</summary>
    Finish,

    /// <summary>Closes one of the execution's named contexts.</summary>
    Close,

    /// <summary>Lays AvSync's transparent layer over the page and answers the point to press.</summary>
    Arm,

    /// <summary>Stops the execution's sources and closes its contexts.</summary>
    Release,

    /// <summary>
    /// Prepares the startup warm-up's lead from the samples the host gives: decodes them and loads them on a fresh, running
    /// 48 kHz context, whose output stream opens now, so starting it costs nothing more.
    /// </summary>
    LeadPrepare,

    /// <summary>Starts the prepared lead once, at once.</summary>
    LeadStart,

    /// <summary>
    /// Repairs the page's Web Audio silently: resumes its affected audio session, or opens a silent one once that session has
    /// ended, and answers once the browser's audio clock has advanced. Plays nothing.
    /// </summary>
    RecoverWebAudio,
}
