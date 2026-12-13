// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// Linux page speech for one desktop run (linux-speech-route), present only when a speech engine is. After the mixer starts
/// and before the browser starts, <see cref="Start"/> attaches the speech bridge to the application session as its
/// WebSocket endpoint "speech", with a random token for the run, and exposes the bundled extension's directory for
/// --load-extension; after the browser has shut down, <see cref="Shutdown"/> detaches it, closing its connections. A failure to
/// start leaves the run without page speech, as with no engine, and is reported as the run's audio error.
/// </summary>
internal sealed class PageSpeech : IPageSpeech
{
    private IDisposable? _attachment;
    private SpeechBridge? _bridge;

    /// <summary>Initializes a new instance of the <see cref="PageSpeech"/> class; made only in
    /// <see cref="Registration.Register"/>, when a speech engine is installed.</summary>
    internal PageSpeech()
    {
    }

    /// <inheritdoc />
    public string? ExtensionDirectory { get; private set; }

    /// <summary>Attaches the speech bridge to the application session; call after the mixer starts, before the browser starts.</summary>
    /// <param name="application">The application session whose server serves the bridge.</param>
    /// <param name="clock">The injected clock, the mixer's host time base.</param>
    public void Start(IApplicationSession application, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(clock);
        if (_bridge is not null)
        {
            throw new InvalidOperationException("Page speech has already started.");
        }

        if (ServiceLookup.Get<ISpeechEngine>().Voices.Count == 0)
        {
            Unavailable("the speech engine offers no voices.");
            return;
        }

        string bundled = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), SpeechExtension.DirectoryName);
        IFileReader reader = ServiceLookup.Get<IFileReader>();
        string? missing = new[] { SpeechExtension.ManifestFile, SpeechExtension.WorkerFile, SpeechExtension.ContentScriptFile }
            .FirstOrDefault(file => !reader.Exists(Path.Combine(bundled, file)));
        if (missing is not null)
        {
            Unavailable($"the bundled speech extension has no {missing} in {bundled}.");
            return;
        }

        var bridge = new SpeechBridge();
        try
        {
            _attachment = application.Attach(bridge.Endpoint(ServiceLookup.Get<IRandomGenerator>().NewGuid().ToString("N")));
        }
        catch (InvalidOperationException error)
        {
            Unavailable(error.Message, error);
            return;
        }

        _bridge = bridge;
        ExtensionDirectory = bundled;
    }

    /// <summary>Ends page speech after the browser has shut down: the bridge is detached and the current utterance stops. The engine stays: the service lookup owns it.</summary>
    public void Shutdown()
    {
        _attachment?.Dispose();
        _attachment = null;
        _bridge?.Stop();
        _bridge = null;
        ExtensionDirectory = null;
    }

    private static void Unavailable(string reason, Exception? cause = null)
    {
        string message = "Linux page speech unavailable: " + reason;
        _ = ServiceLookup.Get<MixerCore>().Failures.Record(CallbackSites.SpeechHook, cause is null ? new RedirectionException(message) : new RedirectionException(message, cause));
    }
}
