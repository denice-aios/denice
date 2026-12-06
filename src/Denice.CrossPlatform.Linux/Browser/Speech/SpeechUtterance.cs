// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// One utterance of page speech: the engine's output, which it converts its samples to the mixer rate and queues them as
/// <see cref="BlockFrames"/>-frame speech blocks, and the utterance's events, each released once the mix has reached it.
/// Positions are mixer frames counted from <see cref="Base"/>, the speech queue's position when the utterance began; the
/// speech queue counts a frame done once it is mixed or discarded, so an event is due once the done count passes it. Every
/// member runs under the bridge's lock, which the sink takes itself because the engine may call it from any thread.
/// </summary>
internal sealed class SpeechUtterance
{
    /// <summary>The frames of each queued speech block: a hold takes effect at the next block boundary, so within 10 ms.</summary>
    internal const int BlockFrames = 480;

    private const float ShortScale = 32768f;

    private readonly Lock _gate;
    private readonly List<Marker> _markers = [];
    private readonly Queue<SpeechEvent> _outbox = new();
    private LinearResampler? _resampler;
    private int _rate;
    private long _queued;
    private int _nextMarker;
    private int _charIndex;
    private bool _started;
    private bool _ended;
    private bool _endSent;
    private bool _errorSent;
    private bool _held;
    private bool _pauseSent;
    private long _settleDone = -1;
    private long _settleCycles;
    private double _settleSeen;
    private double _holdRequested;

    /// <summary>Initializes a new instance of the <see cref="SpeechUtterance"/> class.</summary>
    /// <param name="id">The extension's utterance number.</param>
    /// <param name="text">The utterance text.</param>
    /// <param name="gate">The bridge's lock.</param>
    internal SpeechUtterance(int id, string text, Lock gate)
    {
        Id = id;
        Text = text;
        _gate = gate;
        Base = ServiceLookup.Get<MixerCore>().SpeechFramesQueued;
    }

    /// <summary>Gets the extension's utterance number.</summary>
    internal int Id { get; }

    /// <summary>Gets the utterance text.</summary>
    internal string Text { get; }

    /// <summary>Gets the speech queue's position when the utterance began.</summary>
    internal long Base { get; }

    /// <summary>Gets the mixer frames queued for the utterance so far.</summary>
    internal long Queued => _queued;

    /// <summary>Gets a value indicating whether the utterance was stopped.</summary>
    internal bool Stopped { get; private set; }

    /// <summary>Gets the engine's failure, or null.</summary>
    internal string? Error { get; private set; }

    /// <summary>Gets a value indicating whether the utterance still sounds or may sound: not stopped, failed or ended.</summary>
    internal bool Active => !Stopped && Error is null && !_endSent;

    /// <summary>Gets why the utterance is over once its last event has been taken, or null while it lasts.</summary>
    internal string? FinishReason
    {
        get
        {
            if (_outbox.Count > 0)
            {
                return null;
            }

            if (Stopped)
            {
                return "stopped";
            }

            if (_errorSent)
            {
                return "error";
            }

            return _endSent ? "ended" : null;
        }
    }

    private bool Accepting => !Stopped && Error is null && !_ended;

    /// <summary>Receives the next mono samples of the utterance.</summary>
    /// <param name="mono">The 16-bit mono samples.</param>
    /// <param name="sampleRate">Their rate, the same for the whole utterance.</param>
    internal void OnSamples(ReadOnlySpan<short> mono, int sampleRate)
    {
        lock (_gate)
        {
            if (!Accepting || mono.IsEmpty)
            {
                return;
            }

            if (sampleRate <= 0 || (_rate != 0 && sampleRate != _rate))
            {
                Fail($"the speech engine changed its sample rate from {_rate} to {sampleRate} Hz within one utterance.");
                return;
            }

            if (_rate == 0)
            {
                _rate = sampleRate;
                _resampler = sampleRate == MixerCore.SampleRate ? null : new LinearResampler(sampleRate, MixerCore.SampleRate);
            }

            float[] samples = new float[mono.Length];
            for (int index = 0; index < mono.Length; index++)
            {
                samples[index] = mono[index] / ShortScale;
            }

            Queue(_resampler is null ? samples : _resampler.Process(samples));
        }
    }

    /// <summary>Receives one word's position.</summary>
    /// <param name="sampleOffset">The utterance's sample, counted from its first at the engine's rate, where the word starts.</param>
    /// <param name="charIndex">The word's first UTF-16 index in the utterance text.</param>
    /// <param name="charLength">The word's length in UTF-16 units.</param>
    internal void OnWord(long sampleOffset, int charIndex, int charLength)
    {
        lock (_gate)
        {
            if (Accepting)
            {
                _markers.Add(new Marker(Math.Max(0, sampleOffset), charIndex, charLength));
            }
        }
    }

    /// <summary>Receives the end of the utterance: every sample has been delivered.</summary>
    internal void OnEnd()
    {
        lock (_gate)
        {
            if (Accepting)
            {
                _ended = true;
            }
        }
    }

    /// <summary>Receives a failure; no further output arrives for the utterance.</summary>
    /// <param name="message">What failed.</param>
    internal void OnError(string message)
    {
        lock (_gate)
        {
            if (Accepting)
            {
                Fail(message);
            }
        }
    }

    /// <summary>Moves every event the mix has reached into the outbox, in order: start, words, pause, end.</summary>
    /// <param name="now">The host time in milliseconds.</param>
    internal void Pump(double now)
    {
        if (Stopped || _endSent || _errorSent)
        {
            return;
        }

        if (Error is not null)
        {
            _outbox.Enqueue(new SpeechEvent("error", _charIndex, null, Error, now));
            _errorSent = true;
            return;
        }

        long done = ServiceLookup.Get<MixerCore>().SpeechFramesDone - Base;
        bool silent = _ended && _queued == 0;
        if (!_started && (done > 0 || silent))
        {
            _started = true;
            _outbox.Enqueue(new SpeechEvent("start", 0, null, null, now));
        }

        while (_started && _nextMarker < _markers.Count && (silent || done > Target(_markers[_nextMarker].Offset)))
        {
            Marker marker = _markers[_nextMarker++];
            _charIndex = marker.CharIndex;
            _outbox.Enqueue(new SpeechEvent("word", marker.CharIndex, marker.Length, null, now));
        }

        if (_held && !_pauseSent)
        {
            Settle(done, now);
        }

        if (_started && !_held && _ended && _nextMarker == _markers.Count && done >= _queued)
        {
            _endSent = true;
            _outbox.Enqueue(new SpeechEvent("end", Text.Length, null, null, now));
        }
    }

    /// <summary>Takes the next released event.</summary>
    /// <param name="next">The event.</param>
    /// <returns>Whether there was one.</returns>
    internal bool TryTake(out SpeechEvent next) => _outbox.TryDequeue(out next);

    /// <summary>Holds the utterance's speech at the next block boundary; the pause event follows once the mix is silent.</summary>
    /// <param name="now">The host time in milliseconds.</param>
    internal void Hold(double now)
    {
        if (!Active || _held)
        {
            return;
        }

        _held = true;
        _pauseSent = false;
        _settleDone = -1;
        _holdRequested = now;
        ServiceLookup.Get<MixerCore>().HoldSpeech(true);
    }

    /// <summary>
    /// Releases a hold: every event the mix reached before it is released first, then the pause if it was not sent yet,
    /// then resume, so no word mixed after the release precedes resume.
    /// </summary>
    /// <param name="now">The host time in milliseconds.</param>
    internal void Release(double now)
    {
        if (!_held)
        {
            return;
        }

        Pump(now);
        if (!_pauseSent)
        {
            _pauseSent = true;
            _outbox.Enqueue(new SpeechEvent("pause", _charIndex, null, null, now));
        }

        _held = false;
        ServiceLookup.Get<MixerCore>().HoldSpeech(false);
        _outbox.Enqueue(new SpeechEvent("resume", _charIndex, null, null, now));
    }

    /// <summary>Stops the utterance: its unplayed speech is discarded and none of its events is sent any more.</summary>
    internal void Stop()
    {
        Stopped = true;
        _outbox.Clear();
        ServiceLookup.Get<MixerCore>().ClearSpeech();
        _held = false;
        ServiceLookup.Get<MixerCore>().HoldSpeech(false);
    }

    private long Target(long offset)
    {
        // The word's first sample at the mixer rate; once the engine has ended, a word past the last sample is due with it.
        long frame = offset * MixerCore.SampleRate / (_rate == 0 ? MixerCore.SampleRate : _rate);
        return _ended ? Math.Min(frame, Math.Max(0, _queued - 1)) : frame;
    }

    private void Queue(float[] samples)
    {
        for (int start = 0; start < samples.Length; start += BlockFrames)
        {
            ServiceLookup.Get<MixerCore>().QueueSpeech(samples.AsSpan(start, Math.Min(BlockFrames, samples.Length - start)).ToArray());
        }

        _queued += samples.Length;
    }

    private void Settle(long done, double now)
    {
        // The hold has taken effect once the done count stays put while the mixer renders two more cycles: the cycle in
        // progress when the count was first seen may still have been mixing, the one after it mixed no speech. The pause
        // carries the time the count was first seen, from when on every mixed cycle is silent.
        long cycles = ServiceLookup.Get<MixerCore>().Cycles;
        if (done != _settleDone)
        {
            _settleDone = done;
            _settleCycles = cycles;
            _settleSeen = Math.Max(now, _holdRequested);
            return;
        }

        if (cycles >= _settleCycles + 2)
        {
            _pauseSent = true;
            _outbox.Enqueue(new SpeechEvent("pause", _charIndex, null, null, _settleSeen));
        }
    }

    private void Fail(string message)
    {
        Error = message;
        ServiceLookup.Get<MixerCore>().ClearSpeech();
        ServiceLookup.Get<MixerCore>().HoldSpeech(false);
        _ = ServiceLookup.Get<MixerCore>().Failures.Record(CallbackSites.SpeechHook, new RedirectionException("Linux page speech failed: " + message));
    }

    /// <summary>One word's position from the engine.</summary>
    /// <param name="Offset">Its first sample at the engine's rate.</param>
    /// <param name="CharIndex">Its first UTF-16 index.</param>
    /// <param name="Length">Its UTF-16 length.</param>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct Marker(long Offset, int CharIndex, int Length);
}
