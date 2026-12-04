// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Failures;

/// <summary>The owner of <see cref="ICallbackFailures"/>: one first-wins slot, written with a single compare-exchange.</summary>
internal sealed class CallbackFailures : ICallbackFailures
{
    private CallbackFailure? _first;

    /// <summary>
    /// Initializes a new instance of the <see cref="CallbackFailures"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal CallbackFailures()
    {
    }

    /// <inheritdoc />
    public CallbackFailure? First => Volatile.Read(ref _first);

    /// <inheritdoc />
    public bool Record(CallbackSite site, Exception failure)
    {
        if (failure is null or OutOfMemoryException or AccessViolationException or InvalidProgramException or InsufficientExecutionStackException
            || site is null)
        {
            return false;
        }

        // Only the first failure allocates its record; later ones on the real-time thread cost one volatile read.
        if (Volatile.Read(ref _first) is null)
        {
            _ = Interlocked.CompareExchange(ref _first, new CallbackFailure(site, failure, site.Expects(failure)), null);
        }

        return true;
    }

    /// <inheritdoc />
    public void ThrowIfFailed()
    {
        if (First is { } failure)
        {
            throw new CallbackFailedException(failure);
        }
    }

    /// <inheritdoc />
    public void Reset() => Volatile.Write(ref _first, null);
}
