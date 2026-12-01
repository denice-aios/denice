// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Failures;

/// <summary>
/// The one shared recorder each native callback reports its failures through (core-layering design §4). A managed
/// exception must not unwind into the native caller, so the callback records it here and returns its native failure value;
/// the main thread rethrows it with <see cref="ThrowIfFailed"/> or reads <see cref="First"/>. A run has two instances: the
/// graphics one, rethrown each frame-loop iteration, and the audio one, reported as the run's audio error.
/// </summary>
internal interface ICallbackFailures
{
    /// <summary>Gets the first failure recorded since the last <see cref="Reset"/>, or <see langword="null"/>.</summary>
    CallbackFailure? First { get; }

    /// <summary>
    /// Records a failure at a native callback site; the first one wins and later ones are ignored. It is lock-free and never
    /// throws, so it is safe inside an exception filter on a real-time thread:
    /// <c>catch (Exception e) when (failures.Record(site, e))</c>.
    /// </summary>
    /// <param name="site">The callback site.</param>
    /// <param name="failure">The failure, thrown or only constructed to describe a checked condition.</param>
    /// <returns>
    /// <see langword="false"/> for a fatal runtime failure (out of memory, access violation, invalid program, exhausted
    /// execution stack), which is not recorded so that it still fails the process fast; otherwise <see langword="true"/>.
    /// </returns>
    bool Record(CallbackSite site, Exception failure);

    /// <summary>On the main thread, throws the first recorded failure as a <see cref="CallbackFailedException"/>.</summary>
    /// <exception cref="CallbackFailedException">A failure has been recorded.</exception>
    void ThrowIfFailed();

    /// <summary>Forgets the recorded failure, for a new run.</summary>
    void Reset();
}
