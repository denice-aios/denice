// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// The Windows browser-audio redirection's call log, kept only in the compile-selected redirection proof build
/// (DeniceAudioRedirectionProof), where it writes to the proof's <c>AudioProofLog</c>. Every call is removed, arguments
/// included, from normal builds, as the macOS <c>AudioDiagnostics</c> calls are; it is never called from the mixer's
/// real-time thread.
/// </summary>
internal static class RedirectionDiagnostics
{
    /// <summary>Appends one event.</summary>
    /// <param name="text">The event.</param>
    [Conditional("DENICE_AUDIO_REDIRECTION_PROOF")]
    internal static void Note(string text)
    {
#if DENICE_AUDIO_REDIRECTION_PROOF
        Denice.CrossPlatform.Browser.AudioProofLog.Note(text);
#else
        _ = text;
#endif
    }

    /// <summary>Adds to a named counter.</summary>
    /// <param name="name">The counter.</param>
    /// <param name="amount">The amount.</param>
    [Conditional("DENICE_AUDIO_REDIRECTION_PROOF")]
    internal static void Count(string name, long amount = 1)
    {
#if DENICE_AUDIO_REDIRECTION_PROOF
        Denice.CrossPlatform.Browser.AudioProofLog.Count(name, amount);
#else
        _ = name;
        _ = amount;
#endif
    }
}
