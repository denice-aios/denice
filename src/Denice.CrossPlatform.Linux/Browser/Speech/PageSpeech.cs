// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Browser;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// Linux page speech for one desktop run (linux-speech-route), present only when a speech engine is. After the mixer starts
/// and before the browser starts, <see cref="Start"/> attaches the speech bridge to the application session as its
/// WebSocket endpoint "speech", with a random token for the run, and exposes the bundled extension's directory for
/// --load-extension; after the browser has shut down, <see cref="Stop"/> detaches it, closing its connections. A failure to
/// start leaves the run without page speech, as with no engine, and is reported as the run's audio error.
/// </summary>
internal sealed class PageSpeech : IPageSpeech
{
    private readonly ISpeechEngine _engine;
    private readonly MixerCore _mixer;
    private readonly IFileSystem _files;
    private readonly IRandomGenerator _random;
    private readonly string _bundled;
    private readonly ISpeechBridgeObserver? _observer;
    private IDisposable? _attachment;
    private SpeechBridge? _bridge;

    /// <summary>Initializes a new instance of the <see cref="PageSpeech"/> class.</summary>
    /// <param name="engine">The speech engine; page speech owns it from here.</param>
    /// <param name="mixer">The browser mixer whose speech queue plays the utterances.</param>
    /// <param name="files">The file system holding the bundled extension.</param>
    /// <param name="random">The randomness for the run's token.</param>
    /// <param name="baseDirectory">The application's base directory, which holds the bundled extension.</param>
    /// <param name="observer">Sees the bridge's traffic (tests), or null.</param>
    internal PageSpeech(ISpeechEngine engine, MixerCore mixer, IFileSystem files, IRandomGenerator random, string baseDirectory, ISpeechBridgeObserver? observer = null)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(mixer);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(random);
        ArgumentException.ThrowIfNullOrEmpty(baseDirectory);
        _engine = engine;
        _mixer = mixer;
        _files = files;
        _random = random;
        _bundled = Path.Combine(baseDirectory, SpeechExtension.DirectoryName);
        _observer = observer;
    }

    /// <summary>Gets the bundled extension's directory while page speech is attached, or null.</summary>
    internal string? ExtensionDirectory { get; private set; }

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

        if (_engine.Voices.Count == 0)
        {
            Unavailable("the speech engine offers no voices.");
            return;
        }

        IFileReader reader = _files.GetFileReader();
        string? missing = new[] { SpeechExtension.ManifestFile, SpeechExtension.WorkerFile, SpeechExtension.ContentScriptFile }
            .FirstOrDefault(file => !reader.Exists(Path.Combine(_bundled, file)));
        if (missing is not null)
        {
            Unavailable($"the bundled speech extension has no {missing} in {_bundled}.");
            return;
        }

        var bridge = new SpeechBridge(_engine, _mixer, clock, _observer);
        try
        {
            _attachment = application.Attach(bridge.Endpoint(_random.NewGuid().ToString("N")));
        }
        catch (InvalidOperationException error)
        {
            Unavailable(error.Message, error);
            return;
        }

        _bridge = bridge;
        ExtensionDirectory = _bundled;
    }

    /// <summary>Ends page speech after the browser has shut down: the bridge is detached, the current utterance stops and the engine is released.</summary>
    public void Stop()
    {
        _attachment?.Dispose();
        _attachment = null;
        _bridge?.Stop();
        _bridge = null;
        ExtensionDirectory = null;
        _engine.Dispose();
    }

    private void Unavailable(string reason, Exception? cause = null)
    {
        string message = "Linux page speech unavailable: " + reason;
        _ = _mixer.Failures.Record(CallbackSites.SpeechHook, cause is null ? new RedirectionException(message) : new RedirectionException(message, cause));
    }
}
