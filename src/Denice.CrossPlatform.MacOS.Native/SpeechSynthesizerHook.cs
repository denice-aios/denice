// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The owned <see cref="ISpeechSynthesizerHook"/> adapter: the single owner of AVFAudio in the native owner table. Its
/// <c>[UnmanagedCallersOnly]</c> replacements, block invokes and proxy-delegate method only translate their native
/// arguments and call the <see cref="ISpeechSynthesizerTarget"/>; the one exception is the <c>speakUtterance:</c> its own
/// render makes, which goes to the original implementation. Objective-C messages go through
/// <see cref="IObjectiveCRuntime"/>. It is <c>internal</c> with a <c>private</c> constructor and handed out only as its
/// interface.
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
    private static readonly IObjectiveCRuntime Runtime = ObjectiveCRuntime.Shared;
    private static ISpeechSynthesizerTarget? speechTarget;
    private static MethodReplacement[] replacements = [];
    private static nint speechClass;
    private static nint originalSpeak;
    private static nint bufferBlock;
    private static nint markerBlock;
    private static nint proxy;
    [ThreadStatic]
    private static bool writing;

    // Private constructor (Wall 1): only this class constructs it.
    private SpeechSynthesizerHook()
    {
    }

    /// <inheritdoc />
    public nint ProxyDelegate => proxy;

    /// <inheritdoc />
    public bool DispatchReachesReplacements => DispatchReaches();

    /// <summary>Gets the speech synthesizer hook, as its interface.</summary>
    internal static ISpeechSynthesizerHook Shared { get; } = new SpeechSynthesizerHook();

    /// <inheritdoc />
    public int Install(ISpeechSynthesizerTarget target) => InstallOnce(target);

    /// <inheritdoc />
    public int ReapplyReplacements() => speechClass == 0 ? 0 : Runtime.ReplaceMethods(speechClass, replacements);

    /// <inheritdoc />
    public void WriteUtterance(nint synthesizer, nint utterance) => Write(synthesizer, utterance);

    /// <inheritdoc />
    public SpeechBufferFormat ReadFormat(nint buffer)
    {
        nint format = Runtime.Call(buffer, "format");
        double rate = Runtime.SendDouble(format, Runtime.Selector("sampleRate"));
        long common = Runtime.Call(format, "commonFormat");
        nint description = Runtime.Call(format, "streamDescription");
        return new SpeechBufferFormat(rate, common, description == 0 ? 0 : *(int*)(description + BytesPerFrameOffset));
    }

    /// <inheritdoc />
    public bool CopyFirstChannel(nint buffer, long commonFormat, Span<float> samples)
    {
        if (commonFormat == FloatCommonFormat)
        {
            float* channel = *(float**)Runtime.Call(buffer, "floatChannelData");
            new ReadOnlySpan<float>(channel, samples.Length).CopyTo(samples);
            return true;
        }

        if (commonFormat == Int16CommonFormat)
        {
            short* channel = *(short**)Runtime.Call(buffer, "int16ChannelData");
            for (int index = 0; index < samples.Length; index++)
            {
                samples[index] = channel[index] / 32768f;
            }

            return true;
        }

        return false;
    }

    private static bool DispatchReaches() =>
        replacements.Length > 0 && replacements.All(entry => Runtime.MethodImplementation(speechClass, entry.Selector) == entry.Implementation);

    private static int InstallOnce(ISpeechSynthesizerTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (Interlocked.CompareExchange(ref speechTarget, target, null) is not null)
        {
            throw new InvalidOperationException("The AVSpeechSynthesizer hook is already installed in this process.");
        }

        _ = NativeLibrary.Load(AVFAudio);
        nint cls = Runtime.Class("AVSpeechSynthesizer");
        if (cls == 0)
        {
            throw new InvalidOperationException("AVSpeechSynthesizer is not available.");
        }

        speechClass = cls;
        nint speak = Runtime.Selector("speakUtterance:");
        if (Runtime.InstanceMethod(cls, speak) == 0)
        {
            throw new InvalidOperationException("AVSpeechSynthesizer has no speakUtterance: method.");
        }

        // The private TextToSpeech framework adds a category with its own implementations, which dispatch reaches, and it
        // attaches lazily; creating one synthesizer loads it before every listed entry is replaced.
        Runtime.Release(Runtime.Call(Runtime.Call(cls, "alloc"), "init"));
        originalSpeak = Runtime.MethodImplementation(cls, speak);
        replacements =
        [
            new(speak, (nint)(delegate* unmanaged<nint, nint, nint, void>)&SpeakUtterance),
            new(Runtime.Selector("stopSpeakingAtBoundary:"), (nint)(delegate* unmanaged<nint, nint, nint, byte>)&StopSpeaking),
            new(Runtime.Selector("pauseSpeakingAtBoundary:"), (nint)(delegate* unmanaged<nint, nint, nint, byte>)&PauseSpeaking),
            new(Runtime.Selector("continueSpeaking"), (nint)(delegate* unmanaged<nint, nint, byte>)&ContinueSpeaking),
            new(Runtime.Selector("isSpeaking"), (nint)(delegate* unmanaged<nint, nint, byte>)&Speaking),
        ];
        int replaced = Runtime.ReplaceMethods(cls, replacements);
        if (!DispatchReaches())
        {
            throw new InvalidOperationException("AVSpeechSynthesizer dispatch does not reach the speech replacement.");
        }

        proxy = CreateProxyDelegate();
        bufferBlock = Runtime.GlobalBlock((nint)(delegate* unmanaged<nint, nint, void>)&OnBuffer, BlockSignature);
        markerBlock = Runtime.GlobalBlock((nint)(delegate* unmanaged<nint, nint, void>)&OnMarkers, BlockSignature);
        return replaced;
    }

    private static void Write(nint synthesizer, nint utterance)
    {
        // writeUtterance calls speakUtterance: on the same thread to start rendering; that call goes to the original.
        writing = true;
        try
        {
            _ = Runtime.Send(synthesizer, Runtime.Selector("writeUtterance:toBufferCallback:toMarkerCallback:"), utterance, bufferBlock, markerBlock);
        }
        finally
        {
            writing = false;
        }
    }

    private static nint CreateProxyDelegate()
    {
        // While the system renders an utterance, this object is the synthesizer's delegate, so the renderer's own start,
        // word and finish calls do not reach the client early.
        nint cls = Runtime.AllocateClass(Runtime.Class("NSObject"), "DeniceSpeechRenderDelegate");
        if (!Runtime.AddMethod(
            cls,
            Runtime.Selector("speechSynthesizer:willSpeakRangeOfSpeechString:utterance:"),
            (nint)(delegate* unmanaged<nint, nint, nint, nuint, nuint, nint, void>)&OnWillSpeak,
            "v@:@{_NSRange=QQ}@"))
        {
            throw new InvalidOperationException("Cannot register the speech render delegate's word-range method.");
        }

        Runtime.RegisterClass(cls);
        return Runtime.Call(Runtime.Call(cls, "alloc"), "init");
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
}
