// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// How the browser-audio redirection records a failure on Chromium's threads: on the registered mixer core's recorder at
/// the redirection's callback site, for the main thread, never unwound into Chromium.
/// </summary>
internal static class RedirectionFailures
{
    /// <summary>Records an exception a redirection callback caught.</summary>
    /// <param name="failure">The exception.</param>
    /// <returns><see langword="false"/> for a fatal runtime failure, which is not recorded; otherwise <see langword="true"/>.</returns>
    internal static bool Record(Exception failure) => ServiceLookup.Get<IMixer>().Failures.Record(CallbackSites.Redirection, failure);

    /// <summary>Records a checked condition the redirection does not carry, as a <see cref="RedirectionException"/>, without throwing.</summary>
    /// <param name="message">What is not carried and why.</param>
    internal static void Refuse(string message) => _ = Record(new RedirectionException(message));
}
