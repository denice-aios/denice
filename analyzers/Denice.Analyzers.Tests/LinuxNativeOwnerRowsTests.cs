// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// The Linux rows of the production native owner table (step 4, Linux): in <c>Denice.CrossPlatform.Linux.Hardware</c>
/// IEglGraphics owns libEGL and libGLESv2, ICudaDriver owns libcuda and libgstcuda, and IGstMedia owns the GStreamer,
/// GObject and GLib libraries and loads the packaged media libraries. The hardware assembly is enforced, so only an owner
/// class may make a native use, it holds no unsafe code, and it inherits none of the per-OS
/// <see cref="DesktopNativeInterop"/> lists. Run with the production analyzers.
/// </summary>
public class LinuxNativeOwnerRowsTests
{
    private const string Hardware = "Denice.CrossPlatform.Linux.Hardware";
    private const string PerOs = "Denice.CrossPlatform.Linux";
    private const string Desktop = Hardware + ".Desktop";
    private const string Recording = Hardware + ".Recording";

    // The production owner interfaces, declared the way the product declares them.
    private const string OwnerInterfaces = """
        namespace Denice.CrossPlatform.Linux.Hardware.Desktop { public interface IEglGraphics { } public interface IGpuTexture { } }
        namespace Denice.CrossPlatform.Linux.Hardware.Recording { public interface ICudaDriver { } public interface IGstMedia { } }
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
    public void EachLinuxRow_ResolvesToItsOwnerInTheHardwareAssembly(string library, string symbol, string ownerNamespace, string owner)
    {
        OwnerRow row = Assert.IsType<OwnerRow>(NativeOwners.Resolve(library, symbol));

        Assert.Equal(ownerNamespace, row.Namespace);
        Assert.Equal(owner, row.Name);
        Assert.True(row.Gate(CSharpCompilation.Create(Hardware)));
        Assert.False(row.Gate(CSharpCompilation.Create(PerOs)));
    }

    [Theory]
    [InlineData(NativeOwners.LibGstreamer, true)]
    [InlineData(NativeOwners.LibEgl, false)]
    [InlineData(NativeOwners.LibCuda, false)]
    public void OnlyTheGstreamerOwner_LoadsPackagedLibraries(string library, bool loadsPackaged) =>
        Assert.Equal(loadsPackaged, Assert.IsType<OwnerRow>(NativeOwners.Resolve(library, string.Empty)).LoadsPackagedLibrary);

    [Theory]
    [InlineData("libX11.so.6", "XOpenDisplay")]
    [InlineData("libpulse.so.0", "pa_stream_write")]
    [InlineData("libasound.so.2", "snd_pcm_writei")]
    [InlineData("libc.so.6", "mprotect")]
    public void TheWindowingAudioAndImagePatchingLibraries_HaveNoOwnerYet(string library, string symbol) =>
        Assert.Null(NativeOwners.Resolve(library, symbol));

    [Fact]
    public void EveryDn0104LinuxLibrary_IsOwnedOnlyByTheHardwareAssembly()
    {
        // DN0104's library list is a self-check against the table: every Linux GPU/media library has rows, and every row of
        // it is gated to the hardware assembly.
        HardwareInteropProfile linux = HardwareInteropProfile.All.Single(profile => string.Equals(profile.HardwareAssembly, Hardware, StringComparison.Ordinal));
        Compilation hardware = CSharpCompilation.Create(Hardware);

        Assert.All(linux.Libraries, library =>
        {
            ImmutableArray<NativeOwnerEntry> rows = NativeOwners.Table.Entries.Where(entry => string.Equals(entry.Library, library, StringComparison.Ordinal)).ToImmutableArray();
            Assert.NotEmpty(rows);
            Assert.All(rows, entry => Assert.True(entry.Owner.Gate(hardware)));
        });
    }

    [Theory]
    [InlineData(NativeOwners.LibEgl, "eglGetDisplay", Desktop, "IEglGraphics")]
    [InlineData(NativeOwners.LibCuda, "cuInit", Recording, "ICudaDriver")]
    [InlineData(NativeOwners.LibGstCuda, "gst_cuda_context_new", Recording, "ICudaDriver")]
    [InlineData(NativeOwners.LibGstreamer, "gst_pipeline_new", Recording, "IGstMedia")]
    [InlineData(NativeOwners.LibGObject, "g_value_init", Recording, "IGstMedia")]
    public async Task TheOwnerClassInTheHardwareAssembly_MayCallItsLibrary(string library, string entryPoint, string area, string owner) =>
        Assert.Empty(await RunDn0101Async(Import(area, owner, library, entryPoint), Hardware));

    [Theory]
    [InlineData(NativeOwners.LibEgl, "eglGetDisplay", Desktop, "")]
    [InlineData(NativeOwners.LibEgl, "eglGetDisplay", Desktop, "IGpuTexture")]
    [InlineData(NativeOwners.LibCuda, "cuInit", Recording, "IGstMedia")]
    [InlineData(NativeOwners.LibGstCuda, "gst_cuda_context_new", Recording, "IGstMedia")]
    [InlineData(NativeOwners.LibGstreamer, "gst_pipeline_new", Recording, "ICudaDriver")]
    [InlineData(NativeOwners.LibGlib, "g_free", Recording, "")]
    public async Task ANonOwnerClassInTheHardwareAssembly_CallingAnotherOwnersLibrary_IsReported(string library, string entryPoint, string area, string owner) =>
        AssertDeclarationAndCallReported(await RunDn0101Async(Import(area, owner, library, entryPoint), Hardware));

    [Fact]
    public async Task TheOwnerClassCompiledIntoThePerOsLibrary_IsNotTheOwner()
    {
        // The per-OS library is not enforced yet, so it keeps DesktopNativeInterop, which no longer names any Linux GPU or
        // media library: the import is reported there too.
        ImmutableArray<Diagnostic> diagnostics = await AnalyzerRunner.RunAsync<OsDivergentFilesystemOnlyInCrossPlatformAnalyzer>(
            Import(PerOs + ".Desktop", "IEglGraphics", NativeOwners.LibEgl, "eglGetDisplay"), PerOs);

        Assert.Equal(OsDivergentFilesystemOnlyInCrossPlatformAnalyzer.DiagnosticId, Assert.Single(diagnostics).Id);
    }

    [Fact]
    public async Task OnlyTheGstreamerOwner_MayLoadAComputedLibraryPath()
    {
        string media = Load(Recording, "IGstMedia");
        string egl = Load(Desktop, "IEglGraphics");

        Assert.Empty(await RunDn0101Async(media, Hardware));
        Assert.Equal(OsDivergentFilesystemOnlyInCrossPlatformAnalyzer.DiagnosticId, Assert.Single(await RunDn0101Async(egl, Hardware)).Id);
    }

    [Fact]
    public async Task AMarshalDelegateConversion_IsLegalOnlyInAnOwner()
    {
        string owner = Resolver(Desktop, "IEglGraphics");
        string texture = Resolver(Desktop, "IGpuTexture");

        Assert.Empty(await RunDn0101Async(owner, Hardware));
        Assert.Equal(OsDivergentFilesystemOnlyInCrossPlatformAnalyzer.DiagnosticId, Assert.Single(await RunDn0101Async(texture, Hardware)).Id);
    }

    [Theory]
    [InlineData("libX11.so.6", "XOpenDisplay", PerOs + ".Desktop")]
    [InlineData("libpulse.so.0", "pa_stream_write", PerOs + ".Browser")]
    public async Task TheHardwareAssembly_InheritsNoPerOsList(string library, string entryPoint, string perOsArea)
    {
        // Each of these is on Denice.CrossPlatform.Linux's DesktopNativeInterop list; the hardware assembly inherits none.
        Assert.Empty(await AnalyzerRunner.RunAsync<OsDivergentFilesystemOnlyInCrossPlatformAnalyzer>(Import(perOsArea, string.Empty, library, entryPoint), PerOs));

        AssertDeclarationAndCallReported(await RunDn0101Async(Import(Desktop, "IEglGraphics", library, entryPoint), Hardware));
        Assert.False(CrossPlatformBoundary.IsOsLibrary(Hardware));
    }

    [Fact]
    public async Task UnsafeCode_IsReportedInTheHardwareAssemblyEvenInAnOwner()
    {
        // The hardware assembly is not a *.Native assembly: the unsafe modifier and the pointer type are each reported.
        ImmutableArray<Diagnostic> reported = await AnalyzerRunner.RunAsync(new UnsafeOnlyInNativeOwnerAnalyzer(), Unsafe(Desktop, "IEglGraphics"), Hardware, allowUnsafe: true);

        Assert.Equal(2, reported.Length);
        Assert.All(reported, diagnostic => Assert.Equal(UnsafeOnlyInNativeOwnerAnalyzer.DiagnosticId, diagnostic.Id));
    }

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

    private static string OwnerNamespaceOf(string owner) => owner is "IEglGraphics" or "IGpuTexture" ? Desktop : Recording;

    private static Task<ImmutableArray<Diagnostic>> RunDn0101Async(string source, string assembly) =>
        AnalyzerRunner.RunAsync(new OsDivergentFilesystemOnlyInCrossPlatformAnalyzer(), source, assembly, allowUnsafe: true);

    private static void AssertDeclarationAndCallReported(ImmutableArray<Diagnostic> diagnostics)
    {
        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal(OsDivergentFilesystemOnlyInCrossPlatformAnalyzer.DiagnosticId, diagnostic.Id));
    }
}
