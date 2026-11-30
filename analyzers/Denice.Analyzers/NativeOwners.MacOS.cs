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

    private const string Frameworks = "/System/Library/Frameworks/";
    private const string NativeNamespace = CrossPlatformBoundary.MacOsNativeName;
    private const string DesktopNamespace = CrossPlatformBoundary.MacOsHardwareName + ".Desktop";
    private const string RecordingNamespace = CrossPlatformBoundary.MacOsHardwareName + ".Recording";

    // Each library (or umbrella-library symbol family) has one owner. Denice.CrossPlatform.MacOS itself is not enforced
    // yet (NativeOwnerRollout): its Objective-C runtime, Core Foundation and Core Media calls go through these owners, and
    // it keeps DesktopNativeInterop only for what still needs unsafe code (AudioToolbox, the dyld walk and vm_protect)
    // until the S6640 decision. A family's symbols are the entry points, exported constants or Objective-C classes of that family.
    // The rows are built inside the method, not in static fields: the production Table is a static initializer in another
    // partial file, and static initializers of different partial files run in no defined order.
    private static ImmutableArray<NativeOwnerEntry> MacOsEntries()
    {
        Func<Compilation, bool> inMacOsNative = OwnerClass.InAssembly(CrossPlatformBoundary.MacOsNativeName);
        Func<Compilation, bool> inMacOsHardware = OwnerClass.InAssembly(CrossPlatformBoundary.MacOsHardwareName);

        // Denice.CrossPlatform.MacOS.Native: the non-GPU owners the hardware assembly reaches the operating system through.
        OwnerRow objectiveCRuntime = OwnerRow.Of(NativeNamespace, "IObjectiveCRuntime", inMacOsNative);
        OwnerRow coreFoundation = OwnerRow.Of(NativeNamespace, "ICoreFoundation", inMacOsNative);
        OwnerRow nativeMemory = OwnerRow.Of(NativeNamespace, "INativeMemory", inMacOsNative);

        // Denice.CrossPlatform.MacOS.Hardware: the GPU window and the video writer (DN0104's macOS libraries).
        OwnerRow metalWindow = OwnerRow.Of(DesktopNamespace, "IMetalWindow", inMacOsHardware);
        OwnerRow videoWriter = OwnerRow.Of(RecordingNamespace, "IVideoWriter", inMacOsHardware);
        OwnerRow pixelBuffer = OwnerRow.Of(RecordingNamespace, "IPixelBuffer", inMacOsHardware);

        return ImmutableArray.Create(
            NativeOwnerEntry.WholeLibrary(LibObjC, objectiveCRuntime),
            NativeOwnerEntry.WholeLibrary(CoreFoundation, coreFoundation),
            NativeOwnerEntry.Family(LibSystem, nativeMemory, "memmove"),
            NativeOwnerEntry.Family(Foundation, objectiveCRuntime, "NSLog"),
            NativeOwnerEntry.WholeLibrary(CoreMedia, OwnerRow.Of(NativeNamespace, "ICoreMedia", inMacOsNative)),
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
