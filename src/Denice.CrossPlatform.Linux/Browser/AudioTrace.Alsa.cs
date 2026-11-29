// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics;
#if DENICE_AUDIO_REDIRECTION_PROOF
using Denice.CrossPlatform.Linux.Browser;
#endif

namespace Denice.CrossPlatform.Browser;

/// <summary>The Linux ALSA members of the proof-only call trace: each call is removed, arguments included, from normal builds.</summary>
internal static partial class AudioTrace
{
    /// <summary>Records one call on an ALSA handle in the proof's per-handle call sequence.</summary>
    /// <param name="pcm">The handle.</param>
    /// <param name="call">The call, without its snd_pcm_ prefix.</param>
    /// <param name="detail">Its arguments, or null for a call that repeats run-length encoded.</param>
    [Conditional("DENICE_AUDIO_REDIRECTION_PROOF")]
    internal static void AlsaCall(nint pcm, string call, string? detail = null)
    {
#if DENICE_AUDIO_REDIRECTION_PROOF
        AlsaCallLog.Note(pcm, call, detail);
#else
        _ = pcm;
        _ = call;
        _ = detail;
#endif
    }

    /// <summary>Marks an ALSA handle as one DENICE opened, for the proof's call sequence report.</summary>
    /// <param name="pcm">The handle.</param>
    [Conditional("DENICE_AUDIO_REDIRECTION_PROOF")]
    internal static void AlsaDeniceHandle(nint pcm)
    {
#if DENICE_AUDIO_REDIRECTION_PROOF
        AlsaCallLog.MarkDenice(pcm);
#else
        _ = pcm;
#endif
    }
}
