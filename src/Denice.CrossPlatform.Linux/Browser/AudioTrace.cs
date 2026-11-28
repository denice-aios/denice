// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// The browser-audio redirection's call trace. Every member is compiled only into the compile-selected redirection proof
/// (DeniceAudioRedirectionProof), where it writes the proof's call log; in normal builds the compiler removes each call,
/// its arguments included, so the redirection does no tracing work.
/// </summary>
internal static class AudioTrace
{
    /// <summary>Appends one event to the proof's call log.</summary>
    /// <param name="text">The event.</param>
    [Conditional("DENICE_AUDIO_REDIRECTION_PROOF")]
    internal static void Note(string text)
    {
#if DENICE_AUDIO_REDIRECTION_PROOF
        Denice.CrossPlatform.Browser.AudioProofLog.Note(text);
#endif
    }

    /// <summary>Adds to one of the proof's named counters.</summary>
    /// <param name="name">The counter.</param>
    /// <param name="amount">The amount.</param>
    [Conditional("DENICE_AUDIO_REDIRECTION_PROOF")]
    internal static void Count(string name, long amount = 1)
    {
#if DENICE_AUDIO_REDIRECTION_PROOF
        Denice.CrossPlatform.Browser.AudioProofLog.Count(name, amount);
#endif
    }

    /// <summary>Records one call on an ALSA handle in the proof's per-handle call sequence.</summary>
    /// <param name="pcm">The handle.</param>
    /// <param name="call">The call, without its snd_pcm_ prefix.</param>
    /// <param name="detail">Its arguments, or null for a call that repeats run-length encoded.</param>
    [Conditional("DENICE_AUDIO_REDIRECTION_PROOF")]
    internal static void AlsaCall(nint pcm, string call, string? detail = null)
    {
#if DENICE_AUDIO_REDIRECTION_PROOF
        AlsaCallLog.Note(pcm, call, detail);
#endif
    }

    /// <summary>Marks an ALSA handle as one DENICE opened, for the proof's call sequence report.</summary>
    /// <param name="pcm">The handle.</param>
    [Conditional("DENICE_AUDIO_REDIRECTION_PROOF")]
    internal static void AlsaDeniceHandle(nint pcm)
    {
#if DENICE_AUDIO_REDIRECTION_PROOF
        AlsaCallLog.MarkDenice(pcm);
#endif
    }
}
