// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// The macOS mixer output: a default-output HAL unit opened through DENICE's own AudioToolbox imports
/// (<see cref="IAudioToolbox"/>), which do not go through the CEF framework's redirected entries. Each render cycle
/// renders the registered browser mixer's core on the registered <see cref="CoreAudioCycle"/>.
/// </summary>
internal sealed class MacMixerOutput : IMixerOutput, IAudioRenderTarget
{
    private AudioOutputUnit? _unit;
    private long _cycles;

    /// <summary>
    /// Initializes a new instance of the <see cref="MacMixerOutput"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal MacMixerOutput()
    {
    }

    /// <inheritdoc />
    public void Start(IMixerRender render, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(render);
        ArgumentNullException.ThrowIfNull(clock);
        if (_unit is not null)
        {
            throw new InvalidOperationException("The browser audio output has already started.");
        }

        // Built here, on the starting thread, so Core Audio's real-time thread finds every service its cycles get already
        // answered and takes the lookup's lock-free path from the first cycle on.
        _ = ServiceLookup.Get<CoreAudioCycle>();
        _ = ServiceLookup.Get<ICoreMedia>();
        _ = ServiceLookup.Get<ICoreAudioProbe>();
        _unit = ServiceLookup.Get<IAudioToolbox>().StartOutputUnit(this, MixerCore.SampleRate);
        MixerOutputStart.WaitForFirstCycle(() => Interlocked.Read(ref _cycles), clock);
    }

    /// <inheritdoc />
    public void Stop()
    {
        _unit?.Dispose();
        _unit = null;
    }

    /// <inheritdoc />
    public void Dispose() => Stop();

    /// <inheritdoc />
    void IAudioRenderTarget.Render(AudioRenderTime time, Span<float> left, Span<float> right)
    {
        // Core Audio's real-time thread: the render is the registered browser mixer's core, the one that started this output.
        MixerCore render = ServiceLookup.Get<BrowserMixer>().Core;
        try
        {
            ServiceLookup.Get<CoreAudioCycle>().Render(render, time, left, right);
        }
        catch (Exception error) when (render.Failures.Record(CallbackSites.MixerRender, error))
        {
            // Recorded for the main thread: a managed exception must not cross the Core Audio render callback.
        }

        _ = Interlocked.Increment(ref _cycles);
    }
}
