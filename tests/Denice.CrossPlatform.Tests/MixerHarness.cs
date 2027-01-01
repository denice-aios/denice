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
        /// <summary>The level at or below which a sample, and a packet whose peak it is, is quiet.</summary>
        private const float Quiet = 0.01f;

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

        /// <summary>
        /// Finds runs of sounding packets during which no speech was mixed and at least 4800 samples sound: the page's
        /// tones, each with its pitch, its length, whether it ended before the close, and the quiet stretches inside it.
        /// </summary>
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
                while (index < Packets.Count && Peak(Packets[index]) >= Quiet && PacketSpeech[index] == PacketSpeech[first])
                {
                    index++;
                }

                float[] run = [.. Packets.Skip(first).Take(index - first).SelectMany(packet => packet)];
                if (run.Length >= 4800 && PacketSpeech[Math.Min(index, Packets.Count - 1)] == PacketSpeech[first])
                {
                    // Ended: the packet after the run is quiet, and it arrived before the driver requested the close, so
                    // the tone stopped by itself; a run cut off by the close, or by the end of what was received, did not.
                    bool ended = index < Packets.Count && Peak(Packets[index]) < Quiet && (PacketsAtCloseRequest is not { } close || index < close);
                    Tone tone = Measure(run, PacketSpeech[first], ended);
                    if (tone.Sounding >= 4800)
                    {
                        tones.Add(tone);
                    }
                }
            }

            return tones;
        }

        private static float Peak(float[] samples) => samples.Max(Math.Abs);

        /// <summary>
        /// Measures a run: its pitch from its zero crossings over its sounding samples, the run less its quiet stretches, so
        /// a dropout or the silence after a cut adds no length without crossings, while a wrong pitch anywhere in the run
        /// still moves the average; and the quiet stretches themselves, each longer than the run's own half period (its
        /// samples per crossing), which no sounding part of a tone is.
        /// </summary>
        /// <param name="run">The run's left-channel samples.</param>
        /// <param name="speechFramesBefore">Speech frames mixed before it started.</param>
        /// <param name="ended">Whether it ended before the close.</param>
        /// <returns>The tone.</returns>
        private static Tone Measure(float[] run, long speechFramesBefore, bool ended)
        {
            int crossings = Crossings(run);
            List<Interruption> quiet = QuietStretches(run, crossings == 0 ? run.Length : (double)run.Length / crossings);
            var tone = new Tone(0, speechFramesBefore, run.Length, ended, quiet);
            return tone with { Hertz = crossings / 2.0 * 48000 / tone.Sounding };
        }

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
                if (Math.Abs(sample) <= Quiet)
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

        /// <summary>The run's stretches of quiet samples (at most 0.01) longer than its half period.</summary>
        /// <param name="run">The run's left-channel samples.</param>
        /// <param name="halfPeriod">The tone's half period, in samples.</param>
        /// <returns>Each stretch, in order.</returns>
        private static List<Interruption> QuietStretches(float[] run, double halfPeriod)
        {
            var stretches = new List<Interruption>();
            int start = -1;
            for (int sample = 0; sample <= run.Length; sample++)
            {
                bool quiet = sample < run.Length && Math.Abs(run[sample]) <= Quiet;
                if (quiet && start < 0)
                {
                    start = sample;
                }
                else if (!quiet && start >= 0)
                {
                    if (sample - start > halfPeriod)
                    {
                        stretches.Add(new Interruption(start, sample - start));
                    }

                    start = -1;
                }
            }

            return stretches;
        }

        /// <summary>A tone heard by the mixer.</summary>
        /// <param name="Hertz">Its pitch from its zero crossings over its sounding samples.</param>
        /// <param name="SpeechFramesBefore">Speech frames mixed before it started.</param>
        /// <param name="Samples">Its run's length in samples, quiet stretches included.</param>
        /// <param name="Ended">Whether it stopped by itself before the close: a quiet packet followed it before the close request.</param>
        /// <param name="Interruptions">Its quiet stretches longer than its half period: not counted as sounding, and otherwise reported, not judged.</param>
        [StructLayout(LayoutKind.Auto)]
        internal readonly record struct Tone(double Hertz, long SpeechFramesBefore, int Samples, bool Ended, IReadOnlyList<Interruption> Interruptions)
        {
            /// <summary>Gets its sounding samples: its run less its quiet stretches.</summary>
            internal int Sounding => Samples - Interruptions.Sum(stretch => stretch.Samples);
        }

        /// <summary>A quiet stretch inside a tone.</summary>
        /// <param name="StartSample">Its first sample, from the tone's start.</param>
        /// <param name="Samples">Its length in samples.</param>
        [StructLayout(LayoutKind.Auto)]
        internal readonly record struct Interruption(int StartSample, int Samples);
    }

    /// <summary>Records what the browser audio sink receives; the browser reaches it through <see cref="DelegatingAudioSink"/>.</summary>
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
