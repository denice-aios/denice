// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// Routes Chromium's page speech into the browser audio mixer (from the approved interception design,
/// document-0b78de3410fd424d849566aebdb47c67). <see cref="ISpeechSynthesizerHook"/> replaces AVSpeechSynthesizer's speaking
/// methods in DENICE's process, so speech is rendered with writeUtterance:toBufferCallback:toMarkerCallback: into the mixer
/// instead of the speaker, while Chromium's delegate still receives its start, word-range and finish events on the main
/// thread when the mixer plays them. The one instance is the hook's target: every call arrives already read into managed
/// values, synthesizers and utterances as handles only the hook reads, and every Objective-C message (the delegate swap,
/// the delegate's events, releasing an utterance) is a task of the hook. A managed exception must not cross into Chromium
/// or AVFoundation, so each handler records what it cannot handle for the main thread.
/// </summary>
internal sealed class SpeechRedirection : ISpeechSynthesizerTarget
{
    private readonly Lock _gate = new();
    private readonly List<WordMarker> _markers = [];
    private readonly Queue<(Handle Synthesizer, Handle Utterance)> _pending = new();
    private readonly HashSet<long> _wordLocations = [];
    private bool _installed;
    private Handle? _synthesizer;
    private Handle? _utterance;
    private bool _rendering;
    private bool _dropRender;
    private bool _startSent;
    private long _utteranceBase;
    private long _utteranceFrames;
    private long _finishTarget = -1;
    private double _sourceRate;
    private int _sourceBytesPerFrame;
    private long _sourceFrames;
    private LinearResampler? _resampler;
    private int _utterances;
    private int _words;

    /// <summary>
    /// Initializes a new instance of the <see cref="SpeechRedirection"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal SpeechRedirection()
    {
    }

    /// <inheritdoc />
    public bool IsSpeaking
    {
        get
        {
            lock (_gate)
            {
                return _rendering || _finishTarget >= 0 || _pending.Count > 0;
            }
        }
    }

    /// <summary>Gets the speech counters as text.</summary>
    internal string Report => Describe();

    // The registered mixer core once the hook is installed, got from the lookup at each use.
    private IMixer? Mixer => _installed ? ServiceLookup.Get<IMixer>() : null;

    /// <inheritdoc />
    public void OnSpeakRequested(Handle synthesizer, Handle utterance)
    {
        try
        {
            Mark("speak-request");
            lock (_gate)
            {
                if (_rendering || _finishTarget >= 0)
                {
                    _pending.Enqueue((synthesizer, utterance));
                    return;
                }

                Begin(synthesizer, utterance);
            }
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread.
        }
    }

    /// <inheritdoc />
    public bool OnStopRequested(Handle synthesizer)
    {
        try
        {
            ISpeechSynthesizerHook hook = ServiceLookup.Get<ISpeechSynthesizerHook>();
            Handle? cancelled;
            lock (_gate)
            {
                cancelled = _utterance;
                _dropRender = _rendering;
                _utterance = null;
                _finishTarget = -1;
                _markers.Clear();
                while (_pending.TryDequeue(out var queued))
                {
                    hook.ReleaseUtterance(queued.Utterance);
                }

                Mixer?.ClearSpeech();
                Mixer?.HoldSpeech(false);
            }

            hook.RestoreDelegate(synthesizer);
            if (cancelled is not null)
            {
                _ = hook.Notify(SpeechEvent.Cancelled, synthesizer, cancelled);
                hook.ReleaseUtterance(cancelled);
                ServiceLookup.Get<IAudioTrace>().Note("speech stopped");
            }

            return true;
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread.
            return false;
        }
    }

    /// <inheritdoc />
    public bool OnPauseRequested()
    {
        Mixer?.HoldSpeech(true);
        Mark("paused");
        return true;
    }

    /// <inheritdoc />
    public bool OnContinueRequested()
    {
        Mixer?.HoldSpeech(false);
        Mark("continued");
        return true;
    }

    /// <inheritdoc />
    public void OnSamples(ReadOnlySpan<float> samples, SpeechBufferFormat format)
    {
        try
        {
            lock (_gate)
            {
                if (_dropRender)
                {
                    return;
                }

                if (Account(format, samples.Length))
                {
                    Mark("first-buffer");
                }

                float[] converted = Resample(samples);
                _utteranceFrames += converted.Length;
                Mixer!.QueueSpeech(converted);
            }
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread.
        }
    }

    /// <inheritdoc />
    public void OnUnsupportedSamples(SpeechBufferFormat format, int frames)
    {
        try
        {
            lock (_gate)
            {
                if (_dropRender)
                {
                    return;
                }

                _ = Account(format, frames);

                // A format AVFoundation does not document for speech buffers: recorded, and the buffer is not mixed.
                _ = Mixer?.Failures.Record(CallbackSites.SpeechHook, new RedirectionException($"Speech buffer common format {format.CommonFormat} is not supported."));
            }
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread.
        }
    }

    /// <inheritdoc />
    public void OnRenderEnded()
    {
        try
        {
            lock (_gate)
            {
                EndRender();
            }
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread.
        }
    }

    /// <inheritdoc />
    public void OnWordMarker(TextRange range, long byteSampleOffset)
    {
        try
        {
            lock (_gate)
            {
                if (_dropRender)
                {
                    return;
                }

                double rate = _sourceRate > 0 ? _sourceRate : 22050;
                int bytes = _sourceBytesPerFrame > 0 ? _sourceBytesPerFrame : 4;
                AddWord(_utteranceBase + (long)(byteSampleOffset / bytes * IMixer.SampleRate / rate), range);
            }
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread.
        }
    }

    /// <inheritdoc />
    public void OnWillSpeak(TextRange range)
    {
        lock (_gate)
        {
            if (_utterance is not null && !_dropRender)
            {
                AddWord(_utteranceBase + _utteranceFrames, range);
            }
        }
    }

    /// <summary>
    /// Replaces AVSpeechSynthesizer's speaking methods, once per process, before CefRuntime.Initialize. The speech plays
    /// through the registered browser mixer, whose main-thread tick delivers Chromium's delegate events.
    /// </summary>
    /// <param name="target">The started mixer core, the registered one.</param>
    internal void Install(IMixer target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (_installed)
        {
            throw new InvalidOperationException("Browser speech redirection is already installed in this process.");
        }

        _installed = true;
        target.MainThreadTick = Tick;
        int replaced = ServiceLookup.Get<ISpeechSynthesizerHook>().Install(this);
        ServiceLookup.Get<IAudioTrace>().Note($"replaced {replaced} AVSpeechSynthesizer method entries");
    }

    private static void Mark(string point) => ServiceLookup.Get<IAudioTrace>().Note($"timing {point} host={ServiceLookup.Get<ICoreMedia>().HostNanoseconds()}");

    private string Describe()
    {
        ISpeechSynthesizerHook hook = ServiceLookup.Get<ISpeechSynthesizerHook>();
        lock (_gate)
        {
            return $"utterances={_utterances}, word events={_words}, dispatch reaches replacements={hook.DispatchReachesReplacements}";
        }
    }

    private void AddWord(long target, TextRange range)
    {
        // Called with the gate held; one event per character range, whichever source reports it first.
        if (_wordLocations.Add(range.Location))
        {
            _markers.Add(new WordMarker(target, range));
        }
    }

    private bool Record(Exception error) => Mixer is { } owner && owner.Failures.Record(CallbackSites.SpeechHook, error);

    private void Begin(Handle speaker, Handle spoken)
    {
        // Called with the gate held.
        _synthesizer = speaker;
        _utterance = spoken;
        _rendering = true;
        _startSent = false;
        _utteranceBase = Mixer!.SpeechFramesQueued;
        _utteranceFrames = 0;
        _finishTarget = -1;
        _sourceRate = 0;
        _sourceBytesPerFrame = 0;
        _sourceFrames = 0;
        _resampler = null;
        _utterances++;
        _wordLocations.Clear();
        ServiceLookup.Get<ISpeechSynthesizerHook>().Render(speaker, spoken);
        Mark("write-returned");
    }

    private void EndRender()
    {
        // Called with the gate held, on AVFoundation's first empty buffer; later empty buffers of the same render are ignored.
        if (!_rendering)
        {
            return;
        }

        _rendering = false;
        if (_dropRender)
        {
            _dropRender = false;
        }
        else if (_utterance is not null)
        {
            _finishTarget = _utteranceBase + _utteranceFrames;
            ServiceLookup.Get<IAudioTrace>().Note($"rendered {_sourceFrames} speech frames at {_sourceRate} Hz into {_utteranceFrames} mixer frames");
        }

        if (_finishTarget < 0 && _pending.TryDequeue(out var next))
        {
            Begin(next.Synthesizer, next.Utterance);
        }
    }

    private bool Account(SpeechBufferFormat format, int frames)
    {
        // Called with the gate held, for each buffer of a render that is not dropped: the first one gives the render's format.
        bool first = _sourceRate == 0;
        if (first)
        {
            _sourceRate = format.SampleRate;
            _sourceBytesPerFrame = format.BytesPerFrame;
        }

        _sourceFrames += frames;
        return first;
    }

    private float[] Resample(ReadOnlySpan<float> source)
    {
        _resampler ??= new LinearResampler(_sourceRate, IMixer.SampleRate);
        return _resampler.Process(source);
    }

    private void Tick()
    {
        // Main thread: a category attached after Install would hide the replacement again; re-apply and record it.
        int late = ServiceLookup.Get<ISpeechSynthesizerHook>().ReapplyReplacements();
        if (late > 0)
        {
            ServiceLookup.Get<IAudioTrace>().Note($"re-applied {late} AVSpeechSynthesizer entries after a late category");
        }

        // Deliver Chromium's delegate events once the mixer has played up to them.
        Handle speaker;
        Handle spoken;
        bool start = false;
        bool finish = false;
        var reached = new List<TextRange>();
        lock (_gate)
        {
            if (_utterance is null || _synthesizer is null || Mixer is not { } mixer)
            {
                return;
            }

            speaker = _synthesizer;
            spoken = _utterance;
            long mixed = mixer.SpeechFramesDone;
            if (!_startSent && mixed > _utteranceBase)
            {
                _startSent = true;
                start = true;
            }

            foreach (WordMarker marker in _markers.Where(marker => marker.Target <= mixed).ToList())
            {
                reached.Add(marker.Range);
                _markers.Remove(marker);
            }

            if (_finishTarget >= 0 && mixed >= _finishTarget)
            {
                finish = true;
                _utterance = null;
                _finishTarget = -1;
                _markers.Clear();
            }
        }

        Deliver(speaker, spoken, start, reached, finish);
    }

    private void Deliver(Handle speaker, Handle spoken, bool start, List<TextRange> reached, bool finish)
    {
        ISpeechSynthesizerHook hook = ServiceLookup.Get<ISpeechSynthesizerHook>();
        if (start && hook.Notify(SpeechEvent.Started, speaker, spoken))
        {
            Mark("first-mixed-and-start-delivered");
        }

        int told = reached.Count(range => hook.NotifyWord(speaker, range, spoken));
        lock (_gate)
        {
            _words += told;
        }

        if (finish)
        {
            _ = hook.Notify(SpeechEvent.Finished, speaker, spoken);
            Mark("finish-delivered");
            hook.RestoreDelegate(speaker);
            hook.ReleaseUtterance(spoken);
            lock (_gate)
            {
                if (!_rendering && _pending.TryDequeue(out var next))
                {
                    Begin(next.Synthesizer, next.Utterance);
                }
            }
        }
    }

    /// <summary>A word marker from writeUtterance with its offset in the rendered speech.</summary>
    /// <param name="Target">The mixer frame at which the word is reached.</param>
    /// <param name="Range">The word's character range.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct WordMarker(long Target, TextRange Range);
}
