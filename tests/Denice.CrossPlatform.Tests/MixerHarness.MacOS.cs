// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Browser;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Tests;

/// <summary>The macOS half of the mixer harness: Core Audio render cycles for the macOS mixer's render entry point.</summary>
internal static partial class MixerHarness
{
    /// <summary>
    /// The I/O buffer a macOS output device runs at by default: 512 frames, about 10.7 ms at 48 kHz, the buffer frame size
    /// (kAudioDevicePropertyBufferFrameSize) Core Audio gives an output device unless a client asks for another.
    /// </summary>
    internal const int CoreAudioBufferFrames = 512;

    /// <summary>A managed stand-in for a Chromium render callback: it fills the first channels of the buffers.</summary>
    /// <param name="time">The time the callback is given.</param>
    /// <param name="buffers">The buffers to fill.</param>
    /// <param name="channels">The channels to fill.</param>
    /// <param name="frames">The frames to fill.</param>
    /// <returns>The OSStatus.</returns>
    internal delegate int RenderFunction(AudioRenderTime time, RenderBufferList buffers, int channels, int frames);

    /// <summary>
    /// Creates a mixer output that pulls the macOS mixer like the default output device, through the Core Audio cycle the
    /// redirected Chromium streams read, one Core Audio default I/O buffer per cycle (<see cref="CoreAudioBufferFrames"/>), at
    /// real-time pace and stamped with the host and sample time, without reaching any device.
    /// </summary>
    /// <param name="cycle">The mixer's Core Audio cycle.</param>
    /// <returns>The silent output.</returns>
    internal static FakeMixerOutput SilentCoreAudioOutput(CoreAudioCycle cycle) =>
        new(renderCycle: (render, left, right, hostNanoseconds, sampleTime) => RenderBuffers.Render(cycle, render, left, right, hostNanoseconds, sampleTime), bufferFrames: CoreAudioBufferFrames);

    /// <summary>A fake Chromium stream source, pulled exactly as the redirection pulls Chromium's render callback.</summary>
    /// <param name="render">What one pull does.</param>
    internal sealed class RenderSource(RenderFunction render) : IAudioRenderSource
    {
        /// <inheritdoc />
        public int Render(AudioRenderTime time, RenderBufferList buffers, int channels, int frames) => render(time, buffers, channels, frames);
    }

    /// <summary>The output channels of one Core Audio render cycle, as the mixer's output unit hands them over.</summary>
    internal sealed class RenderBuffers
    {
        internal RenderBuffers(int frames)
        {
            Left = new float[frames];
            Right = new float[frames];
        }

        internal float[] Left { get; }

        internal float[] Right { get; }

        /// <summary>
        /// Renders one cycle through a Core Audio cycle into the given channels, with a time whose host time is the cycle's
        /// output time and whose sample time is its first frame on the device's sample timeline, as a stamp with both valid.
        /// </summary>
        /// <param name="cycle">The mixer's Core Audio cycle.</param>
        /// <param name="render">The mixer.</param>
        /// <param name="left">The left channel; its length is the cycle's frames.</param>
        /// <param name="right">The right channel.</param>
        /// <param name="hostNanoseconds">The cycle's output time on the host clock.</param>
        /// <param name="sampleTime">The cycle's first frame on the device's sample timeline.</param>
        internal static void Render(CoreAudioCycle cycle, IMixerRender render, float[] left, float[] right, long hostNanoseconds, long sampleTime)
        {
            // The host time is in host ticks; one host-time conversion of a known tick count gives the ratio back.
            double nanosecondsPerTick = CoreMedia.Shared.HostTimeToNanoseconds(1_000_000_000) / 1e9;
            cycle.Render(render, new AudioRenderTime(0, sampleTime, (ulong)(hostNanoseconds / nanosecondsPerTick)), left, right);
        }

        /// <summary>Renders one cycle through a Core Audio cycle into <see cref="Left"/> and <see cref="Right"/>, as the mixer's output unit does.</summary>
        /// <param name="cycle">The mixer's Core Audio cycle.</param>
        /// <param name="render">The mixer core.</param>
        internal void Render(CoreAudioCycle cycle, IMixerRender render) => cycle.Render(render, default, Left, Right);
    }
}
