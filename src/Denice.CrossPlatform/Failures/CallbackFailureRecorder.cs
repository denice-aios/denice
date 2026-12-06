// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Failures;

/// <summary>The owner of <see cref="ICallbackFailures"/>: records into an owner's first-wins <see cref="CallbackFailures"/>.</summary>
internal sealed class CallbackFailureRecorder : ICallbackFailures
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CallbackFailureRecorder"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal CallbackFailureRecorder()
    {
    }

    /// <inheritdoc />
    public bool Record(CallbackFailures failures, CallbackSite site, Exception failure)
    {
        if (failures is null || failure is null or OutOfMemoryException or AccessViolationException or InvalidProgramException or InsufficientExecutionStackException
            || site is null)
        {
            return false;
        }

        // Only the first failure allocates its record; later ones on the real-time thread cost one volatile read.
        if (failures.First is null)
        {
            failures.KeepFirst(new CallbackFailure(site, failure, site.Expects(failure)));
        }

        return true;
    }

    /// <inheritdoc />
    public void ThrowIfFailed(CallbackFailures failures)
    {
        ArgumentNullException.ThrowIfNull(failures);
        if (failures.First is { } failure)
        {
            throw new CallbackFailedException(failure);
        }
    }

    /// <inheritdoc />
    public void Reset(CallbackFailures failures)
    {
        ArgumentNullException.ThrowIfNull(failures);
        failures.Clear();
    }
}
