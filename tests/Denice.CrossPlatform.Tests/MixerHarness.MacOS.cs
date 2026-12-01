// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Browser;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Tests;

/// <summary>The macOS half of the mixer harness: Core Audio render structures for the macOS mixer's render entry point.</summary>
internal static partial class MixerHarness
{
    /// <summary>
    /// The I/O buffer a macOS output device runs at by default: 512 frames, about 10.7 ms at 48 kHz, the buffer frame size
    /// (kAudioDevicePropertyBufferFrameSize) Core Audio gives an output device unless a client asks for another.
    /// </summary>
    internal const int CoreAudioBufferFrames = 512;

    /// <summary>
    /// Creates a mixer output that pulls the macOS mixer like the default output device, through the Core Audio cycle the
    /// redirected Chromium streams read, one Core Audio default I/O buffer per cycle (<see cref="CoreAudioBufferFrames"/>), at
    /// real-time pace and stamped with the host and sample time, without reaching any device.
    /// </summary>
    /// <param name="cycle">The mixer's Core Audio cycle.</param>
    /// <returns>The silent output.</returns>
    internal static FakeMixerOutput SilentCoreAudioOutput(CoreAudioCycle cycle)
    {
        var buffers = new RenderBuffers(CoreAudioBufferFrames);
        return new FakeMixerOutput(renderCycle: (render, left, right, hostNanoseconds, sampleTime) => buffers.Render(cycle, render, left, right, hostNanoseconds, sampleTime), bufferFrames: CoreAudioBufferFrames);
    }

    /// <summary>Pinned Core Audio structures for one render cycle.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "The mixer's render entry point and Chromium's callbacks take unmanaged Core Audio structures.")]
    internal sealed unsafe class RenderBuffers
    {
        // kAudioTimeStampSampleTimeValid | kAudioTimeStampHostTimeValid: the stamp's mSampleTime and mHostTime are set.
        private const uint SampleAndHostTimeValid = 1 | 2;
        private readonly byte[] _timestamp = GC.AllocateArray<byte>(64, pinned: true);
        private readonly byte[] _bufferList = GC.AllocateArray<byte>(8 + (16 * 2), pinned: true);

        internal RenderBuffers(int frames)
        {
            Left = GC.AllocateArray<float>(frames, pinned: true);
            Right = GC.AllocateArray<float>(frames, pinned: true);
            fixed (byte* list = _bufferList)
            {
                *(int*)list = 2;
                for (int channel = 0; channel < 2; channel++)
                {
                    byte* buffer = list + 8 + (16 * channel);
                    *(int*)buffer = 1;
                    *(int*)(buffer + 4) = frames * sizeof(float);
                    fixed (float* samples = channel == 0 ? Left : Right)
                    {
                        *(nint*)(buffer + 8) = (nint)samples;
                    }
                }
            }
        }

        internal float[] Left { get; }

        internal float[] Right { get; }

        /// <summary>
        /// Renders one cycle through a Core Audio cycle into the given channels, with an AudioTimeStamp whose host time is
        /// the cycle's output time and whose sample time is its first frame on the device's sample timeline.
        /// </summary>
        /// <param name="cycle">The mixer's Core Audio cycle.</param>
        /// <param name="render">The mixer.</param>
        /// <param name="left">The left channel; its length is the cycle's frames.</param>
        /// <param name="right">The right channel.</param>
        /// <param name="hostNanoseconds">The cycle's output time on the host clock.</param>
        /// <param name="sampleTime">The cycle's first frame on the device's sample timeline.</param>
        internal void Render(CoreAudioCycle cycle, IMixerRender render, float[] left, float[] right, long hostNanoseconds, long sampleTime)
        {
            // mHostTime is in host ticks; one host-time conversion of a known tick count gives the ratio back.
            double nanosecondsPerTick = CoreMedia.Shared.HostTimeToNanoseconds(1_000_000_000) / 1e9;
            fixed (byte* timestamp = _timestamp)
            {
                fixed (byte* list = _bufferList)
                {
                    fixed (float* leftSamples = left)
                    {
                        fixed (float* rightSamples = right)
                        {
                            *(double*)timestamp = sampleTime;
                            *(ulong*)(timestamp + 8) = (ulong)(hostNanoseconds / nanosecondsPerTick);
                            *(uint*)(timestamp + 56) = SampleAndHostTimeValid;
                            *(nint*)(list + 8 + 8) = (nint)leftSamples;
                            *(nint*)(list + 8 + 16 + 8) = (nint)rightSamples;
                            cycle.Render(render, (nint)timestamp, left.Length, (nint)list);
                        }
                    }
                }
            }
        }

        /// <summary>Renders one cycle through a Core Audio cycle into <see cref="Left"/> and <see cref="Right"/>, as the mixer's output unit does.</summary>
        /// <param name="cycle">The mixer's Core Audio cycle.</param>
        /// <param name="render">The mixer core.</param>
        internal void Render(CoreAudioCycle cycle, IMixerRender render)
        {
            fixed (byte* timestamp = _timestamp)
            {
                fixed (byte* list = _bufferList)
                {
                    cycle.Render(render, (nint)timestamp, Left.Length, (nint)list);
                }
            }
        }
    }
}
