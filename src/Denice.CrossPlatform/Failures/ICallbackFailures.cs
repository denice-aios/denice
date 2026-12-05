// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Failures;

/// <summary>
/// The one recorder each native callback reports its failures through (core-layering design §4). A managed exception must
/// not unwind into the native caller, so the callback records it into its owner's <see cref="CallbackFailures"/> and
/// returns its native failure value; the main thread rethrows it with <see cref="ThrowIfFailed"/> or reads
/// <see cref="CallbackFailures.First"/>. The recorder holds no state: each owner keeps its own failures (a run has two:
/// the graphics one, rethrown each frame-loop iteration, and the audio one, reported as the run's audio error).
/// </summary>
internal interface ICallbackFailures
{
    /// <summary>
    /// Records a failure at a native callback site; the first one wins and later ones are ignored. It is lock-free and never
    /// throws, so it is safe inside an exception filter on a real-time thread:
    /// <c>catch (Exception e) when (failures.Record(site, e))</c>.
    /// </summary>
    /// <param name="failures">The owner's failures.</param>
    /// <param name="site">The callback site.</param>
    /// <param name="failure">The failure, thrown or only constructed to describe a checked condition.</param>
    /// <returns>
    /// <see langword="false"/> for a fatal runtime failure (out of memory, access violation, invalid program, exhausted
    /// execution stack), which is not recorded so that it still fails the process fast; otherwise <see langword="true"/>.
    /// </returns>
    bool Record(CallbackFailures failures, CallbackSite site, Exception failure);

    /// <summary>On the main thread, throws the owner's first recorded failure as a <see cref="CallbackFailedException"/>.</summary>
    /// <param name="failures">The owner's failures.</param>
    /// <exception cref="CallbackFailedException">A failure has been recorded.</exception>
    void ThrowIfFailed(CallbackFailures failures);

    /// <summary>Forgets the owner's recorded failure, for a new run.</summary>
    /// <param name="failures">The owner's failures.</param>
    void Reset(CallbackFailures failures);
}
