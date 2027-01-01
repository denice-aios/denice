// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>The macOS rows of the native owner table.</summary>
internal static partial class NativeOwners
{
    /// <summary>The Objective-C runtime library.</summary>
    internal const string LibObjC = "/usr/lib/libobjc.A.dylib";

    /// <summary>The libSystem umbrella library.</summary>
    internal const string LibSystem = "/usr/lib/libSystem.B.dylib";

    /// <summary>The Core Foundation framework.</summary>
    internal const string CoreFoundation = Frameworks + "CoreFoundation.framework/CoreFoundation";

    /// <summary>The Metal framework.</summary>
    internal const string Metal = Frameworks + "Metal.framework/Metal";

    /// <summary>The QuartzCore (Core Animation) framework.</summary>
    internal const string QuartzCore = Frameworks + "QuartzCore.framework/QuartzCore";

    /// <summary>The IOSurface framework.</summary>
    internal const string IOSurface = Frameworks + "IOSurface.framework/IOSurface";

    /// <summary>The AppKit framework.</summary>
    internal const string AppKit = Frameworks + "AppKit.framework/AppKit";

    /// <summary>The Core Media framework.</summary>
    internal const string CoreMedia = Frameworks + "CoreMedia.framework/CoreMedia";

    /// <summary>The Core Video framework.</summary>
    internal const string CoreVideo = Frameworks + "CoreVideo.framework/CoreVideo";

    /// <summary>The AVFoundation framework.</summary>
    internal const string AVFoundation = Frameworks + "AVFoundation.framework/AVFoundation";

    /// <summary>The Foundation framework.</summary>
    internal const string Foundation = Frameworks + "Foundation.framework/Foundation";

    /// <summary>The AudioToolbox framework.</summary>
    internal const string AudioToolbox = Frameworks + "AudioToolbox.framework/AudioToolbox";

    /// <summary>The Core Audio framework (the HAL's audio objects: devices and their properties).</summary>
    internal const string CoreAudio = Frameworks + "CoreAudio.framework/CoreAudio";

    /// <summary>The AVFAudio framework (the audio half of AVFoundation, home of the <c>AVSpeech*</c> classes).</summary>
    internal const string AVFAudio = Frameworks + "AVFAudio.framework/AVFAudio";

    /// <summary>The Security framework.</summary>
    internal const string Security = Frameworks + "Security.framework/Security";

    private const string Frameworks = "/System/Library/Frameworks/";
    private const string NativeNamespace = CrossPlatformBoundary.MacOsNativeName;
    private const string DesktopNamespace = CrossPlatformBoundary.MacOsHardwareNamespace + ".Desktop";
    private const string RecordingNamespace = CrossPlatformBoundary.MacOsHardwareNamespace + ".Recording";

    // Each library (or umbrella-library symbol family) has one owner, and every owner lives in Denice.CrossPlatform.MacOS.Native
    // (no native code outside a *.Native assembly, DN0116): its unsafe code (the AUHAL and converter callbacks, the CEF
    // image's GOT rewrite, the AVSpeechSynthesizer hook and the CEF-protocol application class), the code-signature check's
    // Security calls (ICodeSigning), the case query's libc pathconf (IPathConfiguration, which the macOS IPosixVariant asks),
    // the system information's libc sysctlbyname (ISystemControl, which the macOS IPlatformSystem reads through) and the exit
    // signal of a watched process (kqueue, the shared desktop core's IProcessExits). A family's symbols are the entry points,
    // exported constants or Objective-C classes of that family. The rows are built inside the method, not in static fields:
    // the production Table is a static initializer in another partial file, and static initializers of different partial
    // files run in no defined order.
    private static ImmutableArray<NativeOwnerEntry> MacOsEntries()
    {
        Func<Compilation, bool> inMacOsNative = OwnerClass.InAssembly(CrossPlatformBoundary.MacOsNativeName);
        return MacOsNativeEntries(inMacOsNative).AddRange(MacOsHardwareEntries(inMacOsNative));
    }

    // Denice.CrossPlatform.MacOS.Native: the non-GPU owners the per-OS assembly and the hardware owners reach the operating
    // system through (AppKit's NSWorkspace family, the Reduce Motion setting and its change notification, is
    // IAccessibilityDisplay's), and the calling thread's pthread scheduling (IThreadScheduling).
    private static ImmutableArray<NativeOwnerEntry> MacOsNativeEntries(Func<Compilation, bool> inMacOsNative)
    {
        OwnerRow objectiveCRuntime = OwnerRow.Of(NativeNamespace, "IObjectiveCRuntime", inMacOsNative);

        return ImmutableArray.Create(
            NativeOwnerEntry.WholeLibrary(LibObjC, objectiveCRuntime),
            NativeOwnerEntry.WholeLibrary(CoreFoundation, OwnerRow.Of(NativeNamespace, "ICoreFoundation", inMacOsNative)),
            NativeOwnerEntry.Family(LibSystem, OwnerRow.Of(NativeNamespace, "INativeMemory", inMacOsNative), "memmove"),
            NativeOwnerEntry.Family(LibSystem, objectiveCRuntime, "free", "_NSConcreteGlobalBlock"),
            NativeOwnerEntry.Family(
                LibSystem,
                OwnerRow.Of(NativeNamespace, "IImagePatcher", inMacOsNative),
                "_dyld_image_count",
                "_dyld_get_image_name",
                "_dyld_get_image_header",
                "_dyld_get_image_vmaddr_slide",
                "vm_protect",
                "mach_task_self"),
            NativeOwnerEntry.Family(Foundation, objectiveCRuntime, "NSLog"),
            NativeOwnerEntry.WholeLibrary(CoreMedia, OwnerRow.Of(NativeNamespace, "ICoreMedia", inMacOsNative)),
            NativeOwnerEntry.WholeLibrary(AudioToolbox, OwnerRow.Of(NativeNamespace, "IAudioToolbox", inMacOsNative)),
            NativeOwnerEntry.Family(
                CoreAudio,
                OwnerRow.Of(NativeNamespace, "IAudioToolbox", inMacOsNative),
                "AudioObjectGetPropertyData",
                "AudioObjectGetPropertyDataSize"),
            NativeOwnerEntry.WholeLibrary(AVFAudio, OwnerRow.Of(NativeNamespace, "ISpeechSynthesizerHook", inMacOsNative)),
            NativeOwnerEntry.Family(AppKit, OwnerRow.Of(NativeNamespace, "IAppKitApplication", inMacOsNative), "NSApplication"),
            NativeOwnerEntry.Family(
                AppKit,
                OwnerRow.Of(NativeNamespace, "IAccessibilityDisplay", inMacOsNative),
                "NSWorkspace",
                "NSWorkspaceAccessibilityDisplayOptionsDidChangeNotification"),
            NativeOwnerEntry.WholeLibrary(Security, OwnerRow.Of(NativeNamespace, "ICodeSigning", inMacOsNative)),
            NativeOwnerEntry.Family(PosixLibC, OwnerRow.Of(NativeNamespace, "IPathConfiguration", inMacOsNative), "pathconf"),
            NativeOwnerEntry.Family(PosixLibC, OwnerRow.Of(NativeNamespace, "ISystemControl", inMacOsNative), "sysctlbyname"),
            NativeOwnerEntry.Family(
                LibSystem,
                OwnerRow.Of(DesktopBrowserNamespace, ProcessExitsName, inMacOsNative),
                "kqueue",
                "kevent",
                "close"),
            NativeOwnerEntry.Family(
                LibSystem,
                OwnerRow.Of(NativeNamespace, "IThreadScheduling", inMacOsNative),
                "pthread_self",
                "pthread_getschedparam",
                "pthread_setschedparam",
                "sched_get_priority_max"));
    }

    // Denice.CrossPlatform.MacOS.Native's hardware owners: the GPU window and the video writer (DN0104's macOS libraries).
    private static ImmutableArray<NativeOwnerEntry> MacOsHardwareEntries(Func<Compilation, bool> inMacOsNative)
    {
        OwnerRow metalWindow = OwnerRow.Of(DesktopNamespace, "IMetalWindow", inMacOsNative);
        OwnerRow videoWriter = OwnerRow.Of(RecordingNamespace, "IVideoWriter", inMacOsNative);
        OwnerRow pixelBuffer = OwnerRow.Of(RecordingNamespace, "IPixelBuffer", inMacOsNative);

        return ImmutableArray.Create(
            NativeOwnerEntry.WholeLibrary(Metal, metalWindow),
            NativeOwnerEntry.WholeLibrary(QuartzCore, metalWindow),
            NativeOwnerEntry.WholeLibrary(IOSurface, metalWindow),
            NativeOwnerEntry.Family(AppKit, metalWindow, "NSWindow", "NSView"),
            NativeOwnerEntry.Family(
                CoreVideo,
                videoWriter,
                "CVPixelBufferPoolCreatePixelBufferWithAuxAttributes",
                "kCVPixelBufferPixelFormatTypeKey",
                "kCVPixelBufferWidthKey",
                "kCVPixelBufferHeightKey",
                "kCVPixelBufferMetalCompatibilityKey",
                "kCVPixelBufferIOSurfacePropertiesKey",
                "kCVPixelBufferPoolAllocationThresholdKey"),
            NativeOwnerEntry.Family(
                CoreVideo,
                pixelBuffer,
                "CVPixelBufferGetIOSurface",
                "CVPixelBufferLockBaseAddress",
                "CVPixelBufferUnlockBaseAddress",
                "CVPixelBufferGetBaseAddress",
                "CVPixelBufferGetBytesPerRow"),
            NativeOwnerEntry.Family(
                AVFoundation,
                videoWriter,
                "AVAssetWriter",
                "AVAssetWriterInput",
                "AVAssetWriterInputPixelBufferAdaptor",
                "AVFileTypeMPEG4",
                "AVMediaTypeVideo",
                "AVMediaTypeAudio",
                "AVVideoCodecKey",
                "AVVideoCodecTypeH264",
                "AVVideoWidthKey",
                "AVVideoHeightKey",
                "AVFormatIDKey",
                "AVSampleRateKey",
                "AVNumberOfChannelsKey",
                "AVEncoderBitRateKey"));
    }
}
