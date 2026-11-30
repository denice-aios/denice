// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Desktop.Browser;
using Denice.TestHelpers;

namespace Denice.CrossPlatform.Tests;

/// <summary>Shared harness for driving the browser audio mixer without an output device.</summary>
internal static partial class MixerHarness
{
    /// <summary>A stream format the fake sink received.</summary>
    /// <param name="Channels">The channel count.</param>
    /// <param name="Rate">The sample rate.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct AudioFormat(int Channels, int Rate);

    /// <summary>What the fake sink received.</summary>
    internal sealed class SinkLog
    {
        internal AudioFormat Format { get; set; }

        internal List<float[]> Packets { get; } = [];

        /// <summary>Gets each packet's presentation time in milliseconds on the host clock, in the same order as <see cref="Packets"/>.</summary>
        internal List<long> PacketTimes { get; } = [];

        /// <summary>Gets the right channel of each packet, in the same order as <see cref="Packets"/>.</summary>
        internal List<float[]> RightPackets { get; } = [];

        internal List<long> PacketSpeech { get; } = [];

        internal List<string> Errors { get; } = [];

        internal bool Stopped { get; set; }

        /// <summary>Gets the sink and driver events in arrival order, each with its host time in milliseconds since the
        /// clock was set, so a capture error can be placed against the case end, the close and the last packet.</summary>
        internal List<KeyValuePair<string, double>> Timeline { get; } = [];

        /// <summary>Gets or sets the packet count when the driver requested the browser close; null before.</summary>
        internal int? PacketsAtCloseRequest { get; set; }

        /// <summary>Gets the packet count when each error arrived, in the order of <see cref="Errors"/>.</summary>
        internal List<int> PacketsAtError { get; } = [];

        /// <summary>Gets whether each error arrived after the close request, in the order of <see cref="Errors"/>.</summary>
        internal List<bool> ErrorAfterCloseRequest { get; } = [];

        /// <summary>Gets or sets the host clock the timeline reads; until it is set, nothing is recorded.</summary>
        internal Func<double>? Now { get; set; }

        /// <summary>Gets or sets where the mixer's speech position is read from when a packet arrives.</summary>
        internal Func<long> SpeechProgress { get; set; } = () => 0;

        /// <summary>Records one event on the timeline.</summary>
        /// <param name="name">The event.</param>
        internal void Mark(string name)
        {
            if (Now is not null)
            {
                lock (Timeline)
                {
                    Timeline.Add(new KeyValuePair<string, double>(name, Now()));
                }
            }
        }

        /// <summary>Finds runs of sounding packets during which no speech was mixed: the page's tones, with their pitch.</summary>
        /// <returns>The tones in order.</returns>
        internal IReadOnlyList<Tone> Tones()
        {
            var tones = new List<Tone>();
            int index = 0;
            while (index < Packets.Count)
            {
                if (Peak(Packets[index]) < 0.05f)
                {
                    index++;
                    continue;
                }

                int first = index;
                while (index < Packets.Count && Peak(Packets[index]) >= 0.01f && PacketSpeech[index] == PacketSpeech[first])
                {
                    index++;
                }

                float[] run = [.. Packets.Skip(first).Take(index - first).SelectMany(packet => packet)];
                if (run.Length >= 4800 && PacketSpeech[Math.Min(index, Packets.Count - 1)] == PacketSpeech[first])
                {
                    tones.Add(new Tone(Crossings(run) / 2.0 * 48000 / run.Length, PacketSpeech[first]));
                }
            }

            return tones;
        }

        private static float Peak(float[] samples) => samples.Max(Math.Abs);

        /// <summary>
        /// Counts the run's zero crossings with hysteresis: a crossing is a move from above +0.01 to below -0.01 or back, the
        /// level below which a packet is quiet. Near-zero sign flips are not crossings: a stream's short dropout inside a tone
        /// (CI 46501666173, osx-x64: 4 ms of Chromium's render callback returning silence) leaves the rate converter's
        /// ringing at its edges, whose tiny alternating samples would otherwise count as dozens of crossings and raise an
        /// 880 Hz tone to 1117 Hz.
        /// </summary>
        /// <param name="run">The run's left-channel samples.</param>
        /// <returns>The crossings.</returns>
        private static int Crossings(float[] run)
        {
            int crossings = 0;
            int side = 0;
            foreach (float sample in run)
            {
                if (Math.Abs(sample) <= 0.01f)
                {
                    continue;
                }

                int now = Math.Sign(sample);
                if (now != side)
                {
                    crossings += side != 0 ? 1 : 0;
                    side = now;
                }
            }

            return crossings;
        }

        /// <summary>A tone heard by the mixer.</summary>
        /// <param name="Hertz">Its pitch from zero crossings.</param>
        /// <param name="SpeechFramesBefore">Speech frames mixed before it started.</param>
        [StructLayout(LayoutKind.Auto)]
        internal readonly record struct Tone(double Hertz, long SpeechFramesBefore);
    }

    /// <summary>Records what the browser audio sink receives; the browser reaches it through <see cref="DelegatingAudioSink"/>.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "The mixer's render entry point and Chromium's callbacks take unmanaged Core Audio structures.")]
    internal sealed class LoggingSink
    {
        private readonly SinkLog _log;

        private LoggingSink(SinkLog log) => _log = log;

        public void OnAudioStarted(int channels, int sampleRate)
        {
            _log.Format = new AudioFormat(channels, sampleRate);
            _log.Mark($"audio started ({channels} ch, {sampleRate} Hz)");
        }

        public void OnAudioPacket(ReadOnlySpan<float> planarSamples, int frames, long pts)
        {
            _log.Packets.Add(planarSamples[..frames].ToArray());
            _log.PacketTimes.Add(pts);
            _log.RightPackets.Add(planarSamples.Slice(frames, frames).ToArray());
            _log.PacketSpeech.Add(_log.SpeechProgress());
            if (_log.Packets.Count == 1)
            {
                _log.Mark($"first packet (pts {pts} ms, {frames} frames)");
            }
        }

        public void OnAudioStopped()
        {
            _log.Mark($"audio stopped after {_log.Packets.Count} packets, {_log.Packets.Sum(packet => (long)packet.Length)} frames, last pts {(_log.PacketTimes.Count > 0 ? _log.PacketTimes[^1] : 0)} ms");
            _log.Stopped = true;
        }

        public void OnAudioError(string message)
        {
            _log.Mark($"audio error \"{message}\" after {_log.Packets.Count} packets, last pts {(_log.PacketTimes.Count > 0 ? _log.PacketTimes[^1] : 0)} ms");
            _log.PacketsAtError.Add(_log.Packets.Count);
            _log.ErrorAfterCloseRequest.Add(_log.PacketsAtCloseRequest is not null);
            _log.Errors.Add(message);
        }

        /// <summary>Creates the shared delegating audio sink over a logger that records what it receives.</summary>
        /// <param name="log">Where it records.</param>
        /// <returns>The audio sink.</returns>
        internal static IPlatformBrowserAudioSink Create(SinkLog log)
        {
            var logger = new LoggingSink(log);
            return DelegatingAudioSink.Create(logger.OnAudioStarted, logger.OnAudioPacket, logger.OnAudioStopped, logger.OnAudioError);
        }
    }
}
