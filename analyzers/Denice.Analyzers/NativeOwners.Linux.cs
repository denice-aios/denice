// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>The Linux rows of the native owner table.</summary>
internal static partial class NativeOwners
{
    /// <summary>The EGL library.</summary>
    internal const string LibEgl = "libEGL.so.1";

    /// <summary>The OpenGL ES library (its functions are resolved through eglGetProcAddress, never imported by name).</summary>
    internal const string LibGles = "libGLESv2.so.2";

    /// <summary>The CUDA driver library.</summary>
    internal const string LibCuda = "libcuda.so.1";

    /// <summary>GStreamer's CUDA library.</summary>
    internal const string LibGstCuda = "libgstcuda-1.0.so.0";

    /// <summary>The GStreamer core library.</summary>
    internal const string LibGstreamer = "libgstreamer-1.0.so.0";

    /// <summary>GStreamer's appsrc library.</summary>
    internal const string LibGstApp = "libgstapp-1.0.so.0";

    /// <summary>GStreamer's video library.</summary>
    internal const string LibGstVideo = "libgstvideo-1.0.so.0";

    /// <summary>GStreamer's GL library.</summary>
    internal const string LibGstGl = "libgstgl-1.0.so.0";

    /// <summary>The GObject library.</summary>
    internal const string LibGObject = "libgobject-2.0.so.0";

    /// <summary>The GLib library.</summary>
    internal const string LibGlib = "libglib-2.0.so.0";

    /// <summary>The Xlib library.</summary>
    internal const string LibX11 = "libX11.so.6";

    /// <summary>The PulseAudio client library.</summary>
    internal const string LibPulse = "libpulse.so.0";

    /// <summary>The ALSA library.</summary>
    internal const string LibAsound = "libasound.so.2";

    /// <summary>The C library, as the umbrella OS library's symbol families name it.</summary>
    internal const string LibC = "libc.so.6";

    private const string LinuxDesktopNamespace = CrossPlatformBoundary.LinuxHardwareName + ".Desktop";
    private const string LinuxRecordingNamespace = CrossPlatformBoundary.LinuxHardwareName + ".Recording";
    private const string LinuxNativeNamespace = CrossPlatformBoundary.LinuxNativeName;

    // Each Linux GPU/media library has one owner in Denice.CrossPlatform.Linux.Hardware (DN0104's Linux libraries); X11,
    // DENICE's own PulseAudio client with the wall clock it schedules on and the native environment the audio clients
    // Chromium loads read (setenv), and ALSA have theirs in
    // Denice.CrossPlatform.Linux.Native. Denice.CrossPlatform.Linux itself is not enforced yet (NativeOwnerRollout): it
    // keeps DesktopNativeInterop only for what still needs unsafe code (the ELF import rewriting) until the S6640 decision. The GStreamer owner loads the
    // packaged media libraries by the path its import resolver computes, so its row loads a packaged library. The rows are
    // built inside the method (see MacOsEntries).
    private static ImmutableArray<NativeOwnerEntry> LinuxEntries()
    {
        Func<Compilation, bool> inLinuxHardware = OwnerClass.InAssembly(CrossPlatformBoundary.LinuxHardwareName);
        OwnerRow eglGraphics = OwnerRow.Of(LinuxDesktopNamespace, "IEglGraphics", inLinuxHardware);
        OwnerRow cudaDriver = OwnerRow.Of(LinuxRecordingNamespace, "ICudaDriver", inLinuxHardware);
        OwnerRow gstMedia = OwnerRow.LoadingPackagedLibrary(LinuxRecordingNamespace, "IGstMedia", inLinuxHardware);

        // Denice.CrossPlatform.Linux.Native: the non-GPU owners the per-OS assembly reaches the operating system through.
        Func<Compilation, bool> inLinuxNative = OwnerClass.InAssembly(CrossPlatformBoundary.LinuxNativeName);
        OwnerRow pulseAudio = OwnerRow.Of(LinuxNativeNamespace, "IPulseAudio", inLinuxNative);

        return ImmutableArray.Create(
            NativeOwnerEntry.WholeLibrary(LibEgl, eglGraphics),
            NativeOwnerEntry.WholeLibrary(LibGles, eglGraphics),
            NativeOwnerEntry.WholeLibrary(LibCuda, cudaDriver),
            NativeOwnerEntry.WholeLibrary(LibGstCuda, cudaDriver),
            NativeOwnerEntry.WholeLibrary(LibGstreamer, gstMedia),
            NativeOwnerEntry.WholeLibrary(LibGstApp, gstMedia),
            NativeOwnerEntry.WholeLibrary(LibGstVideo, gstMedia),
            NativeOwnerEntry.WholeLibrary(LibGstGl, gstMedia),
            NativeOwnerEntry.WholeLibrary(LibGObject, gstMedia),
            NativeOwnerEntry.WholeLibrary(LibGlib, gstMedia),
            NativeOwnerEntry.WholeLibrary(LibX11, OwnerRow.Of(LinuxNativeNamespace, "IX11Display", inLinuxNative)),
            NativeOwnerEntry.WholeLibrary(LibPulse, pulseAudio),
            NativeOwnerEntry.Family(LibC, pulseAudio, "gettimeofday", "setenv"),
            NativeOwnerEntry.WholeLibrary(LibAsound, OwnerRow.Of(LinuxNativeNamespace, "IAlsaPcm", inLinuxNative)));
    }
}
