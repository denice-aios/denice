// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.CrossPlatform.Failures;

/// <summary>
/// One owner's recorded callback failures: a first-wins slot, plain state that each owner (a run's graphics, the mixer's
/// audio) keeps for itself. What a failure means, and when it is recorded or thrown, is the registered
/// <see cref="ICallbackFailures"/>'s, which every member here asks at the point of use.
/// </summary>
internal sealed class CallbackFailures
{
    private CallbackFailure? _first;

    /// <summary>Gets the first failure recorded since the last <see cref="Reset"/>, or <see langword="null"/>.</summary>
    internal CallbackFailure? First => Volatile.Read(ref _first);

    /// <summary>Records a failure at a native callback site through the registered recorder.</summary>
    /// <param name="site">The callback site.</param>
    /// <param name="failure">The failure.</param>
    /// <returns><see langword="false"/> for a fatal runtime failure, which is not recorded; otherwise <see langword="true"/>.</returns>
    internal bool Record(CallbackSite site, Exception failure) => ServiceLookup.Get<ICallbackFailures>().Record(this, site, failure);

    /// <summary>On the main thread, throws the first recorded failure through the registered recorder.</summary>
    /// <exception cref="CallbackFailedException">A failure has been recorded.</exception>
    internal void ThrowIfFailed() => ServiceLookup.Get<ICallbackFailures>().ThrowIfFailed(this);

    /// <summary>Forgets the recorded failure through the registered recorder, for a new run.</summary>
    internal void Reset() => ServiceLookup.Get<ICallbackFailures>().Reset(this);

    /// <summary>Keeps <paramref name="failure"/> as the first failure unless one is already kept; one compare-exchange.</summary>
    /// <param name="failure">The failure.</param>
    internal void KeepFirst(CallbackFailure failure) => _ = Interlocked.CompareExchange(ref _first, failure, null);

    /// <summary>Forgets the kept failure.</summary>
    internal void Clear() => Volatile.Write(ref _first, null);
}
