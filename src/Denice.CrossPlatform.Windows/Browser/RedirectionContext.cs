// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Browser;
using Denice.Desktop;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>What the static import replacements of the Windows browser-audio redirection need: the started mixer and the injected clock.</summary>
/// <param name="Mixer">The mixer core.</param>
/// <param name="Clock">The clock.</param>
internal sealed record RedirectionContext(MixerCore Mixer, TimeProvider Clock)
{
    /// <summary>Records a failure at a redirection callback in the run's audio recorder.</summary>
    /// <param name="error">The failure.</param>
    /// <returns>Whether it was recorded; a fatal failure is not.</returns>
    internal bool Record(Exception error) => Mixer.Failures.Record(CallbackSites.Redirection, error);

    /// <summary>Records a checked condition the redirection does not carry, without throwing.</summary>
    /// <param name="message">What is not carried and why.</param>
    internal void Refuse(string message) => _ = Record(new RedirectionException(message));
}
