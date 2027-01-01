// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.TestHelpers;

/// <summary>Returns a selected desktop outcome without opening a native window.</summary>
public sealed class FakeDesktop : IPlatformDesktop
{
    private readonly int exit;
    private readonly Action<StartupOnlineSwitch, IRunControl>? during;
    private readonly string? shutdownAudioError;
    private readonly Action? atShutdown;

    private FakeDesktop(int exit, string? recordingError, string? audioError, Action<StartupOnlineSwitch, IRunControl>? during, string? shutdownAudioError, Action? atShutdown)
    {
        this.exit = exit;
        this.during = during;
        this.shutdownAudioError = shutdownAudioError;
        this.atShutdown = atShutdown;
        LastRecordingError = recordingError;
        LastAudioError = audioError;
    }

    /// <inheritdoc />
    public string? LastRecordingError { get; }

    /// <inheritdoc />
    public string? LastAudioError { get; private set; }

    /// <inheritdoc />
    public string LastFrameStatistics => "desktop test completed";

    /// <summary>Creates a desktop result for command-level tests.</summary>
    /// <param name="exit">The result returned by the desktop loop.</param>
    /// <param name="recordingError">The optional recording failure after startup.</param>
    /// <param name="audioError">The optional browser audio failure of the run.</param>
    /// <param name="during">What happens while the run is open, after ready: it may record the boot show's end on the
    /// start's timeline, and ask the run to end; null for nothing.</param>
    /// <param name="shutdownAudioError">The browser audio failure the desktop's shutdown finds, when the run had none.</param>
    /// <param name="atShutdown">What happens as the desktop shuts down, before the shutdown's audio failure; null for nothing.</param>
    /// <returns>The fake desktop capability.</returns>
    public static IPlatformDesktop Create(int exit, string? recordingError, string? audioError = null, Action<StartupOnlineSwitch, IRunControl>? during = null, string? shutdownAudioError = null, Action? atShutdown = null) =>
        new FakeDesktop(exit, recordingError, audioError, during, shutdownAudioError, atShutdown);

    /// <summary>
    /// Uses <paramref name="desktop"/> as the layer's desktop, with a transition to Online the desktop's run controls: a
    /// <see cref="StartupOnlineSwitch"/> in the layer, and the source it tells bound as the layer's.
    /// </summary>
    /// <param name="layer">The test's layer.</param>
    /// <param name="desktop">A desktop from <see cref="Create"/>.</param>
    public static void Install(TestLayer layer, IPlatformDesktop desktop)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(desktop);
        var online = new StartupOnlineSwitch();
        layer.Use(desktop);
        layer.Use(online);
        layer.Use(FakeStartupOnline.Create(online));
    }

    /// <summary>
    /// Goes Online through the switch <see cref="Install"/> put in the layer: at once with no <c>during</c>; otherwise
    /// <c>during</c> runs and decides when. Then returns the selected outcome.
    /// </summary>
    /// <inheritdoc />
    public int Run(IApplicationSession application, IStartupTimeline startup)
    {
        ArgumentNullException.ThrowIfNull(startup);
        StartupOnlineSwitch online = ServiceLookup.Get<StartupOnlineSwitch>();
        if (during is null)
        {
            online.GoOnline();
        }
        else
        {
            during(online, ServiceLookup.Get<IRunControl>());
        }

        return exit;
    }

    /// <inheritdoc />
    public string FrameTimeline(long from, TimeSpan length) => "no frame loop: a fake desktop";

    /// <summary>Retains nothing: the fake desktop holds no native resource.</summary>
    /// <inheritdoc />
    public string? Retains(object service) => null;

    /// <summary>Runs <c>atShutdown</c>, then keeps the shutdown's audio failure when the run had none.</summary>
    /// <inheritdoc />
    public int Shutdown()
    {
        atShutdown?.Invoke();
        LastAudioError ??= shutdownAudioError;
        return 0;
    }
}
