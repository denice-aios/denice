// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.MacOS.Browser;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop.Audio;
using Denice.TestHelpers;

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
    internal delegate int RenderFunction(AudioCycleTime time, RenderBufferList buffers, int channels, int frames);

    /// <summary>
    /// Creates a mixer output that pulls the macOS mixer like the default output device, through the registered Core Audio
    /// cycle the redirected Chromium streams read, one Core Audio default I/O buffer per cycle
    /// (<see cref="CoreAudioBufferFrames"/>), at real-time pace and stamped with the host and sample time, without reaching
    /// any device.
    /// </summary>
    /// <returns>The silent output.</returns>
    internal static FakeMixerOutput SilentCoreAudioOutput() =>
        new(renderCycle: RenderBuffers.Render, bufferFrames: CoreAudioBufferFrames);

    /// <summary>
    /// Begins a layer over production for the macOS mixer: its own Core Audio cycle (the production one is process-wide),
    /// and the audio toolbox wrapped so a stream whose callback is one of the given fake Chromium streams is pulled through
    /// its render function.
    /// </summary>
    /// <param name="streams">The fake Chromium streams.</param>
    /// <returns>The layer.</returns>
    internal static TestLayer BeginCoreAudio(FakeChromiumStreams streams) =>
        TestLookup.Begin(Unfaked.Production)
            .Shared(_ => new CoreAudioCycle())
            .Wrap<IAudioToolbox>(real => new StreamToolbox(real, streams));

    /// <summary>
    /// Fake Chromium streams: each stream's render callback is a managed function, named by a callback handle equal to the
    /// stream's unit, which the wrapped audio toolbox (<see cref="BeginCoreAudio"/>) calls exactly as the redirection calls
    /// Chromium's.
    /// </summary>
    internal sealed class FakeChromiumStreams
    {
        private readonly ConcurrentDictionary<Handle, RenderFunction> _renders = new();

        /// <summary>Gives a stream a fake Chromium render callback, or none.</summary>
        /// <param name="stream">The stream.</param>
        /// <param name="render">What one pull does, or null for a stream Chromium has not given a callback yet.</param>
        internal void Connect(RedirectedStream stream, RenderFunction? render)
        {
            if (render is null)
            {
                stream.Callback = null;
                return;
            }

            _renders[stream.Unit] = render;
            stream.Callback = stream.Unit;
        }

        /// <summary>Finds the render function behind a callback.</summary>
        internal bool TryFind(Handle callback, out RenderFunction render) => _renders.TryGetValue(callback, out render!);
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
        /// Renders one cycle through the registered Core Audio cycle into the given channels, with a time whose host time is
        /// the cycle's output time and whose sample time is its first frame on the device's sample timeline, as a stamp with
        /// both valid.
        /// </summary>
        /// <param name="render">The mixer.</param>
        /// <param name="left">The left channel; its length is the cycle's frames.</param>
        /// <param name="right">The right channel.</param>
        /// <param name="hostNanoseconds">The cycle's output time on the host clock.</param>
        /// <param name="sampleTime">The cycle's first frame on the device's sample timeline.</param>
        internal static void Render(IMixerRender render, float[] left, float[] right, long hostNanoseconds, long sampleTime)
        {
            // The host time is in host ticks; one host-time conversion of a known tick count gives the ratio back. The Core
            // Audio cycle renders the mixer itself, as the macOS mixer output does, so the render the fake output was opened
            // with is that mixer.
            double nanosecondsPerTick = ServiceLookup.Get<ICoreMedia>().HostTimeToNanoseconds(1_000_000_000) / 1e9;
            ServiceLookup.Get<CoreAudioCycle>().Render((IMixer)render, new AudioCycleTime(sampleTime, (ulong)(hostNanoseconds / nanosecondsPerTick)), left, right);
        }

        /// <summary>Renders one cycle through the registered Core Audio cycle into <see cref="Left"/> and <see cref="Right"/>, as the mixer's output unit does.</summary>
        /// <param name="render">The mixer core.</param>
        internal void Render(IMixer render) => ServiceLookup.Get<CoreAudioCycle>().Render(render, default, Left, Right);
    }

    /// <summary>The real audio toolbox, except that a fake Chromium stream's callback runs its managed render function.</summary>
    private sealed class StreamToolbox(IAudioToolbox real, FakeChromiumStreams streams) : IAudioToolbox
    {
        public IDisposable StartOutputUnit(IAudioRenderTarget target, double sampleRate) => real.StartOutputUnit(target, sampleRate);

        public IReadOnlyList<ReboundImport> RedirectOutputUnits(string imageSuffix, IAudioUnitHookTarget target) =>
            real.RedirectOutputUnits(imageSuffix, target);

        public int Render(Handle callback, AudioCycleTime time, RenderBufferList buffers, int channels, int frames) =>
            streams.TryFind(callback, out RenderFunction render) ? render(time, buffers, channels, frames) : real.Render(callback, time, buffers, channels, frames);

        public int CreateConverter(double sourceRate, double destinationRate, IAudioConverterSource source, out OpenedConverter? converter) =>
            real.CreateConverter(sourceRate, destinationRate, source, out converter);

        public int Convert(Handle converter, RenderBufferList output, int frames, out int produced) =>
            real.Convert(converter, output, frames, out produced);

        public void ResetConverter(Handle converter) => real.ResetConverter(converter);

        public void DisposeConverter(Handle converter) => real.DisposeConverter(converter);
    }
}
