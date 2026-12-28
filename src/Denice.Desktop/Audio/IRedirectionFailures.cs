// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Audio;

/// <summary>
/// How a browser-audio redirection records a failure on Chromium's threads, on every OS: on the registered mixer at the
/// redirection's callback site (<see cref="CallbackSites.Redirection"/>), for the main thread, never unwound into Chromium.
/// </summary>
public interface IRedirectionFailures
{
    /// <summary>Records an exception a redirection caught.</summary>
    /// <param name="failure">The exception.</param>
    /// <returns><see langword="false"/> for a fatal runtime failure, which is not recorded; otherwise <see langword="true"/>.</returns>
    bool Record(Exception failure);

    /// <summary>
    /// Records a problem a redirection found, or a checked condition it does not carry, as a
    /// <see cref="RedirectionException"/>, without throwing.
    /// </summary>
    /// <param name="message">What went wrong, or what is not carried and why.</param>
    void Report(string message);

    /// <summary>Records a failure the native owner reports for its own part of a redirected call, as a <see cref="RedirectionException"/>.</summary>
    /// <param name="failure">The owner's failure.</param>
    /// <returns><see langword="false"/> for a fatal runtime failure, which is not recorded; otherwise <see langword="true"/>.</returns>
    bool RecordOwner(Exception failure);
}
