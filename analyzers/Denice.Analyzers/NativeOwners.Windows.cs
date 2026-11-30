// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>The Windows rows of the native owner table.</summary>
internal static partial class NativeOwners
{
    /// <summary>The stock combined ANGLE library (EGL and GLES) shipped for Windows x64 and ARM64.</summary>
    internal const string Angle = "av_libglesv2";

    /// <summary>The Direct3D 11 runtime.</summary>
    internal const string D3D11 = "d3d11";

    /// <summary>The DXGI runtime.</summary>
    internal const string Dxgi = "dxgi";

    /// <summary>The Media Foundation platform library.</summary>
    internal const string MediaFoundationPlatform = "mfplat";

    /// <summary>The Media Foundation source reader and sink writer library.</summary>
    internal const string MediaFoundationReadWrite = "mfreadwrite";

    /// <summary>The Win32 window and message-loop library.</summary>
    internal const string User32 = "user32";

    /// <summary>The Windows shell-core library (process DPI awareness).</summary>
    internal const string Shcore = "shcore";

    /// <summary>The COM runtime library.</summary>
    internal const string Ole32 = "ole32";

    /// <summary>The kernel library, as the process-module and image-patching imports name it.</summary>
    internal const string Kernel32 = "kernel32";

    /// <summary>The kernel library, as the filesystem imports name it (bound from System32 only).</summary>
    internal const string Kernel32Dll = "kernel32.dll";

    /// <summary>The Authenticode verification library.</summary>
    internal const string WinTrust = "wintrust.dll";

    private const string HardwareDesktopNamespace = CrossPlatformBoundary.WindowsHardwareName + ".Desktop";
    private const string HardwareRecordingNamespace = CrossPlatformBoundary.WindowsHardwareName + ".Recording";
    private const string WindowsNativeNamespace = CrossPlatformBoundary.WindowsNativeName;

    // Each library (or symbol family) has one owner. Denice.CrossPlatform.Windows itself is not enforced yet
    // (NativeOwnerRollout): it keeps DesktopNativeInterop only for what still needs unsafe code (kernel32 VirtualProtect)
    // until the S6640 decision. In Denice.CrossPlatform.Windows.Native, user32 and shcore are IWin32Window's, ole32 is
    // IComRuntime's and kernel32's module lookup is IImagePatcher's. The kernel32.dll file calls and wintrust.dll are the
    // filesystem owner's (WindowsFileSystem, IPlatformFileSystem) in Denice.CrossPlatform.Windows.
    // ANGLE is imported directly, so its whole library is IAngle's. Direct3D 11, DXGI and Media Foundation are reached
    // through the managed Vortice bindings, which call each library's exports and its COM objects' methods; a family's
    // symbols are the exports an owner calls and the COM interface of the object that owner wraps (creates, holds and
    // releases), so every export and every wrapped object kind has exactly one owner. The rows are built inside the method,
    // not in static fields: the production Table is a static initializer in another partial file, and static initializers of
    // different partial files run in no defined order.
    private static ImmutableArray<NativeOwnerEntry> WindowsEntries()
    {
        Func<Compilation, bool> inWindowsHardware = OwnerClass.InAssembly(CrossPlatformBoundary.WindowsHardwareName);
        Func<Compilation, bool> inWindowsNative = OwnerClass.InAssembly(CrossPlatformBoundary.WindowsNativeName);

        // Denice.CrossPlatform.Windows.Native: the non-GPU owners the per-OS assembly reaches the operating system through.
        OwnerRow win32Window = OwnerRow.Of(WindowsNativeNamespace, "IWin32Window", inWindowsNative);

        // Denice.CrossPlatform.Windows: the pre-existing filesystem owner.
        OwnerRow fileSystem = OwnerRow.Of(
            ContractInterfaces.PlatformFileSystem[0].Namespace,
            ContractInterfaces.PlatformFileSystem[0].Name,
            OwnerClass.InAssembly(CrossPlatformBoundary.WindowsName));

        // Denice.CrossPlatform.Windows.Hardware: the GPU, graphics and video-encode owners (DN0104's Windows library).
        OwnerRow angle = OwnerRow.Of(HardwareDesktopNamespace, "IAngle", inWindowsHardware);
        OwnerRow graphicsAdapters = OwnerRow.Of(HardwareDesktopNamespace, "IGraphicsAdapters", inWindowsHardware);
        OwnerRow gpuDevice = OwnerRow.Of(HardwareDesktopNamespace, "IGpuDevice", inWindowsHardware);
        OwnerRow gpuTexture = OwnerRow.Of(HardwareDesktopNamespace, "IGpuTexture", inWindowsHardware);
        OwnerRow gpuFence = OwnerRow.Of(HardwareDesktopNamespace, "IGpuFence", inWindowsHardware);
        OwnerRow videoProcessor = OwnerRow.Of(HardwareRecordingNamespace, "IVideoProcessor", inWindowsHardware);
        OwnerRow sinkWriter = OwnerRow.Of(HardwareRecordingNamespace, "ISinkWriter", inWindowsHardware);
        OwnerRow mediaReader = OwnerRow.Of(HardwareRecordingNamespace, "IMediaReader", inWindowsHardware);

        return ImmutableArray.Create(
            NativeOwnerEntry.WholeLibrary(User32, win32Window),
            NativeOwnerEntry.WholeLibrary(Shcore, win32Window),
            NativeOwnerEntry.WholeLibrary(Ole32, OwnerRow.Of(WindowsNativeNamespace, "IComRuntime", inWindowsNative)),
            NativeOwnerEntry.Family(Kernel32, OwnerRow.Of(WindowsNativeNamespace, "IImagePatcher", inWindowsNative), "GetModuleHandleW"),
            NativeOwnerEntry.Family(Kernel32Dll, fileSystem, "CreateFileW", "DeviceIoControl", "LockFileEx", "GetFileInformationByHandleEx"),
            NativeOwnerEntry.WholeLibrary(WinTrust, fileSystem),
            NativeOwnerEntry.WholeLibrary(Angle, angle),
            NativeOwnerEntry.Family(Dxgi, graphicsAdapters, "CreateDXGIFactory1", "IDXGIFactory1"),
            NativeOwnerEntry.Family(D3D11, graphicsAdapters, "D3D11CreateDevice"),
            NativeOwnerEntry.Family(D3D11, gpuDevice, "ID3D11Device"),
            NativeOwnerEntry.Family(D3D11, gpuTexture, "ID3D11Texture2D"),
            NativeOwnerEntry.Family(D3D11, gpuFence, "ID3D11Query"),
            NativeOwnerEntry.Family(
                D3D11,
                videoProcessor,
                "ID3D11VideoDevice",
                "ID3D11VideoContext",
                "ID3D11VideoProcessorEnumerator",
                "ID3D11VideoProcessor"),
            NativeOwnerEntry.Family(
                MediaFoundationPlatform,
                sinkWriter,
                "MFStartup",
                "MFShutdown",
                "MFCreateMediaType",
                "MFCreateAttributes",
                "MFCreateMemoryBuffer",
                "MFCreateSample",
                "MFCreateTrackedSample",
                "MFCreateDXGISurfaceBuffer",
                "MFCreateDXGIDeviceManager",
                "MFCreateFile",
                "IMFDXGIDeviceManager",
                "IMFByteStream"),
            NativeOwnerEntry.Family(MediaFoundationReadWrite, sinkWriter, "MFCreateSinkWriterFromURL", "IMFSinkWriter"),
            NativeOwnerEntry.Family(MediaFoundationReadWrite, mediaReader, "MFCreateSourceReaderFromURL", "IMFSourceReader"));
    }
}
