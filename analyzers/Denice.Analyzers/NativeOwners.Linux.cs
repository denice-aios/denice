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

    private const string LinuxDesktopNamespace = CrossPlatformBoundary.LinuxHardwareName + ".Desktop";
    private const string LinuxRecordingNamespace = CrossPlatformBoundary.LinuxHardwareName + ".Recording";

    // Each Linux GPU/media library has one owner in Denice.CrossPlatform.Linux.Hardware (DN0104's Linux libraries).
    // Denice.CrossPlatform.Linux itself is not enforced yet (NativeOwnerRollout): it keeps DesktopNativeInterop for X11,
    // PulseAudio, ALSA and the ELF import rewriting until their owners land in step 10. The GStreamer owner loads the
    // packaged media libraries by the path its import resolver computes, so its row loads a packaged library. The rows are
    // built inside the method (see MacOsEntries).
    private static ImmutableArray<NativeOwnerEntry> LinuxEntries()
    {
        Func<Compilation, bool> inLinuxHardware = OwnerClass.InAssembly(CrossPlatformBoundary.LinuxHardwareName);
        OwnerRow eglGraphics = OwnerRow.Of(LinuxDesktopNamespace, "IEglGraphics", inLinuxHardware);
        OwnerRow cudaDriver = OwnerRow.Of(LinuxRecordingNamespace, "ICudaDriver", inLinuxHardware);
        OwnerRow gstMedia = OwnerRow.LoadingPackagedLibrary(LinuxRecordingNamespace, "IGstMedia", inLinuxHardware);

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
            NativeOwnerEntry.WholeLibrary(LibGlib, gstMedia));
    }
}
