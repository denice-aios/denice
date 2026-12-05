// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Failures;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using SkiaSharp;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// An OS host with no OS: a scripted browser, a fake window and a fake encoder, and every call the run makes on it written
/// to one ordered event log shared with the browser and window, so the run's start and stop order is asserted on every OS.
/// </summary>
internal sealed class FakeDesktopHost : IDesktopHost
{
    private readonly LoggedSpeech _speech;

    /// <summary>Initializes a new instance of the <see cref="FakeDesktopHost"/> class.</summary>
    internal FakeDesktopHost()
    {
        Script.Events = Events;
        Window = new FakeDesktopWindow(Events);
        Browser = Script.Browser();
        _speech = new LoggedSpeech(Events);
    }

    /// <inheritdoc />
    public IPlatformBrowser Browser { get; }

    /// <inheritdoc />
    public IPageSpeech Speech => _speech;

    internal List<string> Events { get; } = [];

    internal DesktopBrowserScript Script { get; } = new();

    internal FakeDesktopWindow Window { get; }

    internal FakeVideoEncoder Encoder { get; } = new();

    internal ICallbackFailures? Graphics { get; private set; }

    internal Exception? OpenFailure { get; set; }

    internal Exception? AudioFailure { get; set; }

    internal SKSizeI EncoderSize { get; private set; }

    /// <summary>Gets the host sounds the run played, in order.</summary>
    internal List<HostSound> Sounds { get; } = [];

    /// <inheritdoc />
    public IDesktopWindow OpenWindow(int width, int height, ICallbackFailures graphics, TimeSpan browserGpuCopyTimeout, TimeProvider clock)
    {
        Events.Add($"window open {width}x{height}");
        if (OpenFailure is { } failure)
        {
            throw failure;
        }

        Graphics = graphics;
        return Window;
    }

    /// <inheritdoc />
    public IVideoEncoder CreateEncoder(IDesktopWindow window, string path, SKSizeI size, TimeProvider clock)
    {
        Events.Add("encoder " + path);
        EncoderSize = size;
        return Encoder;
    }

    /// <inheritdoc />
    public void StartAudio(TimeProvider clock)
    {
        Events.Add("audio start");
        if (AudioFailure is { } failure)
        {
            throw failure;
        }
    }

    /// <inheritdoc />
    public void ReleaseAudio() => Events.Add("audio release");

    /// <inheritdoc />
    public void PlaySound(HostSound sound)
    {
        Sounds.Add(sound);
        Events.Add("sound " + sound.Frames);
    }

    /// <summary>Records the page speech's start and stop in the event log.</summary>
    private sealed class LoggedSpeech(List<string> events) : IPageSpeech
    {
        public string? ExtensionDirectory => null;

        public void Start(IApplicationSession application, TimeProvider clock) => events.Add("speech start");

        public void Stop() => events.Add("speech stop");
    }
}
