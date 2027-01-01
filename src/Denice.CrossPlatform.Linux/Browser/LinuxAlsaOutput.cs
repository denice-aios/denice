// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop;
using Denice.Desktop.Audio;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// The ALSA device path of the Linux mixer output (<see cref="LinuxMixerOutput"/>), when no PulseAudio-compatible server is reachable: one 48 kHz float stereo playback PCM on the
/// ALSA "default" device, through DENICE's own libasound imports (not libcef.so's redirected slots). A writer thread
/// renders one 240-frame cycle at a time and blocks in snd_pcm_writei, which paces it at the device's rate. A device that
/// never blocks (the ALSA null or file plugin with no sound card) would let the writer run unpaced, so the writer also
/// waits on the clock whenever it is more than <see cref="AheadLimitFrames"/> ahead of real time.
/// </summary>
internal sealed class LinuxAlsaOutput : IDisposable
{
    private const int Frames = 240;
    private const int FloatLittleEndian = 14;
    private const int Interleaved = 3;

    /// <summary>The frames the writer may run ahead of real time before it waits: two cycles.</summary>
    private const int AheadLimitFrames = 2 * Frames;
    private readonly float[] _left = new float[Frames];
    private readonly float[] _right = new float[Frames];
    private readonly float[] _interleaved = new float[Frames * 2];
    private Handle? _pcm;
    private Thread? _writer;
    private volatile bool _stopping;
    private long _cycles;
    private long _errors;
    private long _acceptedFrames;
    private bool _writeFailureReported;
    private long _paced;

    /// <summary>Gets the cycles written so far.</summary>
    internal long Cycles => Interlocked.Read(ref _cycles);

    /// <summary>Gets the frames the device took in whole-cycle writes since the output started.</summary>
    internal long AcceptedFrames => Interlocked.Read(ref _acceptedFrames);

    /// <summary>Stops the writer thread and closes the device (<see cref="Stop"/>).</summary>
    public void Dispose() => Stop();

    /// <summary>Opens the default device and starts the writer thread, which renders the mixer on the clock.</summary>
    /// <param name="render">The mixer core.</param>
    /// <param name="clock">The run's clock.</param>
    internal void Start(IMixerRender render, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(render);
        ArgumentNullException.ThrowIfNull(clock);
        if (_pcm is not null)
        {
            throw new InvalidOperationException("The browser audio output has already started.");
        }

        if (ServiceLookup.Get<IAlsaPcm>().OpenPlayback("default", out Handle? pcm) < 0 || pcm is null)
        {
            throw new InvalidOperationException("DENICE could not open the ALSA default device.");
        }

        _pcm = pcm;
        if (ServiceLookup.Get<IAlsaPcm>().SetParams(pcm, FloatLittleEndian, Interleaved, 2, IMixer.SampleRate, true, 20_000) < 0)
        {
            Stop();
            throw new InvalidOperationException("The ALSA default device refused 48 kHz float stereo.");
        }

        _stopping = false;
        _writer = new Thread(() => Run(render, clock)) { IsBackground = true, Name = "DENICE ALSA mixer output" };
        _writer.Start();
        MixerOutputStart.WaitForFirstCycle(() => Cycles, clock);
        ServiceLookup.Get<IAudioTrace>().Note("DENICE mixer output: ALSA playback PCM on default, 48 kHz float stereo");
    }

    /// <summary>Stops the writer thread and closes the device; does nothing when it is not open.</summary>
    internal void Stop()
    {
        _stopping = true;
        _writer?.Join();
        _writer = null;
        if (_pcm is not { } pcm)
        {
            return;
        }

        _ = ServiceLookup.Get<IAlsaPcm>().Drop(pcm);
        _ = ServiceLookup.Get<IAlsaPcm>().Close(pcm);
        _pcm = null;
        ServiceLookup.Get<IAudioTrace>().Note($"DENICE ALSA output stopped after {Cycles} cycles, {Interlocked.Read(ref _errors)} write errors, {Interlocked.Read(ref _paced)} clock waits");
    }

    private void Run(IMixerRender render, TimeProvider clock)
    {
        Handle pcm = _pcm ?? throw new InvalidOperationException("The browser audio output is not open.");
        long started = clock.GetTimestamp();

        // Each cycle is stamped where it falls in the frames written, not when it was rendered: the pacing renders cycles
        // back to back, so their render times coincide while their frames follow one another. A failed write the device
        // recovered from is a real break, so the sequence starts again at that moment.
        long origin = FrameClock.Nanoseconds(started, clock.TimestampFrequency);
        while (!_stopping)
        {
            PaceAgainstClock(clock, started);
            long host = origin + FrameClock.Nanoseconds(Interlocked.Read(ref _cycles) * Frames, IMixer.SampleRate);
            render.RenderCycle(_left, _right, host);
            for (int frame = 0; frame < Frames; frame++)
            {
                _interleaved[2 * frame] = _left[frame];
                _interleaved[(2 * frame) + 1] = _right[frame];
            }

            long written = ServiceLookup.Get<IAlsaPcm>().WriteInterleaved(pcm, _interleaved, 2);
            if (written < 0)
            {
                _ = Interlocked.Increment(ref _errors);
                if (!_writeFailureReported)
                {
                    // A refused write is a confirmed output failure whether or not the device recovers: the cycle's frames
                    // were never played. Recorded once for each outage, before the recovery, which stays as it was.
                    _writeFailureReported = true;
                    _ = ServiceLookup.Get<IMixer>().RecordFailure(CallbackSites.MixerRender, new AudioDeviceException($"The ALSA default device refused a write ({written})."));
                }

                _ = ServiceLookup.Get<IAlsaPcm>().Recover(pcm, (int)written);

                origin = FrameClock.Nanoseconds(clock.GetTimestamp(), clock.TimestampFrequency) - FrameClock.Nanoseconds((Interlocked.Read(ref _cycles) + 1) * Frames, IMixer.SampleRate);
            }
            else if (written == Frames)
            {
                // The device took the whole cycle: the output's accepted result, and the end of any outage, so the next
                // refused or short write is reported again.
                _ = Interlocked.Add(ref _acceptedFrames, Frames);
                _writeFailureReported = false;
            }
            else if (!_writeFailureReported)
            {
                // A short write discards the rest of the cycle's frames, which are never written again: a confirmed output
                // loss, recorded once for each outage like a refused write. Nothing is retried.
                _writeFailureReported = true;
                _ = ServiceLookup.Get<IMixer>().RecordFailure(CallbackSites.MixerRender, new AudioDeviceException($"The ALSA default device took {written} of {Frames} frames; the rest of the cycle was not played."));
            }

            _ = Interlocked.Increment(ref _cycles);
        }
    }

    /// <summary>Waits while the frames written so far are more than two cycles ahead of the clock.</summary>
    private void PaceAgainstClock(TimeProvider clock, long started)
    {
        long ahead = AlsaPacing.FramesAhead(Interlocked.Read(ref _cycles) * Frames, clock.GetElapsedTime(started), IMixer.SampleRate);
        if (ahead > AheadLimitFrames)
        {
            _ = Interlocked.Increment(ref _paced);
            Task.Delay(TimeSpan.FromSeconds((double)(ahead - Frames) / IMixer.SampleRate), clock).GetAwaiter().GetResult();
        }
    }
}
