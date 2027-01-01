// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.Desktop.Audio;

/// <summary>
/// The one <see cref="IRedirectionFailures"/> every OS's redirection records through: each failure goes to the registered
/// mixer (<see cref="IMixer.RecordFailure"/>) at the redirection's callback site. Made only in the assembly's Register
/// method and handed out only as its interface.
/// </summary>
internal sealed class RedirectionFailures : IRedirectionFailures
{
    /// <summary>
    /// Initializes a new instance of the <see cref="RedirectionFailures"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal RedirectionFailures()
    {
    }

    /// <inheritdoc />
    public bool Record(Exception failure) => ServiceLookup.Get<IMixer>().RecordFailure(CallbackSites.Redirection, failure);

    /// <inheritdoc />
    public void Report(string message) => _ = Record(new RedirectionException(message));

    /// <inheritdoc />
    public bool RecordOwner(Exception failure) =>
        failure is not null && Record(failure as RedirectionException ?? new RedirectionException(failure.Message, failure));
}
