// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// The macOS mixer output: a default-output HAL unit opened through DENICE's own AudioToolbox imports
/// (<see cref="IAudioToolbox"/>), which do not go through the CEF framework's redirected entries. Each render cycle
/// renders the registered mixer core on the registered <see cref="CoreAudioCycle"/>. It may start again after it stops;
/// stopping a started output writes the audio diagnostics report (a normal run's probe writes nothing).
/// </summary>
internal sealed class MacMixerOutput : IMixerOutput, IAudioRenderTarget
{
    private IDisposable? _unit;
    private long _cycles;
    private long _acceptedFrames;

    /// <summary>
    /// Initializes a new instance of the <see cref="MacMixerOutput"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal MacMixerOutput()
    {
    }

    /// <inheritdoc />
    /// <remarks>The frames returned to Core Audio by callbacks that rendered without a failure.</remarks>
    public long AcceptedFrames => Interlocked.Read(ref _acceptedFrames);

    /// <inheritdoc />
    public void Open(IMixerRender render, TimeProvider clock)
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
        _ = ServiceLookup.Get<IMixer>();
        _ = Interlocked.Exchange(ref _cycles, 0);
        _ = Interlocked.Exchange(ref _acceptedFrames, 0);
        _unit = ServiceLookup.Get<IAudioToolbox>().StartOutputUnit(this, IMixer.SampleRate);
        MixerOutputStart.WaitForFirstCycle(() => Interlocked.Read(ref _cycles), clock);
    }

    /// <inheritdoc />
    public void Close()
    {
        if (_unit is null)
        {
            return;
        }

        _unit.Dispose();
        _unit = null;

        // After CEF shutdown and the unit's last cycle: the diagnostics report covers the whole run.
        ServiceLookup.Get<ICoreAudioProbe>().Report(ServiceLookup.Get<IMixer>());
    }

    /// <inheritdoc />
    public void Dispose() => Close();

    /// <inheritdoc />
    void IAudioRenderTarget.Render(AudioCycleTime time, Span<float> left, Span<float> right)
    {
        // Core Audio's real-time thread: the render is the registered mixer core, the one that started this output.
        IMixer render = ServiceLookup.Get<IMixer>();
        try
        {
            ServiceLookup.Get<CoreAudioCycle>().Render(render, time, left, right);

            // The callback rendered: its frames go back to Core Audio, the output's accepted result.
            _ = Interlocked.Add(ref _acceptedFrames, left.Length);
        }
        catch (Exception error) when (render.RecordFailure(CallbackSites.MixerRender, error))
        {
            // Recorded for the main thread: a managed exception must not cross the Core Audio render callback.
        }

        _ = Interlocked.Increment(ref _cycles);
    }
}
