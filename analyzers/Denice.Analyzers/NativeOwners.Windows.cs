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

    /// <summary>The WinRT and COM base library, whose activation functions the audio redirection proof observes.</summary>
    internal const string Combase = "combase.dll";

    /// <summary>The multimedia library, whose wave-out functions libcef.dll's redirected imports replace.</summary>
    internal const string WinMM = "winmm";

    /// <summary>The audio endpoint library (MMDevAPI), whose exports the audio redirection proof resolves.</summary>
    internal const string MMDevApi = "mmdevapi.dll";

    /// <summary>The kernel library, as the process-module and image-patching imports name it.</summary>
    internal const string Kernel32 = "kernel32";

    /// <summary>The kernel library, as the filesystem imports name it (bound from System32 only).</summary>
    internal const string Kernel32Dll = "kernel32.dll";

    /// <summary>The Authenticode verification library.</summary>
    internal const string WinTrust = "wintrust.dll";

    /// <summary>The advanced Windows services library, whose registry reads the system-information owner makes.</summary>
    internal const string Advapi32 = "advapi32.dll";

    private const string HardwareDesktopNamespace = CrossPlatformBoundary.WindowsHardwareNamespace + ".Desktop";
    private const string HardwareRecordingNamespace = CrossPlatformBoundary.WindowsHardwareNamespace + ".Recording";
    private const string WindowsNativeNamespace = CrossPlatformBoundary.WindowsNativeName;

    // Each library (or symbol family) has one owner. Denice.CrossPlatform.Windows is enforced like every assembly: every
    // native use and all unsafe code of the browser audio, the window procedure and the proof is in an owner in
    // Denice.CrossPlatform.Windows.Native (S6640 option (a), core-layering design §3). There, user32 and shcore are
    // IWin32Window's (with the window procedure); ole32 and combase are IComRuntime's (with the COM wrappers, vtable calls,
    // borrowed COM memory and libcef.dll's activation replacements); kernel32's module lookup, page protection and ordinal
    // lookup, and mmdevapi.dll's exports, are IImagePatcher's (with libcef.dll's mapped image and slot rewrite); and winmm
    // is IWaveOutHooks' (libcef.dll's wave-out replacements, which call no real WINMM function). The kernel32.dll file
    // calls and wintrust.dll are the filesystem owner's (WindowsFileSystem, IPlatformFileSystem), and kernel32.dll's
    // GetSystemFirmwareTable (the machine model), IsWow64Process2 (the machine's architecture) and
    // GetLogicalProcessorInformationEx (the cores), and advapi32.dll's RegGetValueW (the OS and processor registry values),
    // are the system-information owner's (WindowsSystem, IPlatformSystem), both in Denice.CrossPlatform.Windows.
    // ANGLE is imported directly, so its whole library is IAngle's. Direct3D 11, DXGI and Media Foundation are reached
    // through the managed Vortice bindings, which call each library's exports and its COM objects' methods; a family's
    // symbols are the exports an owner calls and the COM interface of the object that owner wraps (creates, holds and
    // releases), so every export and every wrapped object kind has exactly one owner. The rows are built inside the method,
    // not in static fields: the production Table is a static initializer in another partial file, and static initializers of
    // different partial files run in no defined order.
    private static ImmutableArray<NativeOwnerEntry> WindowsEntries()
    {
        Func<Compilation, bool> inWindowsNative = OwnerClass.InAssembly(CrossPlatformBoundary.WindowsNativeName);

        // Denice.CrossPlatform.Windows.Native: the non-GPU owners the per-OS assembly reaches the operating system through.
        OwnerRow win32Window = OwnerRow.Of(WindowsNativeNamespace, "IWin32Window", inWindowsNative);
        OwnerRow comRuntime = OwnerRow.Of(WindowsNativeNamespace, "IComRuntime", inWindowsNative);
        OwnerRow imagePatcher = OwnerRow.Of(WindowsNativeNamespace, "IImagePatcher", inWindowsNative);

        // Denice.CrossPlatform.Windows: the pre-existing filesystem owner.
        OwnerRow fileSystem = OwnerRow.Of(
            ContractInterfaces.PlatformFileSystem[0].Namespace,
            ContractInterfaces.PlatformFileSystem[0].Name,
            OwnerClass.InAssembly(CrossPlatformBoundary.WindowsName));

        // Denice.CrossPlatform.Windows: the system-information owner.
        OwnerRow platformSystem = PlatformSystemIn(CrossPlatformBoundary.WindowsName);

        // Denice.CrossPlatform.Windows: the exit signal of a watched process (its handle).
        OwnerRow processExits = OwnerRow.Of(DesktopBrowserNamespace, ProcessExitsName, OwnerClass.InAssembly(CrossPlatformBoundary.WindowsName));

        return ImmutableArray.Create(
            NativeOwnerEntry.WholeLibrary(User32, win32Window),
            NativeOwnerEntry.WholeLibrary(Shcore, win32Window),
            NativeOwnerEntry.WholeLibrary(Ole32, comRuntime),
            NativeOwnerEntry.WholeLibrary(Combase, comRuntime),
            NativeOwnerEntry.Family(Kernel32, imagePatcher, "GetModuleHandleW", "VirtualProtect", "GetProcAddress"),
            NativeOwnerEntry.WholeLibrary(MMDevApi, imagePatcher),
            NativeOwnerEntry.WholeLibrary(WinMM, OwnerRow.Of(WindowsNativeNamespace, "IWaveOutHooks", inWindowsNative)),
            NativeOwnerEntry.Family(Kernel32Dll, fileSystem, "CreateFileW", "DeviceIoControl", "LockFileEx", "GetFileInformationByHandleEx"),
            NativeOwnerEntry.WholeLibrary(WinTrust, fileSystem),
            NativeOwnerEntry.Family(
                Kernel32Dll,
                platformSystem,
                "GetSystemFirmwareTable",
                "IsWow64Process2",
                "GetLogicalProcessorInformationEx"),
            NativeOwnerEntry.Family(Advapi32, platformSystem, "RegGetValueW"),
            NativeOwnerEntry.Family(Kernel32Dll, processExits, "OpenProcess", "WaitForSingleObject", "GetExitCodeProcess", "CloseHandle"))
            .AddRange(WindowsHardwareEntries());
    }

    // Denice.CrossPlatform.Windows.Hardware's rows (built in a method for the same reason as WindowsEntries).
    private static ImmutableArray<NativeOwnerEntry> WindowsHardwareEntries()
    {
        Func<Compilation, bool> inWindowsHardware = OwnerClass.InAssembly(CrossPlatformBoundary.WindowsHardwareName);

        // Denice.CrossPlatform.Windows.Hardware: the GPU, graphics and video-encode owners (DN0104's Windows library).
        OwnerRow Desktop(string name) => OwnerRow.Of(HardwareDesktopNamespace, name, inWindowsHardware);
        OwnerRow Recording(string name) => OwnerRow.Of(HardwareRecordingNamespace, name, inWindowsHardware);
        OwnerRow graphicsAdapters = Desktop("IGraphicsAdapters");
        OwnerRow sinkWriter = Recording("ISinkWriter");

        return ImmutableArray.Create(
            NativeOwnerEntry.WholeLibrary(Angle, Desktop("IAngle")),
            NativeOwnerEntry.Family(Dxgi, graphicsAdapters, "CreateDXGIFactory1", "IDXGIFactory1"),
            NativeOwnerEntry.Family(D3D11, graphicsAdapters, "D3D11CreateDevice"),
            NativeOwnerEntry.Family(D3D11, Desktop("IGpuDevice"), "ID3D11Device"),
            NativeOwnerEntry.Family(D3D11, Desktop("IGpuTexture"), "ID3D11Texture2D"),
            NativeOwnerEntry.Family(D3D11, Desktop("IGpuFence"), "ID3D11Query"),
            NativeOwnerEntry.Family(D3D11, Desktop("IGpuSharedFence"), "ID3D11Fence"),
            NativeOwnerEntry.Family(
                D3D11,
                Recording("IVideoProcessor"),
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
            NativeOwnerEntry.Family(MediaFoundationReadWrite, Recording("IMediaReader"), "MFCreateSourceReaderFromURL", "IMFSourceReader"));
    }
}
