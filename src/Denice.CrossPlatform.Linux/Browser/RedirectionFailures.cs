// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// How the PulseAudio and ALSA redirections record a failure on Chromium's threads: on the registered mixer core's
/// recorder at the redirection's callback site, for the main thread, never unwound into Chromium.
/// </summary>
internal static class RedirectionFailures
{
    /// <summary>Records an exception a redirection caught.</summary>
    /// <param name="failure">The exception.</param>
    /// <returns><see langword="false"/> for a fatal runtime failure, which is not recorded; otherwise <see langword="true"/>.</returns>
    internal static bool Record(Exception failure) => ServiceLookup.Get<IMixer>().Failures.Record(CallbackSites.Redirection, failure);

    /// <summary>Records a problem a redirection found, as a <see cref="RedirectionException"/>.</summary>
    /// <param name="message">What went wrong.</param>
    internal static void Report(string message) => _ = Record(new RedirectionException(message));

    /// <summary>Records a failure the native owner reports for its own part of a redirected call, as a <see cref="RedirectionException"/>.</summary>
    /// <param name="failure">The owner's failure.</param>
    /// <returns><see langword="false"/> for a fatal runtime failure, which is not recorded; otherwise <see langword="true"/>.</returns>
    internal static bool RecordOwner(Exception failure) =>
        failure is not null && Record(failure as RedirectionException ?? new RedirectionException(failure.Message, failure));
}
