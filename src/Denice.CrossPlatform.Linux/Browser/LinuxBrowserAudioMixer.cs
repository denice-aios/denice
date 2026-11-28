// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Browser;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// The Linux browser mixer: the OS-agnostic <see cref="MixerCore"/> played by DENICE's own output, a
/// <see cref="LinuxPulseOutput"/> when a PulseAudio-compatible server answers and a <see cref="LinuxAlsaOutput"/> on the
/// ALSA default device otherwise. Every redirected Chromium stream is a source of the core, and the same mixed samples are
/// handed to the browser's audio sink on the main thread, so playback and recording carry identical audio. The desktop
/// starts it before the browser and disposes it only after CEF shutdown.
/// </summary>
internal sealed class LinuxBrowserAudioMixer : IDisposable
{
    private readonly Func<TimeProvider, IMixerOutput?> _serverOutput;
    private readonly Func<IMixerOutput> _deviceOutput;
    private IMixerOutput? _output;

    private LinuxBrowserAudioMixer(Func<TimeProvider, IMixerOutput?> serverOutput, Func<IMixerOutput> deviceOutput)
    {
        _serverOutput = serverOutput;
        _deviceOutput = deviceOutput;
    }

    /// <summary>Gets the mixer core every redirected stream joins.</summary>
    internal MixerCore Core { get; } = new();

    /// <summary>Gets a value indicating whether the output has started.</summary>
    internal bool IsStarted => _output is not null;

    /// <summary>Gets the started output's type name, or null before <see cref="Start"/>.</summary>
    internal string? OutputName => _output?.GetType().Name;

    /// <summary>Stops and releases the output; call only after CEF shutdown, when no Chromium stream can call the mixer.</summary>
    public void Dispose()
    {
        _output?.Dispose();
        _output = null;
    }

    /// <summary>Creates a stopped mixer whose output is selected at <see cref="Start"/>.</summary>
    /// <returns>The mixer.</returns>
    internal static LinuxBrowserAudioMixer Create() => Create(
        clock => PulseConnection.TryOpen("DENICE browser audio", clock) is { } server ? new LinuxPulseOutput(server) : null,
        () => new LinuxAlsaOutput());

    /// <summary>Creates a stopped mixer with the given output choices.</summary>
    /// <param name="serverOutput">Returns an output on the PulseAudio-compatible server, or null when none answers.</param>
    /// <param name="deviceOutput">Returns the output used when no server answers.</param>
    /// <returns>The mixer.</returns>
    internal static LinuxBrowserAudioMixer Create(Func<TimeProvider, IMixerOutput?> serverOutput, Func<IMixerOutput> deviceOutput)
    {
        ArgumentNullException.ThrowIfNull(serverOutput);
        ArgumentNullException.ThrowIfNull(deviceOutput);
        return new(serverOutput, deviceOutput);
    }

    /// <summary>
    /// Selects the output and returns only after its first render cycle; an output that cannot start throws, and the run
    /// fails before the browser starts.
    /// </summary>
    /// <param name="clock">The injected clock for bounded waits.</param>
    internal void Start(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (_output is not null)
        {
            throw new InvalidOperationException("The browser audio output has already started.");
        }

        Core.UseClock(clock);
        IMixerOutput output = _serverOutput(clock) ?? _deviceOutput();
        try
        {
            output.Start(Core, clock);
        }
        catch
        {
            output.Dispose();
            throw;
        }

        _output = output;
    }
}
