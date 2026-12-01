// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// Routes Chromium's page speech into the browser audio mixer (from the approved interception design,
/// document-0b78de3410fd424d849566aebdb47c67). <see cref="ISpeechSynthesizerHook"/> replaces AVSpeechSynthesizer's speaking
/// methods in DENICE's process, so speech is rendered with writeUtterance:toBufferCallback:toMarkerCallback: into the mixer
/// instead of the speaker, while Chromium's delegate still receives its start, word-range and finish events on the main
/// thread when the mixer plays them. The one instance is the hook's target: every call arrives already translated from its
/// native arguments, and every Objective-C message goes through <see cref="IObjectiveCRuntime"/>. A managed exception must
/// not cross into Chromium or AVFoundation, so each handler records what it cannot handle for the main thread.
/// </summary>
internal sealed class SpeechRedirection : ISpeechSynthesizerTarget
{
    private const nint WordMark = 1;
    private const string ReleaseSelector = "release";
    private const string WillSpeak = "speechSynthesizer:willSpeakRangeOfSpeechString:utterance:";
    private static readonly IObjectiveCRuntime Runtime = ObjectiveCRuntime.Shared;
    private static readonly ISpeechSynthesizerHook Hook = SpeechSynthesizerHook.Shared;
    private static readonly ICoreMedia Media = CoreMedia.Shared;
    private static readonly SpeechRedirection Instance = new();
    private readonly Lock _gate = new();
    private readonly List<WordMarker> _markers = [];
    private readonly Queue<(nint Synthesizer, nint Utterance)> _pending = new();
    private readonly HashSet<nuint> _wordLocations = [];
    private MixerCore? _mixer;
    private nint _synthesizer;
    private nint _utterance;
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
    private nint _listener;

    private SpeechRedirection()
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
    internal static string Report => Instance.Describe();

    /// <inheritdoc />
    public void Speak(nint synthesizer, nint utterance)
    {
        try
        {
            Mark("speak-request");
            _ = Runtime.Call(utterance, "retain");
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
    public bool Stop(nint synthesizer)
    {
        try
        {
            nint cancelled;
            lock (_gate)
            {
                cancelled = _utterance;
                _dropRender = _rendering;
                _utterance = 0;
                _finishTarget = -1;
                _markers.Clear();
                while (_pending.TryDequeue(out var queued))
                {
                    _ = Runtime.Call(queued.Utterance, ReleaseSelector);
                }

                _mixer?.ClearSpeech();
                _mixer?.HoldSpeech(false);
            }

            RestoreDelegate(synthesizer);
            if (cancelled != 0)
            {
                if (Responds(_listener, "speechSynthesizer:didCancelSpeechUtterance:"))
                {
                    Notify("speechSynthesizer:didCancelSpeechUtterance:", synthesizer, cancelled);
                }

                _ = Runtime.Call(cancelled, ReleaseSelector);
                AudioTrace.Note("speech stopped");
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
    public bool Pause()
    {
        _mixer?.HoldSpeech(true);
        Mark("paused");
        return true;
    }

    /// <inheritdoc />
    public bool Continue()
    {
        _mixer?.HoldSpeech(false);
        Mark("continued");
        return true;
    }

    /// <inheritdoc />
    public void OnBuffer(nint buffer)
    {
        try
        {
            uint frames = unchecked((uint)Runtime.Call(buffer, "frameLength"));
            lock (_gate)
            {
                if (frames == 0)
                {
                    EndRender();
                    return;
                }

                if (_dropRender || ReadChannel(buffer, frames) is not { } source)
                {
                    return;
                }

                float[] converted = Resample(source);
                _utteranceFrames += converted.Length;
                _mixer!.QueueSpeech(converted);
            }
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread.
        }
    }

    /// <inheritdoc />
    public void OnMarkers(nint markers)
    {
        try
        {
            nint count = Runtime.Call(markers, "count");
            lock (_gate)
            {
                for (nint index = 0; index < count; index++)
                {
                    nint marker = Runtime.Call(markers, "objectAtIndex:", index);
                    if (Runtime.Call(marker, "mark") != WordMark || _dropRender)
                    {
                        continue;
                    }

                    CocoaRange range = Runtime.SendRange(marker, Runtime.Selector("textRange"));
                    nint offset = Runtime.Call(marker, "byteSampleOffset");
                    double rate = _sourceRate > 0 ? _sourceRate : 22050;
                    int bytes = _sourceBytesPerFrame > 0 ? _sourceBytesPerFrame : 4;
                    AddWord(_utteranceBase + (long)(offset / bytes * MixerCore.SampleRate / rate), range);
                }
            }
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread.
        }
    }

    /// <inheritdoc />
    public void OnWillSpeak(CocoaRange range)
    {
        lock (_gate)
        {
            if (_utterance != 0 && !_dropRender)
            {
                AddWord(_utteranceBase + _utteranceFrames, range);
            }
        }
    }

    /// <summary>Replaces AVSpeechSynthesizer's speaking methods, once per process, before CefRuntime.Initialize.</summary>
    /// <param name="target">The started mixer that plays the speech.</param>
    internal static void Install(MixerCore target) => Instance.InstallHook(target);

    private static bool Responds(nint receiver, string selector) =>
        receiver != 0 && Runtime.SendBool(receiver, Runtime.Selector("respondsToSelector:"), Runtime.Selector(selector));

    private static void Mark(string point) => AudioTrace.Note($"timing {point} host={Media.HostNanoseconds()}");

    private void InstallHook(MixerCore target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (_mixer is not null)
        {
            throw new InvalidOperationException("Browser speech redirection is already installed in this process.");
        }

        _mixer = target;
        _mixer.MainThreadTick = Tick;
        int replaced = Hook.Install(this);
        AudioTrace.Note($"replaced {replaced} AVSpeechSynthesizer method entries");
    }

    private string Describe()
    {
        lock (_gate)
        {
            return $"utterances={_utterances}, word events={_words}, dispatch reaches replacements={Hook.DispatchReachesReplacements}";
        }
    }

    private void AddWord(long target, CocoaRange range)
    {
        // Called with the gate held; one event per character range, whichever source reports it first.
        if (_wordLocations.Add(range.Location))
        {
            _markers.Add(new WordMarker(target, range));
        }
    }

    private void RestoreDelegate(nint speaker)
    {
        if (speaker != 0 && _listener != 0)
        {
            _ = Runtime.Call(speaker, "setDelegate:", _listener);
        }
    }

    private void Notify(string selector, nint speaker, nint spoken) =>
        _ = Runtime.Send(_listener, Runtime.Selector(selector), speaker, spoken);

    private bool Record(Exception error) => _mixer is { } owner && owner.Failures.Record(CallbackSites.SpeechHook, error);

    private void Begin(nint speaker, nint spoken)
    {
        // Called with the gate held.
        _synthesizer = speaker;
        _utterance = spoken;
        _rendering = true;
        _startSent = false;
        _utteranceBase = _mixer!.SpeechFramesQueued;
        _utteranceFrames = 0;
        _finishTarget = -1;
        _sourceRate = 0;
        _sourceBytesPerFrame = 0;
        _sourceFrames = 0;
        _resampler = null;
        _utterances++;
        _wordLocations.Clear();
        nint current = Runtime.Call(speaker, "delegate");
        if (current != Hook.ProxyDelegate)
        {
            _listener = current;
        }

        _ = Runtime.Call(speaker, "setDelegate:", Hook.ProxyDelegate);
        Hook.WriteUtterance(speaker, spoken);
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
        else if (_utterance != 0)
        {
            _finishTarget = _utteranceBase + _utteranceFrames;
            AudioTrace.Note($"rendered {_sourceFrames} speech frames at {_sourceRate} Hz into {_utteranceFrames} mixer frames");
        }

        if (_finishTarget < 0 && _pending.TryDequeue(out var next))
        {
            Begin(next.Synthesizer, next.Utterance);
        }
    }

    private float[]? ReadChannel(nint buffer, uint frames)
    {
        SpeechBufferFormat format = Hook.ReadFormat(buffer);
        bool first = _sourceRate == 0;
        if (first)
        {
            _sourceRate = format.SampleRate;
            _sourceBytesPerFrame = format.BytesPerFrame;
        }

        _sourceFrames += frames;
        var samples = new float[frames];
        if (!Hook.CopyFirstChannel(buffer, format.CommonFormat, samples))
        {
            // A format AVFoundation does not document for speech buffers: recorded, and the buffer is not mixed.
            _ = _mixer?.Failures.Record(CallbackSites.SpeechHook, new RedirectionException($"Speech buffer common format {format.CommonFormat} is not supported."));
            return null;
        }

        if (first)
        {
            Mark("first-buffer");
        }

        return samples;
    }

    private float[] Resample(float[] source)
    {
        _resampler ??= new LinearResampler(_sourceRate, MixerCore.SampleRate);
        return _resampler.Process(source);
    }

    private void Tick()
    {
        // Main thread: a category attached after Install would hide the replacement again; re-apply and record it.
        int late = Hook.ReapplyReplacements();
        if (late > 0)
        {
            AudioTrace.Note($"re-applied {late} AVSpeechSynthesizer entries after a late category");
        }

        // Deliver Chromium's delegate events once the mixer has played up to them.
        nint speaker;
        nint spoken;
        bool start = false;
        bool finish = false;
        var reached = new List<CocoaRange>();
        lock (_gate)
        {
            if (_utterance == 0 || _mixer is null)
            {
                return;
            }

            speaker = _synthesizer;
            spoken = _utterance;
            long mixed = _mixer.SpeechFramesDone;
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
                _utterance = 0;
                _finishTarget = -1;
                _markers.Clear();
            }
        }

        Deliver(speaker, spoken, start, reached, finish);
    }

    private void Deliver(nint speaker, nint spoken, bool start, List<CocoaRange> reached, bool finish)
    {
        if (reached.Count > 0 && !Responds(_listener, WillSpeak))
        {
            reached.Clear();
        }

        if (start && Responds(_listener, "speechSynthesizer:didStartSpeechUtterance:"))
        {
            Notify("speechSynthesizer:didStartSpeechUtterance:", speaker, spoken);
            Mark("first-mixed-and-start-delivered");
        }

        foreach (CocoaRange range in reached)
        {
            Runtime.Send(_listener, Runtime.Selector(WillSpeak), speaker, range, spoken);
            lock (_gate)
            {
                _words++;
            }
        }

        if (finish)
        {
            if (Responds(_listener, "speechSynthesizer:didFinishSpeechUtterance:"))
            {
                Notify("speechSynthesizer:didFinishSpeechUtterance:", speaker, spoken);
            }

            Mark("finish-delivered");
            RestoreDelegate(speaker);
            _ = Runtime.Call(spoken, ReleaseSelector);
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
    private readonly record struct WordMarker(long Target, CocoaRange Range);
}
