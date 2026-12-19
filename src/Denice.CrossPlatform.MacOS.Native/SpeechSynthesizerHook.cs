// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The owned <see cref="ISpeechSynthesizerHook"/> adapter: the single owner of AVFAudio in the native owner table. Its
/// <c>[UnmanagedCallersOnly]</c> replacements, block invokes and proxy-delegate method read their native arguments into
/// managed values (a requested utterance is retained, a rendered buffer's first channel copied, a marker array walked for
/// its word markers) and call the <see cref="ISpeechSynthesizerTarget"/>; the one exception is the <c>speakUtterance:</c>
/// its own render makes, which goes to the original implementation. It keeps the client's delegate while it renders and
/// tells it the events the target decides are due. Objective-C messages go through <see cref="IObjectiveCRuntime"/>;
/// synthesizers and utterances cross as handles only this class reads. It is <c>internal</c>, made only in its assembly's <c>Registration.Register</c> and
/// handed out only as its interface.
/// </summary>
internal sealed unsafe class SpeechSynthesizerHook : ISpeechSynthesizerHook, IDisposable
{
    // AVSpeechSynthesizer lives in AVFAudio (the audio half of AVFoundation); loading it registers the class without
    // reaching the AVFoundation video and encoding API, which belongs to the hardware assembly (DN0104).
    private const string AVFAudio = "/System/Library/Frameworks/AVFAudio.framework/AVFAudio";
    private const string BlockSignature = "v16@?0@8";
    private const long FloatCommonFormat = 1;
    private const long Int16CommonFormat = 3;
    private const int BytesPerFrameOffset = 24;
    private const nint WordMark = 1;
    private const string ProxyClassName = "DeniceSpeechRenderDelegate";
    private const string WillSpeak = "speechSynthesizer:willSpeakRangeOfSpeechString:utterance:";

    // Kept for the process (NativeOwnerTable.KeepsForProcess): loaded on first use and never unloaded.
    private static readonly Lazy<nint> AvfAudioLibrary = new(() => NativeLibrary.Load(AVFAudio));

    // Native callback slots, read only inside the replacements and blocks below: the target the replaced methods report
    // to, the original speakUtterance: implementation, and whether this thread is inside the hook's own render.
    private static ISpeechSynthesizerTarget? speechTarget;
    private static nint originalSpeak;
    [ThreadStatic]
    private static bool writing;
    private readonly List<ReplacedMethod> _replaced = [];
    private MethodReplacement[] _replacements = [];
    private nint _speechClass;
    private nint _bufferBlock;
    private nint _markerBlock;
    private nint _proxy;
    private nint _listener;

    /// <summary>
    /// Initializes a new instance of the <see cref="SpeechSynthesizerHook"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal SpeechSynthesizerHook()
    {
    }

    /// <inheritdoc />
    public bool DispatchReachesReplacements => DispatchReaches(ServiceLookup.Get<IObjectiveCRuntime>());

    /// <inheritdoc />
    public int Install(ISpeechSynthesizerTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (Interlocked.CompareExchange(ref speechTarget, target, null) is not null)
        {
            throw new InvalidOperationException("The AVSpeechSynthesizer hook is already installed in this process.");
        }

        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        _ = AvfAudioLibrary.Value;
        nint cls = runtime.Class("AVSpeechSynthesizer");
        if (cls == 0)
        {
            throw new InvalidOperationException("AVSpeechSynthesizer is not available.");
        }

        _speechClass = cls;
        nint speak = runtime.Selector("speakUtterance:");
        if (runtime.InstanceMethod(cls, speak) == 0)
        {
            throw new InvalidOperationException("AVSpeechSynthesizer has no speakUtterance: method.");
        }

        // The private TextToSpeech framework adds a category with its own implementations, which dispatch reaches, and it
        // attaches lazily; creating one synthesizer loads it before every listed entry is replaced.
        runtime.Release(runtime.Call(runtime.Call(cls, "alloc"), "init"));
        Volatile.Write(ref originalSpeak, runtime.MethodImplementation(cls, speak));
        _replacements =
        [
            new(speak, (nint)(delegate* unmanaged<nint, nint, nint, void>)&SpeakUtterance),
            new(runtime.Selector("stopSpeakingAtBoundary:"), (nint)(delegate* unmanaged<nint, nint, nint, byte>)&StopSpeaking),
            new(runtime.Selector("pauseSpeakingAtBoundary:"), (nint)(delegate* unmanaged<nint, nint, nint, byte>)&PauseSpeaking),
            new(runtime.Selector("continueSpeaking"), (nint)(delegate* unmanaged<nint, nint, byte>)&ContinueSpeaking),
            new(runtime.Selector("isSpeaking"), (nint)(delegate* unmanaged<nint, nint, byte>)&Speaking),
        ];
        int replaced = Replace(runtime);
        if (!DispatchReaches(runtime))
        {
            throw new InvalidOperationException("AVSpeechSynthesizer dispatch does not reach the speech replacement.");
        }

        _proxy = CreateProxyDelegate(runtime);
        _bufferBlock = runtime.GlobalBlock((nint)(delegate* unmanaged<nint, nint, void>)&OnBuffer, BlockSignature);
        _markerBlock = runtime.GlobalBlock((nint)(delegate* unmanaged<nint, nint, void>)&OnMarkers, BlockSignature);
        return replaced;
    }

    /// <summary>
    /// Undoes everything <see cref="Install"/> did, once the speech it rendered has stopped: puts back every method entry it
    /// replaced, clears the hook's target and the original implementation it kept, releases the render delegate it made,
    /// and frees the buffer and marker blocks, so the hook can be installed again.
    /// </summary>
    public void Dispose()
    {
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        runtime.RestoreMethods([.. _replaced]);
        _replaced.Clear();
        _replacements = [];
        _speechClass = 0;
        _listener = 0;
        Volatile.Write(ref originalSpeak, 0);
        _ = Interlocked.Exchange(ref speechTarget, null);
        runtime.Release(Interlocked.Exchange(ref _proxy, 0));
        runtime.FreeGlobalBlock(Interlocked.Exchange(ref _bufferBlock, 0));
        runtime.FreeGlobalBlock(Interlocked.Exchange(ref _markerBlock, 0));
    }

    /// <inheritdoc />
    public int ReapplyReplacements() => _speechClass == 0 ? 0 : Replace(ServiceLookup.Get<IObjectiveCRuntime>());

    /// <inheritdoc />
    public void Render(Handle synthesizer, Handle utterance)
    {
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint speaker = OwnHandles.Pointer<SpeechSynthesizerReference>(synthesizer);
        nint spoken = OwnHandles.Pointer<SpeechUtteranceReference>(utterance);
        nint current = runtime.Call(speaker, "delegate");
        if (current != _proxy)
        {
            _listener = current;
        }

        _ = runtime.Call(speaker, "setDelegate:", _proxy);
        Write(speaker, spoken, _bufferBlock, _markerBlock);
    }

    /// <inheritdoc />
    public void RestoreDelegate(Handle synthesizer)
    {
        nint speaker = OwnHandles.Pointer<SpeechSynthesizerReference>(synthesizer);
        if (speaker != 0 && _listener != 0)
        {
            _ = ServiceLookup.Get<IObjectiveCRuntime>().Call(speaker, "setDelegate:", _listener);
        }
    }

    /// <inheritdoc />
    public bool Notify(SpeechEvent speechEvent, Handle synthesizer, Handle utterance)
    {
        string selector = speechEvent switch
        {
            SpeechEvent.Started => "speechSynthesizer:didStartSpeechUtterance:",
            SpeechEvent.Finished => "speechSynthesizer:didFinishSpeechUtterance:",
            SpeechEvent.Cancelled => "speechSynthesizer:didCancelSpeechUtterance:",
            _ => throw new ArgumentOutOfRangeException(nameof(speechEvent), speechEvent, "Not a speech event."),
        };
        nint speaker = OwnHandles.Pointer<SpeechSynthesizerReference>(synthesizer);
        nint spoken = OwnHandles.Pointer<SpeechUtteranceReference>(utterance);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        if (!Responds(runtime, selector))
        {
            return false;
        }

        _ = runtime.Send(_listener, runtime.Selector(selector), speaker, spoken);
        return true;
    }

    /// <inheritdoc />
    public bool NotifyWord(Handle synthesizer, TextRange range, Handle utterance)
    {
        nint speaker = OwnHandles.Pointer<SpeechSynthesizerReference>(synthesizer);
        nint spoken = OwnHandles.Pointer<SpeechUtteranceReference>(utterance);
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        if (!Responds(runtime, WillSpeak))
        {
            return false;
        }

        runtime.Send(_listener, runtime.Selector(WillSpeak), speaker, new CocoaRange(unchecked((nuint)range.Location), unchecked((nuint)range.Length)), spoken);
        return true;
    }

    /// <inheritdoc />
    public void ReleaseUtterance(Handle utterance) =>
        _ = ServiceLookup.Get<IObjectiveCRuntime>().Call(OwnHandles.Pointer<SpeechUtteranceReference>(utterance), "release");

    private static SpeechBufferFormat ReadFormat(IObjectiveCRuntime runtime, nint buffer)
    {
        nint format = runtime.Call(buffer, "format");
        double rate = runtime.SendDouble(format, runtime.Selector("sampleRate"));
        long common = runtime.Call(format, "commonFormat");
        nint description = runtime.Call(format, "streamDescription");
        return new SpeechBufferFormat(rate, common, description == 0 ? 0 : *(int*)(description + BytesPerFrameOffset));
    }

    private static bool CopyFirstChannel(nint buffer, long commonFormat, Span<float> samples)
    {
        if (commonFormat == FloatCommonFormat)
        {
            float* channel = *(float**)ServiceLookup.Get<IObjectiveCRuntime>().Call(buffer, "floatChannelData");
            new ReadOnlySpan<float>(channel, samples.Length).CopyTo(samples);
            return true;
        }

        if (commonFormat == Int16CommonFormat)
        {
            short* channel = *(short**)ServiceLookup.Get<IObjectiveCRuntime>().Call(buffer, "int16ChannelData");
            for (int index = 0; index < samples.Length; index++)
            {
                samples[index] = channel[index] / 32768f;
            }

            return true;
        }

        return false;
    }

    private static void Write(nint synthesizer, nint utterance, nint bufferBlock, nint markerBlock)
    {
        // writeUtterance calls speakUtterance: on the same thread to start rendering; that call goes to the original.
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        writing = true;
        try
        {
            _ = runtime.Send(synthesizer, runtime.Selector("writeUtterance:toBufferCallback:toMarkerCallback:"), utterance, bufferBlock, markerBlock);
        }
        finally
        {
            writing = false;
        }
    }

    private static nint CreateProxyDelegate(IObjectiveCRuntime runtime)
    {
        // While the system renders an utterance, this object is the synthesizer's delegate, so the renderer's own start,
        // word and finish calls do not reach the client early.
        // The class is registered once per process; a hook installed again after Dispose makes its delegate from it.
        nint registered = runtime.Class(ProxyClassName);
        if (registered != 0)
        {
            return runtime.Call(runtime.Call(registered, "alloc"), "init");
        }

        nint cls = runtime.AllocateClass(runtime.Class("NSObject"), ProxyClassName);
        if (!runtime.AddMethod(
            cls,
            runtime.Selector("speechSynthesizer:willSpeakRangeOfSpeechString:utterance:"),
            (nint)(delegate* unmanaged<nint, nint, nint, nuint, nuint, nint, void>)&OnWillSpeak,
            "v@:@{_NSRange=QQ}@"))
        {
            throw new InvalidOperationException("Cannot register the speech render delegate's word-range method.");
        }

        runtime.RegisterClass(cls);
        return runtime.Call(runtime.Call(cls, "alloc"), "init");
    }

    [UnmanagedCallersOnly]
    private static void SpeakUtterance(nint self, nint command, nint utterance)
    {
        if (writing)
        {
            ((delegate* unmanaged<nint, nint, nint, void>)originalSpeak)(self, command, utterance);
            return;
        }

        if (speechTarget is { } target)
        {
            // Retained for the target, which gives it back through ReleaseUtterance.
            _ = ServiceLookup.Get<IObjectiveCRuntime>().Call(utterance, "retain");
            target.OnSpeakRequested(new SpeechSynthesizerReference(self), new SpeechUtteranceReference(utterance));
        }
    }

    [UnmanagedCallersOnly]
    private static byte StopSpeaking(nint self, nint command, nint boundary) => Bool(speechTarget?.OnStopRequested(new SpeechSynthesizerReference(self)));

    [UnmanagedCallersOnly]
    private static byte PauseSpeaking(nint self, nint command, nint boundary) => Bool(speechTarget?.OnPauseRequested());

    [UnmanagedCallersOnly]
    private static byte ContinueSpeaking(nint self, nint command) => Bool(speechTarget?.OnContinueRequested());

    [UnmanagedCallersOnly]
    private static byte Speaking(nint self, nint command) => Bool(speechTarget?.IsSpeaking);

    [UnmanagedCallersOnly]
    private static void OnBuffer(nint block, nint buffer)
    {
        // One rendered AVAudioPCMBuffer, or the empty buffer that ends the render: its first channel, copied once.
        if (speechTarget is not { } target)
        {
            return;
        }

        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        uint frames = unchecked((uint)runtime.Call(buffer, "frameLength"));
        if (frames == 0)
        {
            target.OnRenderEnded();
            return;
        }

        SpeechBufferFormat format = ReadFormat(runtime, buffer);
        var samples = new float[frames];
        if (!CopyFirstChannel(buffer, format.CommonFormat, samples))
        {
            target.OnUnsupportedSamples(format, samples.Length);
            return;
        }

        target.OnSamples(samples, format);
    }

    [UnmanagedCallersOnly]
    private static void OnMarkers(nint block, nint markers)
    {
        // The render's AVSpeechSynthesisMarker array: each word marker's character range and byte offset.
        if (speechTarget is not { } target)
        {
            return;
        }

        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint count = runtime.Call(markers, "count");
        for (nint index = 0; index < count; index++)
        {
            nint marker = runtime.Call(markers, "objectAtIndex:", index);
            if (runtime.Call(marker, "mark") != WordMark)
            {
                continue;
            }

            CocoaRange range = runtime.SendRange(marker, runtime.Selector("textRange"));
            target.OnWordMarker(Text(range), runtime.Call(marker, "byteSampleOffset"));
        }
    }

    [UnmanagedCallersOnly]
    private static void OnWillSpeak(nint self, nint command, nint synthesizer, nuint location, nuint length, nint utterance) =>
        speechTarget?.OnWillSpeak(Text(new CocoaRange(location, length)));

    private static TextRange Text(CocoaRange range) => new(unchecked((long)range.Location), unchecked((long)range.Length));

    private static byte Bool(bool? value) => value == true ? (byte)1 : (byte)0;

    // Whether the client's delegate, when one was remembered, responds to a delegate method.
    private bool Responds(IObjectiveCRuntime runtime, string selector) =>
        _listener != 0 && runtime.SendBool(_listener, runtime.Selector("respondsToSelector:"), runtime.Selector(selector));

    // Replaces the listed entries that do not yet have their replacement, keeping each one's original for Dispose.
    private int Replace(IObjectiveCRuntime runtime)
    {
        IReadOnlyList<ReplacedMethod> replaced = runtime.ReplaceMethods(_speechClass, _replacements);
        _replaced.AddRange(replaced);
        return replaced.Count;
    }

    private bool DispatchReaches(IObjectiveCRuntime runtime) =>
        _replacements.Length > 0 && _replacements.All(entry => runtime.MethodImplementation(_speechClass, entry.Selector) == entry.Implementation);
}
