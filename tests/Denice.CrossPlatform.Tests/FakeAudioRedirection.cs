// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Audio;
using Denice.Desktop.Browser;

namespace Denice.CrossPlatform.Tests;

/// <summary>An OS browser-audio redirection with no OS: it logs its installation into the shared event log.</summary>
/// <param name="events">The shared event log.</param>
internal sealed class FakeAudioRedirection(List<string> events) : IBrowserAudioRedirection
{
    /// <inheritdoc />
    public int OpenStreams { get; set; }

    /// <summary>Gets the mixer core the redirection was installed into.</summary>
    internal MixerCore? Core { get; private set; }

    /// <summary>Gets the clock the redirection was installed with.</summary>
    internal TimeProvider? Clock { get; private set; }

    /// <inheritdoc />
    public void Install(MixerCore core, TimeProvider clock)
    {
        events.Add("redirect audio");
        Core = core;
        Clock = clock;
    }
}
