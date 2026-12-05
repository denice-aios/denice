// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Composition;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The owned <see cref="ISpeechSynthesizerHook"/> adapter: the single owner of AVFAudio in the native owner table. Its
/// <c>[UnmanagedCallersOnly]</c> replacements, block invokes and proxy-delegate method only translate their native
/// arguments and call the <see cref="ISpeechSynthesizerTarget"/>; the one exception is the <c>speakUtterance:</c> its own
/// render makes, which goes to the original implementation. Objective-C messages go through
/// <see cref="IObjectiveCRuntime"/>. It is <c>internal</c>, made only in its assembly's <c>Registration.Register</c> and
/// handed out only as its interface.
/// </summary>
internal sealed unsafe class SpeechSynthesizerHook : ISpeechSynthesizerHook
{
    // AVSpeechSynthesizer lives in AVFAudio (the audio half of AVFoundation); loading it registers the class without
    // reaching the AVFoundation video and encoding API, which belongs to the hardware assembly (DN0104).
    private const string AVFAudio = "/System/Library/Frameworks/AVFAudio.framework/AVFAudio";
    private const string BlockSignature = "v16@?0@8";
    private const long FloatCommonFormat = 1;
    private const long Int16CommonFormat = 3;
    private const int BytesPerFrameOffset = 24;

    // Native callback slots, read only inside the replacements and blocks below: the target the replaced methods report
    // to, the original speakUtterance: implementation, and whether this thread is inside the hook's own render.
    private static ISpeechSynthesizerTarget? speechTarget;
    private static nint originalSpeak;
    [ThreadStatic]
    private static bool writing;
    private MethodReplacement[] _replacements = [];
    private nint _speechClass;
    private nint _bufferBlock;
    private nint _markerBlock;
    private nint _proxy;

    /// <summary>
    /// Initializes a new instance of the <see cref="SpeechSynthesizerHook"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal SpeechSynthesizerHook()
    {
    }

    /// <inheritdoc />
    public nint ProxyDelegate => _proxy;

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
        _ = NativeLibrary.Load(AVFAudio);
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
        int replaced = runtime.ReplaceMethods(cls, _replacements);
        if (!DispatchReaches(runtime))
        {
            throw new InvalidOperationException("AVSpeechSynthesizer dispatch does not reach the speech replacement.");
        }

        _proxy = CreateProxyDelegate(runtime);
        _bufferBlock = runtime.GlobalBlock((nint)(delegate* unmanaged<nint, nint, void>)&OnBuffer, BlockSignature);
        _markerBlock = runtime.GlobalBlock((nint)(delegate* unmanaged<nint, nint, void>)&OnMarkers, BlockSignature);
        return replaced;
    }

    /// <inheritdoc />
    public int ReapplyReplacements() => _speechClass == 0 ? 0 : ServiceLookup.Get<IObjectiveCRuntime>().ReplaceMethods(_speechClass, _replacements);

    /// <inheritdoc />
    public void WriteUtterance(nint synthesizer, nint utterance) => Write(synthesizer, utterance, _bufferBlock, _markerBlock);

    /// <inheritdoc />
    public SpeechBufferFormat ReadFormat(nint buffer)
    {
        IObjectiveCRuntime runtime = ServiceLookup.Get<IObjectiveCRuntime>();
        nint format = runtime.Call(buffer, "format");
        double rate = runtime.SendDouble(format, runtime.Selector("sampleRate"));
        long common = runtime.Call(format, "commonFormat");
        nint description = runtime.Call(format, "streamDescription");
        return new SpeechBufferFormat(rate, common, description == 0 ? 0 : *(int*)(description + BytesPerFrameOffset));
    }

    /// <inheritdoc />
    public bool CopyFirstChannel(nint buffer, long commonFormat, Span<float> samples)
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
        nint cls = runtime.AllocateClass(runtime.Class("NSObject"), "DeniceSpeechRenderDelegate");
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

        speechTarget?.Speak(self, utterance);
    }

    [UnmanagedCallersOnly]
    private static byte StopSpeaking(nint self, nint command, nint boundary) => Bool(speechTarget?.Stop(self));

    [UnmanagedCallersOnly]
    private static byte PauseSpeaking(nint self, nint command, nint boundary) => Bool(speechTarget?.Pause());

    [UnmanagedCallersOnly]
    private static byte ContinueSpeaking(nint self, nint command) => Bool(speechTarget?.Continue());

    [UnmanagedCallersOnly]
    private static byte Speaking(nint self, nint command) => Bool(speechTarget?.IsSpeaking);

    [UnmanagedCallersOnly]
    private static void OnBuffer(nint block, nint buffer) => speechTarget?.OnBuffer(buffer);

    [UnmanagedCallersOnly]
    private static void OnMarkers(nint block, nint markers) => speechTarget?.OnMarkers(markers);

    [UnmanagedCallersOnly]
    private static void OnWillSpeak(nint self, nint command, nint synthesizer, nuint location, nuint length, nint utterance) =>
        speechTarget?.OnWillSpeak(new CocoaRange(location, length));

    private static byte Bool(bool? value) => value == true ? (byte)1 : (byte)0;

    private bool DispatchReaches(IObjectiveCRuntime runtime) =>
        _replacements.Length > 0 && _replacements.All(entry => runtime.MethodImplementation(_speechClass, entry.Selector) == entry.Implementation);
}
