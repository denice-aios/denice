// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// The macOS mixer output: a default-output HAL unit opened through DENICE's own AudioToolbox imports
/// (<see cref="IAudioToolbox"/>), which do not go through the CEF framework's redirected entries.
/// </summary>
internal sealed class MacMixerOutput : IMixerOutput, IAudioRenderTarget
{
    private readonly CoreAudioCycle _cycle;
    private IMixerRender? _render;
    private AudioOutputUnit? _unit;
    private long _cycles;

    /// <summary>Initializes a new instance of the <see cref="MacMixerOutput"/> class.</summary>
    /// <param name="cycle">Receives each cycle's AudioTimeStamp for the redirected streams.</param>
    internal MacMixerOutput(CoreAudioCycle cycle) => _cycle = cycle;

    /// <inheritdoc />
    public void Start(IMixerRender render, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(render);
        ArgumentNullException.ThrowIfNull(clock);
        if (_unit is not null)
        {
            throw new InvalidOperationException("The browser audio output has already started.");
        }

        _render = render;
        _unit = AudioToolbox.Shared.StartOutputUnit(this, MixerCore.SampleRate);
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
        if (_render is not { } render)
        {
            return;
        }

        try
        {
            _cycle.Render(render, time, left, right);
        }
        catch (Exception error) when (render.Failures.Record(CallbackSites.MixerRender, error))
        {
            // Recorded for the main thread: a managed exception must not cross the Core Audio render callback.
        }

        _ = Interlocked.Increment(ref _cycles);
    }
}
