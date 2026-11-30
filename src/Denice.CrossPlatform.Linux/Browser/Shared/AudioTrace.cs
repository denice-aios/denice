// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics;

namespace Denice.CrossPlatform.Browser;

/// <summary>
/// The Windows and Linux browser-audio redirection's call trace, authored with the Linux library and compile-linked into
/// the Windows one. Every member is compiled only into the compile-selected redirection proof (DeniceAudioRedirectionProof),
/// where it writes the proof's <c>AudioProofLog</c>; in normal builds the compiler removes each call, its arguments
/// included, so the redirection does no tracing work. It is never called from the mixer's real-time thread. The Linux
/// library adds its ALSA call-sequence members in its own part.
/// </summary>
internal static partial class AudioTrace
{
    /// <summary>Appends one event to the proof's call log.</summary>
    /// <param name="text">The event.</param>
    [Conditional("DENICE_AUDIO_REDIRECTION_PROOF")]
    internal static void Note(string text)
    {
#if DENICE_AUDIO_REDIRECTION_PROOF
        AudioProofLog.Note(text);
#else
        _ = text;
#endif
    }

    /// <summary>Adds to one of the proof's named counters.</summary>
    /// <param name="name">The counter.</param>
    /// <param name="amount">The amount.</param>
    [Conditional("DENICE_AUDIO_REDIRECTION_PROOF")]
    internal static void Count(string name, long amount = 1)
    {
#if DENICE_AUDIO_REDIRECTION_PROOF
        AudioProofLog.Count(name, amount);
#else
        _ = name;
        _ = amount;
#endif
    }
}
