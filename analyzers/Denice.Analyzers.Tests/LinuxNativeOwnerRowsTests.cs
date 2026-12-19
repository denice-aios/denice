// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using static Denice.Analyzers.Tests.ProductionOwnerRows;

namespace Denice.Analyzers.Tests;

/// <summary>
/// The Linux rows of the production native owner table (step 4, Linux): in <c>Denice.CrossPlatform.Linux.Native</c>'s
/// hardware area
/// IEglGraphics owns libEGL and libGLESv2, ICudaDriver owns libcuda and libgstcuda, and IGstMedia owns the GStreamer,
/// GObject and GLib libraries and loads the packaged media libraries; in <c>Denice.CrossPlatform.Linux.Native</c> the X11,
/// PulseAudio, ALSA and loaded-image owners own theirs (step 10), ILibcFileCalls owns the recording file's openat and lseek,
/// and the shared desktop core's IProcessExits owns the pidfd calls; <c>Denice.CrossPlatform.Linux</c> owns none. Every one of these assemblies is enforced, so only an
/// owner class may make a native use. Run with the production analyzers.
/// </summary>
public class LinuxNativeOwnerRowsTests
{
    private const string HardwareNamespace = "Denice.CrossPlatform.Linux.Native.Hardware";
    private const string PerOs = "Denice.CrossPlatform.Linux";
    private const string LinuxNative = "Denice.CrossPlatform.Linux.Native";
    private const string Desktop = HardwareNamespace + ".Desktop";
    private const string Recording = HardwareNamespace + ".Recording";

    // The production owner interfaces, declared the way the product declares them.
    private const string OwnerInterfaces = """
        namespace Denice.CrossPlatform.Linux.Native.Hardware.Desktop { public interface IEglGraphics { } public interface IGpuTexture { } }
        namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording { public interface ICudaDriver { } public interface IGstMedia { } }
        namespace Denice.CrossPlatform.Linux.Native { public interface IX11Display { } public interface IPulseAudio { } public interface IAlsaPcm { } public interface IImagePatcher { } }
        """;

    [Theory]
    [InlineData(NativeOwners.LibEgl, "eglGetDisplay", Desktop, "IEglGraphics")]
    [InlineData(NativeOwners.LibEgl, "eglGetProcAddress", Desktop, "IEglGraphics")]
    [InlineData(NativeOwners.LibGles, "glFinish", Desktop, "IEglGraphics")]
    [InlineData(NativeOwners.LibCuda, "cuMemcpy2DUnaligned_v2", Recording, "ICudaDriver")]
    [InlineData(NativeOwners.LibGstCuda, "gst_cuda_allocator_alloc_wrapped", Recording, "ICudaDriver")]
    [InlineData(NativeOwners.LibGstCuda, "gst_context_new_cuda_context", Recording, "ICudaDriver")]
    [InlineData(NativeOwners.LibGstreamer, "gst_init_check", Recording, "IGstMedia")]
    [InlineData(NativeOwners.LibGstApp, "gst_app_src_push_buffer", Recording, "IGstMedia")]
    [InlineData(NativeOwners.LibGstVideo, "gst_video_info_new", Recording, "IGstMedia")]
    [InlineData(NativeOwners.LibGstGl, "gst_gl_context_new", Recording, "IGstMedia")]
    [InlineData(NativeOwners.LibGObject, "g_value_init", Recording, "IGstMedia")]
    [InlineData(NativeOwners.LibGlib, "g_free", Recording, "IGstMedia")]
    public void EachLinuxRow_ResolvesToItsOwnerInTheHardwareArea(string library, string symbol, string ownerNamespace, string owner)
    {
        OwnerRow row = Assert.IsType<OwnerRow>(NativeOwners.Resolve(library, symbol));

        Assert.Equal(ownerNamespace, row.Namespace);
        Assert.Equal(owner, row.Name);
        Assert.True(row.Gate(CSharpCompilation.Create(LinuxNative)));
        Assert.False(row.Gate(CSharpCompilation.Create(PerOs)));
    }

    [Theory]
    [InlineData(NativeOwners.LibGstreamer, true)]
    [InlineData(NativeOwners.LibEgl, false)]
    [InlineData(NativeOwners.LibCuda, false)]
    public void OnlyTheGstreamerOwner_LoadsPackagedLibraries(string library, bool loadsPackaged) =>
        Assert.Equal(loadsPackaged, Assert.IsType<OwnerRow>(NativeOwners.Resolve(library, string.Empty)).LoadsPackagedLibrary);

    [Theory]
    [InlineData(NativeOwners.LibX11, "XOpenDisplay", "IX11Display")]
    [InlineData(NativeOwners.LibX11, "XSetErrorHandler", "IX11Display")]
    [InlineData(NativeOwners.LibPulse, "pa_stream_write", "IPulseAudio")]
    [InlineData(NativeOwners.LibPulse, "pa_threaded_mainloop_new", "IPulseAudio")]
    [InlineData(NativeOwners.LibC, "gettimeofday", "IPulseAudio")]
    [InlineData(NativeOwners.LibC, "setenv", "IPulseAudio")]
    [InlineData(NativeOwners.LibAsound, "snd_pcm_writei", "IAlsaPcm")]
    [InlineData(NativeOwners.LibC, "dl_iterate_phdr", "IImagePatcher")]
    [InlineData(NativeOwners.LibC, "mprotect", "IImagePatcher")]
    [InlineData(NativeOwners.LibC, "getpagesize", "IImagePatcher")]
    [InlineData(NativeOwners.LibC, "dlsym", "IImagePatcher")]
    public void EachLinuxNativeRow_ResolvesToItsOwnerInTheNativeAssembly(string library, string symbol, string owner)
    {
        OwnerRow row = Assert.IsType<OwnerRow>(NativeOwners.Resolve(library, symbol));

        Assert.Equal(LinuxNative, row.Namespace);
        Assert.Equal(owner, row.Name);
        Assert.True(row.Gate(CSharpCompilation.Create(LinuxNative)));
        Assert.False(row.Gate(CSharpCompilation.Create(PerOs)));
    }

    [Theory]
    [InlineData("openat", LinuxNative, "ILibcFileCalls")]
    [InlineData("lseek", LinuxNative, "ILibcFileCalls")]
    [InlineData("syscall", NativeOwners.DesktopBrowserNamespace, NativeOwners.ProcessExitsName)]
    [InlineData("poll", NativeOwners.DesktopBrowserNamespace, NativeOwners.ProcessExitsName)]
    [InlineData("waitid", NativeOwners.DesktopBrowserNamespace, NativeOwners.ProcessExitsName)]
    [InlineData("close", NativeOwners.DesktopBrowserNamespace, NativeOwners.ProcessExitsName)]
    public void TheRecordingFileAndProcessExitCalls_AreOwnedInTheNativeAssemblyOnly(string symbol, string ownerNamespace, string owner)
    {
        OwnerRow row = Assert.IsType<OwnerRow>(NativeOwners.Resolve(NativeOwners.PosixLibC, symbol));

        Assert.Equal(ownerNamespace, row.Namespace);
        Assert.Equal(owner, row.Name);
        Assert.True(row.Gate(CSharpCompilation.Create(LinuxNative)));
        Assert.False(row.Gate(CSharpCompilation.Create(PerOs)));
        Assert.False(row.Gate(CSharpCompilation.Create(CrossPlatformBoundary.PosixName)));
    }

    [Fact]
    public void LibcOpen_StaysTheSharedLibcFileCallsOwner()
    {
        OwnerRow row = Assert.IsType<OwnerRow>(NativeOwners.Resolve(NativeOwners.PosixLibC, "open"));

        Assert.Equal("ILibcFiles", row.Name);
        Assert.True(row.Gate(CSharpCompilation.Create(CrossPlatformBoundary.PosixNativeName)));
        Assert.False(row.Gate(CSharpCompilation.Create(CrossPlatformBoundary.PosixName)));
        Assert.False(row.Gate(CSharpCompilation.Create(PerOs)));
    }

    [Theory]
    [InlineData(NativeOwners.LibX11, "XOpenDisplay", "IX11Display")]
    [InlineData(NativeOwners.LibPulse, "pa_stream_write", "IPulseAudio")]
    [InlineData(NativeOwners.LibC, "gettimeofday", "IPulseAudio")]
    [InlineData(NativeOwners.LibC, "setenv", "IPulseAudio")]
    [InlineData(NativeOwners.LibAsound, "snd_pcm_writei", "IAlsaPcm")]
    [InlineData(NativeOwners.LibC, "mprotect", "IImagePatcher")]
    [InlineData(NativeOwners.LibC, "dl_iterate_phdr", "IImagePatcher")]
    public async Task TheOwnerClassInTheNativeAssembly_MayCallItsLibrary_AndNoOtherClassMay(string library, string entryPoint, string owner)
    {
        Assert.Empty(await RunDn0101Async(Import(LinuxNative, owner, library, entryPoint), LinuxNative));
        AssertDeclarationAndCallReported(await RunDn0101Async(Import(LinuxNative, string.Empty, library, entryPoint), LinuxNative));

        // The per-OS library is enforced: no class there may make the call, even in its browser area.
        AssertDeclarationAndCallReported(await RunDn0101Async(Import(PerOs + ".Browser", string.Empty, library, entryPoint), PerOs));
    }

    [Fact]
    public void EveryDn0104LinuxLibrary_IsOwnedOnlyByTheNativeAssembly() =>
        AssertEveryDn0104LibraryIsOwnedOnlyBy(LinuxNative);

    [Theory]
    [InlineData(NativeOwners.LibEgl, "eglGetDisplay", Desktop, "IEglGraphics")]
    [InlineData(NativeOwners.LibCuda, "cuInit", Recording, "ICudaDriver")]
    [InlineData(NativeOwners.LibGstCuda, "gst_cuda_context_new", Recording, "ICudaDriver")]
    [InlineData(NativeOwners.LibGstreamer, "gst_pipeline_new", Recording, "IGstMedia")]
    [InlineData(NativeOwners.LibGObject, "g_value_init", Recording, "IGstMedia")]
    public async Task TheOwnerClassInTheHardwareArea_MayCallItsLibrary(string library, string entryPoint, string area, string owner) =>
        Assert.Empty(await RunDn0101Async(Import(area, owner, library, entryPoint), LinuxNative));

    [Theory]
    [InlineData(NativeOwners.LibEgl, "eglGetDisplay", Desktop, "")]
    [InlineData(NativeOwners.LibEgl, "eglGetDisplay", Desktop, "IGpuTexture")]
    [InlineData(NativeOwners.LibCuda, "cuInit", Recording, "IGstMedia")]
    [InlineData(NativeOwners.LibGstCuda, "gst_cuda_context_new", Recording, "IGstMedia")]
    [InlineData(NativeOwners.LibGstreamer, "gst_pipeline_new", Recording, "ICudaDriver")]
    [InlineData(NativeOwners.LibGlib, "g_free", Recording, "")]
    public async Task ANonOwnerClassInTheHardwareArea_CallingAnotherOwnersLibrary_IsReported(string library, string entryPoint, string area, string owner) =>
        AssertDeclarationAndCallReported(await RunDn0101Async(Import(area, owner, library, entryPoint), LinuxNative));

    [Fact]
    public async Task TheOwnerClassCompiledIntoThePerOsLibrary_IsNotTheOwner() =>
        AssertDeclarationAndCallReported(await RunDn0101Async(Import(PerOs + ".Desktop", "IEglGraphics", NativeOwners.LibEgl, "eglGetDisplay"), PerOs));

    [Fact]
    public async Task OnlyTheGstreamerOwner_MayLoadAComputedLibraryPath()
    {
        string media = Load(Recording, "IGstMedia");
        string egl = Load(Desktop, "IEglGraphics");

        Assert.Empty(await RunDn0101Async(media, LinuxNative));
        Assert.Equal(OsDivergentFilesystemOnlyInCrossPlatformAnalyzer.DiagnosticId, Assert.Single(await RunDn0101Async(egl, LinuxNative)).Id);
    }

    [Fact]
    public async Task AMarshalDelegateConversion_IsLegalOnlyInAnOwner()
    {
        string owner = Resolver(Desktop, "IEglGraphics");
        string texture = Resolver(Desktop, "IGpuTexture");

        Assert.Empty(await RunDn0101Async(owner, LinuxNative));
        Assert.Equal(OsDivergentFilesystemOnlyInCrossPlatformAnalyzer.DiagnosticId, Assert.Single(await RunDn0101Async(texture, LinuxNative)).Id);
    }

    [Theory]
    [InlineData("libc.so.6", "mprotect")]
    [InlineData("libc.so.6", "dl_iterate_phdr")]
    public async Task TheImagePatchingCalls_AreReportedOutsideTheirNativeOwner(string library, string entryPoint)
    {
        // The image walk and slot rewrite are IImagePatcher's alone: neither the hardware owners nor the per-OS
        // library may make them.
        AssertDeclarationAndCallReported(await RunDn0101Async(Import(Desktop, "IEglGraphics", library, entryPoint), LinuxNative));
        AssertDeclarationAndCallReported(await RunDn0101Async(Import(PerOs + ".Browser", "IImagePatcher", library, entryPoint), PerOs));
        Assert.False(CrossPlatformBoundary.IsOsLibrary(LinuxNative));
    }

    // The hardware area stays free of pointer code (the Native.Hardware namespaces): in an owner and in a class that owns no
    // library alike, the unsafe modifier and the pointer type are each reported.
    [Fact]
    public Task UnsafeCode_InTheHardwareArea_IsReported_EvenInAnOwner() =>
        NativeOwnerFixture.AssertUnsafeReportedInEach(LinuxNative, Unsafe(Desktop, "IEglGraphics"), Unsafe(Desktop, string.Empty));

    private static string Import(string area, string owner, string library, string entryPoint) => OwnerInterfaces + $$"""

        namespace {{area}}
        {
            using System.Runtime.InteropServices;

            public sealed class Subject{{Implements(owner)}}
            {
                [DllImport("{{library}}", EntryPoint = "{{entryPoint}}")]
                private static extern void Native();
                public void Run() => Native();
            }
        }
        """;

    private static string Load(string area, string owner) => OwnerInterfaces + $$"""

        namespace {{area}}
        {
            using System.Runtime.InteropServices;

            public sealed class Subject{{Implements(owner)}}
            {
                public System.IntPtr Load(string directory) => NativeLibrary.Load(System.IO.Path.Combine(directory, "libgstreamer-1.0.so.0"));
            }
        }
        """;

    private static string Resolver(string area, string owner) => OwnerInterfaces + $$"""

        namespace {{area}}
        {
            using System.Runtime.InteropServices;

            public sealed class Subject{{Implements(owner)}}
            {
                public delegate void Finish();

                public Finish Resolve(System.IntPtr pointer) => Marshal.GetDelegateForFunctionPointer<Finish>(pointer);
            }
        }
        """;

    private static string Unsafe(string area, string owner) => OwnerInterfaces + $$"""

        namespace {{area}}
        {
            public sealed class Subject{{Implements(owner)}}
            {
                public unsafe int Read(int* value) => *value;
            }
        }
        """;

    private static string Implements(string owner) =>
        string.IsNullOrEmpty(owner) ? string.Empty : " : " + OwnerNamespaceOf(owner) + "." + owner;

    private static string OwnerNamespaceOf(string owner) => owner switch
    {
        "IEglGraphics" or "IGpuTexture" => Desktop,
        "IX11Display" or "IPulseAudio" or "IAlsaPcm" or "IImagePatcher" => LinuxNative,
        _ => Recording,
    };
}
