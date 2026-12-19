// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

public class OsDivergentFilesystemOnlyInCrossPlatformAnalyzerTests
{
    private const string SetUnixFileModeSource = """
        using System.IO;

        public class Sample
        {
            public void Chmod(string path) => File.SetUnixFileMode(path, UnixFileMode.UserRead);
        }
        """;

    private const string CreateSymbolicLinkSource = """
        using System.IO;

        public class Sample
        {
            public void Link(string a, string b) => Directory.CreateSymbolicLink(a, b);
        }
        """;

    private const string MarshalSource = """
        using System.Runtime.InteropServices;

        public class Sample
        {
            public int LastError() => Marshal.GetLastPInvokeError();
        }
        """;

    // The single-owner proof: a stub owning interface in Denice.Abstractions, and TWO classes in the SAME
    // assembly — the owner implementing IPlatformFileSystem (its File.SetUnixFileMode is exempt) and a sibling that
    // does not implement it (its Directory.CreateSymbolicLink is RED). This proves the tightening from the
    // CrossPlatform-libraries assembly-set exemption to the owner classes.
    private const string OwnerAndSiblingSource = """
        using System.IO;

        namespace Denice.Abstractions.Contracts
        {
            public interface IPlatformFileSystem { }
        }

        namespace CrossPlatform
        {
            public sealed class PosixFileSystem : Denice.Abstractions.Contracts.IPlatformFileSystem
            {
                public void Chmod(string path) => File.SetUnixFileMode(path, UnixFileMode.UserRead);
            }

            public sealed class Sibling
            {
                public void Link(string a, string b) => Directory.CreateSymbolicLink(a, b);
            }
        }
        """;

    // The system-information owner proof: the class implementing ISystemControl, libc sysctlbyname's owner in the native
    // owner table, and a sibling in the same area, each making one native call.
    private const string PlatformSystemOwnerAndSiblingSource = """
        using System.Runtime.InteropServices;

        namespace Denice.CrossPlatform.MacOS.Native
        {
            public interface ISystemControl { }

            public sealed class SystemControl : ISystemControl
            {
                public int Model() => OwnerSysctl("hw.model");

                [DllImport("libc", EntryPoint = "sysctlbyname")]
                private static extern int OwnerSysctl(string name);
            }

            public sealed class Sibling
            {
                public int Model() => SiblingSysctl("hw.model");

                [DllImport("libc", EntryPoint = "sysctlbyname")]
                private static extern int SiblingSysctl(string name);
            }
        }
        """;

    // The shared helper class Denice.CrossPlatform.PortableFileSystem — NOT an owner under
    // ag0101-one-owner-per-os. Its static OS-divergent call (File.SetUnixFileMode) is RED everywhere, including inside a
    // CrossPlatform.* platform library: the shared-helper carve-out is gone, so its divergent logic must move into the
    // one per-OS class. Uses a static member DN0101 still owns after the shrink (the *Info instance members and
    // construction moved to DN0011, fileinfo-abstraction-stays-in-ag0011).
    private const string SharedHelperOnlySource = """
        using System.IO;

        namespace Denice.CrossPlatform
        {
            public static class PortableFileSystem
            {
                public static void Chmod(string path) => File.SetUnixFileMode(path, UnixFileMode.UserRead);
            }
        }
        """;

    // Just the IPlatformFileSystem implementer, no sibling — so the ONE diagnostic (or its absence) is the owner's own
    // SetUnixFileMode. Used to prove the interface owner is exempt only inside a CrossPlatform.* platform library and
    // RED (self-grant blocked) in any other assembly, closing the round-2 hole where implementing IPlatformFileSystem
    // exempted the class in ANY assembly.
    private const string PlatformFileSystemOwnerOnlySource = """
        using System.IO;

        namespace Denice.Abstractions.Contracts
        {
            public interface IPlatformFileSystem { }
        }

        namespace CrossPlatform
        {
            public sealed class PosixFileSystem : Denice.Abstractions.Contracts.IPlatformFileSystem
            {
                public void Chmod(string path) => File.SetUnixFileMode(path, UnixFileMode.UserRead);
            }
        }
        """;

    [Fact]
    public async Task SetUnixFileMode_OutsideCrossPlatform_IsReported()
    {
        Diagnostic diagnostic = Assert.Single(
            await AnalyzerRunner.RunAsync<OsDivergentFilesystemOnlyInCrossPlatformAnalyzer>(SetUnixFileModeSource, "Denice.Engine"));
        Assert.Equal("DN0101", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
    }

    [Fact]
    public async Task LinkTargetRead_IsNotReported_ItBelongsToDN0011()
    {
        // After the shrink, the *Info instance member LinkTarget is owned wholesale by the wrapper interfaces under
        // DN0011 (fileinfo-abstraction-stays-in-ag0011), not by DN0101 — so DN0101 no longer reports it.
        Assert.Empty(
            await AnalyzerRunner.RunAsync<OsDivergentFilesystemOnlyInCrossPlatformAnalyzer>(
                SharedAnalyzerSources.LinkTargetSource, "Denice.Engine"));
    }

    [Fact]
    public async Task InfoConstruction_IsNotReported_ItBelongsToDN0011()
    {
        // After the shrink, a raw new FileInfo / new DirectoryInfo is owned wholesale by IFileInfo/IDirectoryInfo under
        // DN0011, not DN0101 — so DN0101 no longer reports the construction.
        const string source = """
            using System.IO;

            public class Sample
            {
                public FileInfo File(string path) => new FileInfo(path);
                public DirectoryInfo Dir(string path) => new DirectoryInfo(path);
            }
            """;

        Assert.Empty(
            await AnalyzerRunner.RunAsync<OsDivergentFilesystemOnlyInCrossPlatformAnalyzer>(source, "Denice.Engine"));
    }

    [Fact]
    public async Task CreateSymbolicLink_OutsideCrossPlatform_IsReported()
    {
        Diagnostic diagnostic = Assert.Single(
            await AnalyzerRunner.RunAsync<OsDivergentFilesystemOnlyInCrossPlatformAnalyzer>(CreateSymbolicLinkSource, "Denice.Engine"));
        Assert.Equal("DN0101", diagnostic.Id);
    }

    [Fact]
    public async Task Marshal_OutsideCrossPlatform_IsReported()
    {
        Diagnostic diagnostic = Assert.Single(
            await AnalyzerRunner.RunAsync<OsDivergentFilesystemOnlyInCrossPlatformAnalyzer>(MarshalSource, "Denice.Engine"));
        Assert.Equal("DN0101", diagnostic.Id);
    }

    [Fact]
    public async Task OwnerImplementingInterface_IsExempt_SiblingInSameAssembly_IsStillReported()
    {
        // one-owner-class-per-primitive: only a class implementing IPlatformFileSystem is exempt, resolved
        // structurally. Compiled into a per-OS library to prove assembly membership no longer grants the exemption —
        // the owner's File.SetUnixFileMode is clean, but the sibling's Directory.CreateSymbolicLink in the SAME
        // assembly is still RED.
        Diagnostic diagnostic = Assert.Single(
            await AnalyzerRunner.RunAsync<OsDivergentFilesystemOnlyInCrossPlatformAnalyzer>(
                OwnerAndSiblingSource, "Denice.CrossPlatform.MacOS"));
        Assert.Equal("DN0101", diagnostic.Id);
        Assert.Contains(
            "CreateSymbolicLink", AnalyzerRunner.SpanText(OwnerAndSiblingSource, diagnostic), System.StringComparison.Ordinal);
    }

    [Fact]
    public async Task SystemControlOwner_MayMakeItsNativeCall_ASiblingInTheSameArea_IsStillReported()
    {
        // The class implementing ISystemControl owns libc sysctlbyname (the macOS system-information reads, its row in the
        // native owner table); another class in the same area declaring and making the same call is RED at both.
        ImmutableArray<Diagnostic> diagnostics =
            await AnalyzerRunner.RunAsync<OsDivergentFilesystemOnlyInCrossPlatformAnalyzer>(PlatformSystemOwnerAndSiblingSource, "Denice.CrossPlatform.MacOS.Native");
        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal("DN0101", diagnostic.Id));
        Assert.Contains(diagnostics, diagnostic => AnalyzerRunner.SpanText(PlatformSystemOwnerAndSiblingSource, diagnostic).Contains("SiblingSysctl(\"hw.model\")", System.StringComparison.Ordinal));
        Assert.DoesNotContain(diagnostics, diagnostic => AnalyzerRunner.SpanText(PlatformSystemOwnerAndSiblingSource, diagnostic).Contains("Owner", System.StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Denice.CrossPlatform.MacOS")]
    [InlineData("Denice.Engine")]
    [InlineData("Denice.CrossPlatform")]
    public async Task SystemControlOwner_OutsideTheMacOsNativeAssembly_IsReported_SelfGrantBlocked(string assembly)
    {
        // The row's conjunction: implementing ISystemControl grants nothing outside Denice.CrossPlatform.MacOS.Native, so
        // both native calls are RED (with their declarations).
        ImmutableArray<Diagnostic> diagnostics = await AnalyzerRunner.RunAsync<OsDivergentFilesystemOnlyInCrossPlatformAnalyzer>(PlatformSystemOwnerAndSiblingSource, assembly);
        Assert.All(diagnostics, diagnostic => Assert.Equal("DN0101", diagnostic.Id));
        Assert.Contains(diagnostics, diagnostic => AnalyzerRunner.SpanText(PlatformSystemOwnerAndSiblingSource, diagnostic).Contains("OwnerSysctl(\"hw.model\")", System.StringComparison.Ordinal));
        Assert.Contains(diagnostics, diagnostic => AnalyzerRunner.SpanText(PlatformSystemOwnerAndSiblingSource, diagnostic).Contains("SiblingSysctl(\"hw.model\")", System.StringComparison.Ordinal));
    }

    [Fact]
    public async Task PlatformSystemOwner_DoesNotOwnTheFilesystemDivergentMembers()
    {
        // The IPlatformSystem implementer owns only native interop; File.SetUnixFileMode stays the filesystem owner's.
        const string source = """
            using System.IO;

            namespace Denice.Abstractions.Contracts
            {
                public interface IPlatformSystem { }
            }

            namespace Denice.CrossPlatform.Posix
            {
                public sealed class PosixSystem : Denice.Abstractions.Contracts.IPlatformSystem
                {
                    public void Chmod(string path) => File.SetUnixFileMode(path, UnixFileMode.UserRead);
                }
            }
            """;

        Diagnostic diagnostic = Assert.Single(await AnalyzerRunner.RunAsync<OsDivergentFilesystemOnlyInCrossPlatformAnalyzer>(source, "Denice.CrossPlatform.MacOS"));
        Assert.Contains("SetUnixFileMode", AnalyzerRunner.SpanText(source, diagnostic), System.StringComparison.Ordinal);
    }

    [Fact]
    public async Task PlatformFileSystemOwner_InNonCrossPlatformAssembly_IsReported_SelfGrantBlocked()
    {
        // FIX 1 (DN0101 interface self-grant): implementing IPlatformFileSystem is not enough — the class must also
        // compile into one of the three per-OS implementation libraries (.MacOS/.Linux/.Windows). Declared in
        // Denice.Engine, the owner's own File.SetUnixFileMode is RED, closing the round-2 hole where the interface
        // implementer self-granted in any assembly.
        Diagnostic diagnostic = Assert.Single(
            await AnalyzerRunner.RunAsync<OsDivergentFilesystemOnlyInCrossPlatformAnalyzer>(
                PlatformFileSystemOwnerOnlySource, "Denice.Engine"));
        Assert.Equal("DN0101", diagnostic.Id);
        Assert.Contains(
            "SetUnixFileMode", AnalyzerRunner.SpanText(PlatformFileSystemOwnerOnlySource, diagnostic), System.StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Denice.CrossPlatform.Posix.Native")]
    [InlineData("Denice.Desktop.Native")]
    public async Task PlatformFileSystemOwner_InASharedNativeLibrary_IsReported(string assembly)
    {
        // A shared .Native assembly holds native owners only, never the file system's owner: implementing
        // IPlatformFileSystem there grants no OS-divergent filesystem member.
        Diagnostic diagnostic = Assert.Single(
            await AnalyzerRunner.RunAsync<OsDivergentFilesystemOnlyInCrossPlatformAnalyzer>(PlatformFileSystemOwnerOnlySource, assembly));
        Assert.Equal("DN0101", diagnostic.Id);
    }

    [Fact]
    public async Task PlatformFileSystemOwner_InCrossPlatformLibrary_IsExempt()
    {
        // The same IPlatformFileSystem implementer compiled into a real per-OS implementation library (.MacOS) stays
        // exempt: both halves of the conjunction pass. This is the per-OS exemption the ag0101-one-owner-per-os fix
        // keeps green.
        Assert.Empty(
            await AnalyzerRunner.RunAsync<OsDivergentFilesystemOnlyInCrossPlatformAnalyzer>(
                PlatformFileSystemOwnerOnlySource, "Denice.CrossPlatform.MacOS"));
    }

    [Fact]
    public async Task PlatformFileSystemOwner_InCoreCrossPlatformAssembly_IsReported()
    {
        // ag0101-one-owner-per-os: the owner exemption is the THREE per-OS implementation libraries
        // (.MacOS/.Linux/.Windows), NOT the core Denice.CrossPlatform contract assembly — home of
        // PortableFileSystem. A class implementing IPlatformFileSystem compiled into the CORE assembly (name
        // exactly "Denice.CrossPlatform") does NOT self-grant: its raw File.SetUnixFileMode is RED. This closes the
        // latent hole where the earlier four-library assembly gate (IsCrossPlatformLibrary) exempted a core-assembly
        // implementer, reopening the shared-helper escape this work closed.
        Diagnostic diagnostic = Assert.Single(
            await AnalyzerRunner.RunAsync<OsDivergentFilesystemOnlyInCrossPlatformAnalyzer>(
                PlatformFileSystemOwnerOnlySource, "Denice.CrossPlatform"));
        Assert.Equal("DN0101", diagnostic.Id);
        Assert.Contains(
            "SetUnixFileMode", AnalyzerRunner.SpanText(PlatformFileSystemOwnerOnlySource, diagnostic), System.StringComparison.Ordinal);
    }

    [Fact]
    public async Task PortableFileSystem_InCrossPlatformLibrary_IsReported_NoSharedHelperCarveOut()
    {
        // ag0101-one-owner-per-os: the shared helper PortableFileSystem is no longer an owner. Even compiled into
        // a real CrossPlatform.* platform library, its File.SetUnixFileMode call is RED — the shared-helper carve-out is
        // gone, so its divergent logic must move into the one per-OS class implementing IPlatformFileSystem. This is the
        // RED that forces PortableFileSystem's divergent calls out.
        Diagnostic diagnostic = Assert.Single(
            await AnalyzerRunner.RunAsync<OsDivergentFilesystemOnlyInCrossPlatformAnalyzer>(
                SharedHelperOnlySource, "Denice.CrossPlatform.MacOS"));
        Assert.Equal("DN0101", diagnostic.Id);
        Assert.Contains(
            "SetUnixFileMode", AnalyzerRunner.SpanText(SharedHelperOnlySource, diagnostic), System.StringComparison.Ordinal);
    }

    [Fact]
    public async Task PortableFileSystem_InNonCrossPlatformAssembly_IsReported()
    {
        // The same helper is RED in any non-platform assembly too — it is never exempt.
        Diagnostic diagnostic = Assert.Single(
            await AnalyzerRunner.RunAsync<OsDivergentFilesystemOnlyInCrossPlatformAnalyzer>(
                SharedHelperOnlySource, "Denice.Engine"));
        Assert.Equal("DN0101", diagnostic.Id);
    }

    [Fact]
    public async Task ReadingUnixFileModeEnumValue_IsNotReported()
    {
        // Reading an enum value as data is a legal edge — the UnixFileMode enum itself is not the File member.
        const string source = """
            using System.IO;

            public class Sample
            {
                public UnixFileMode Bits() => UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<OsDivergentFilesystemOnlyInCrossPlatformAnalyzer>(source, "Denice.Engine"));
    }

    [Fact]
    public async Task OsUniformFileCall_IsNotReported_ItBelongsToDN0011()
    {
        const string source = """
            using System.IO;

            public class Sample
            {
                public bool Check(string path) => File.Exists(path);
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<OsDivergentFilesystemOnlyInCrossPlatformAnalyzer>(source, "Denice.Engine"));
    }

    [Theory]
    [InlineData("Denice.CrossPlatform.MacOS", "Denice.CrossPlatform.MacOS.Recording", "/System/Library/Frameworks/AVFoundation.framework/AVFoundation", "AVMakeRectWithAspectRatioInsideRect")]
    [InlineData("Denice.CrossPlatform.MacOS", "Denice.CrossPlatform.MacOS.Desktop", "/usr/lib/libSystem.B.dylib", "memmove")]
    [InlineData("Denice.CrossPlatform.MacOS", "Denice.CrossPlatform.MacOS.Desktop", "/usr/lib/libSystem.B.dylib", "unlink")]
    [InlineData("Denice.CrossPlatform.MacOS", "Denice.CrossPlatform.MacOS.Browser", "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox", "AudioOutputUnitStart")]
    [InlineData("Denice.CrossPlatform.MacOS", "Denice.CrossPlatform.MacOS.Browser", "/usr/lib/libSystem.B.dylib", "vm_protect")]
    [InlineData("Denice.CrossPlatform.MacOS", "Denice.CrossPlatform.MacOS.Browser", "/usr/lib/libSystem.B.dylib", "_dyld_get_image_header")]
    [InlineData("Denice.CrossPlatform.MacOS", "Denice.CrossPlatform.MacOS.Browser", "/usr/lib/libSystem.B.dylib", "unlink")]
    [InlineData("Denice.CrossPlatform.MacOS", "Denice.CrossPlatform.MacOS.Desktop", "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox", "AudioOutputUnitStart")]
    [InlineData("Denice.CrossPlatform.MacOS", "Denice.CrossPlatform.MacOS.Desktop", "/usr/lib/libSystem.B.dylib", "vm_protect")]
    [InlineData("Denice.CrossPlatform.MacOS", "Denice.CrossPlatform.MacOS.Desktop", "unknown", "call")]
    [InlineData("Denice.CrossPlatform.MacOS", "Denice.CrossPlatform.MacOS.Sibling", "/System/Library/Frameworks/AVFoundation.framework/AVFoundation", "call")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Desktop", "av_libglesv2", "EGL_Initialize")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Desktop", "av_libglesv2", "unknown_entry")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Desktop", "av_libglesv2", "EGL_Initialize")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Desktop", "/System/Library/Frameworks/Metal.framework/Metal", "MTLCreateSystemDefaultDevice")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Desktop", "/usr/lib/libobjc.A.dylib", "objc_msgSend")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Desktop", "/usr/lib/libSystem.B.dylib", "memmove")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Desktop", "/usr/lib/libobjc.A.dylib", "objc_msgSend")]
    [InlineData("Denice.CrossPlatform.MacOS", "Denice.CrossPlatform.MacOS.Desktop", "/usr/lib/libobjc.A.dylib", "objc_msgSend")]
    [InlineData("Denice.CrossPlatform.MacOS", "Denice.CrossPlatform.MacOS.Recording", "/System/Library/Frameworks/CoreMedia.framework/CoreMedia", "CMClockGetTime")]
    [InlineData("Denice.CrossPlatform.MacOS", "Denice.CrossPlatform.MacOS.Desktop", "/System/Library/Frameworks/Foundation.framework/Foundation", "NSLog")]
    [InlineData("Denice.CrossPlatform.MacOS", "Denice.CrossPlatform.MacOS.Desktop", "/System/Library/Frameworks/Foundation.framework/Foundation", "NSStringFromClass")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Desktop", "libEGL.so.1", "eglInitialize")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Browser", "libGLESv2.so.2", "glFinish")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Desktop", "libX11.so.6", "XOpenDisplay")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Recording", "libgstreamer-1.0.so.0", "gst_plugin_get_filename")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Recording", "libgstgl-1.0.so.0", "gst_gl_context_new")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Recording", "libgstgl-1.0.so.0", "gst_gl_context_create")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Recording", "libgstgl-1.0.so.0", "gst_gl_context_can_share")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Recording", "libgstcuda-1.0.so.0", "gst_cuda_allocator_alloc_wrapped")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Recording", "libgstvideo-1.0.so.0", "gst_video_info_new")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Recording", "libgstvideo-1.0.so.0", "gst_video_info_set_format")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Recording", "libgstvideo-1.0.so.0", "unknown_video_symbol")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Recording", "libgstcuda-1.0.so.0", "gst_cuda_allocator_alloc_wrapped")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Recording", "libgobject-2.0.so.0", "g_value_get_uint")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Recording", "libgobject-2.0.so.0", "unknown_gobject_symbol")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Recording", "libgobject-2.0.so.0", "g_value_get_uint")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Recording", "libcuda.so.1", "cuMemcpy2D_v2")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Recording", "libcuda.so.1", "unknown_entry")]
    [InlineData("Denice.CrossPlatform.MacOS", "Denice.CrossPlatform.MacOS.Recording", "libcuda.so.1", "cuMemcpy2D_v2")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Recording", "libgstreamer-1.0.so.0", "unknown_entry")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Recording", "libgstreamer-1.0.so.0", "gst_plugin_get_filename")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Desktop", "libEGL.so.1", "eglInitialize")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Desktop", "libEGL.so.1", "unknown_entry")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Filesystem", "libEGL.so.1", "eglInitialize")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Filesystem", "av_libglesv2", "EGL_Initialize")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Recording", "libgstapp-1.0.so.0", "gst_app_src_push_buffer")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Recording", "libgstapp-1.0.so.0", "unknown_app_symbol")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Recording", "libgstapp-1.0.so.0", "gst_app_src_push_buffer")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Recording", "libgstreamer-1.0.so.0", "gst_buffer_new")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Recording", "libgobject-2.0.so.0", "g_value_set_int")]
    [InlineData("Denice.CrossPlatform.MacOS", "Denice.CrossPlatform.MacOS.Recording", "libgobject-2.0.so.0", "g_value_set_int")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Browser", "libc.so.6", "dl_iterate_phdr")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Browser", "libc.so.6", "mprotect")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Browser", "libc.so.6", "getpagesize")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Browser", "libc.so.6", "setenv")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Browser", "libc.so.6", "dlopen")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Browser", "libc.so.6", "gettimeofday")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Browser", "libpulse.so.0", "pa_threaded_mainloop_new")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Browser", "libpulse.so.0", "pa_stream_write")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Browser", "libasound.so.2", "snd_pcm_writei")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Browser", "libpulse.so.0", "pa_context_load_module")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Browser", "libpulse.so.0", "pa_stream_peek")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Browser", "libpulse.so.0", "pa_operation_unref")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Browser", "libpulse.so.0", "pa_gettimeofday")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Browser", "libasound.so.2", "snd_pcm_readi")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Browser", "libasound.so.2", "snd_pcm_hw_params_any")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Recording", "libgstreamer-1.0.so.0", "gst_buffer_new_allocate")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Recording", "libgstreamer-1.0.so.0", "gst_buffer_fill")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Recording", "libgstreamer-1.0.so.0", "gst_buffer_map")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Browser", "libc.so.6", "unlink")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Browser", "libpulse.so.0", "pa_stream_new")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Desktop", "libpulse.so.0", "pa_stream_new")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Browser", "libpulse.so.0", "pa_stream_connect_record")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Browser", "libpulse.so.0", "pa_context_set_default_sink")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Browser", "libasound.so.2", "snd_device_name_hint")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Browser", "libasound.so.2", "snd_pcm_hw_params")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Browser", "libpulse.so.0", "pa_stream_new")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Browser", "kernel32", "VirtualProtect")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Browser", "kernel32", "GetProcAddress")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Browser", "kernel32", "SetEvent")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Browser", "ole32", "CoCreateInstance")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Browser", "ole32", "CoTaskMemAlloc")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Desktop", "ole32", "CoCreateInstance")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Desktop", "kernel32", "GetProcAddress")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Browser", "kernel32", "DeleteFileW")]
    [InlineData("Denice.CrossPlatform.MacOS", "Denice.CrossPlatform.MacOS.Browser", "libc.so.6", "mprotect")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Browser", "kernel32", "GetModuleHandleW")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Browser", "ole32", "CoInitializeEx")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Browser", "ole32", "CoGetClassObject")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Browser", "ole32", "CoTaskMemFree")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Browser", "kernel32", "VirtualAlloc")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Browser", "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox", "AudioUnitRender")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Recording", "ole32", "CoTaskMemAlloc")]
    [InlineData("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Desktop", "kernel32", "VirtualProtect")]
    [InlineData("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Browser", "ole32", "CoCreateInstance")]
    [InlineData("Denice.CrossPlatform.MacOS", "Denice.CrossPlatform.MacOS.Browser", "kernel32", "VirtualProtect")]
    public async Task PerOsImports_OutsideTheirOwner_AreReportedAtDeclarationAndCall_InEveryBuild(string assembly, string area, string library, string entryPoint)
    {
        // The native owner table decides every native use in the per-OS libraries too, with no named per-OS allowance and
        // no proof-build exception, so an import declared and called outside its library's owner class is reported at both,
        // with or without the former proof symbol.
        string source = NativeCallIn(area, library, entryPoint);
        foreach (string[] symbols in new[] { System.Array.Empty<string>(), ["DENICE_AUDIO_REDIRECTION_PROOF"] })
        {
            var diagnostics = await AnalyzerRunner.RunWithSymbolsAsync<OsDivergentFilesystemOnlyInCrossPlatformAnalyzer>(source, assembly, symbols);
            Assert.Equal(2, diagnostics.Length);
            Assert.All(diagnostics, diagnostic => Assert.Equal("DN0101", diagnostic.Id));
        }
    }

    [Fact]
    public async Task DesktopCapability_DoesNotAcquireFilesystemOrLastErrorOwnership()
    {
        const string source = """
            using System.IO;
            using System.Runtime.InteropServices;
            namespace Denice.CrossPlatform.MacOS.Desktop
            {
                public sealed class Capability
                {
                    public void Run(string path)
                    {
                        File.SetUnixFileMode(path, UnixFileMode.UserRead);
                        _ = Marshal.GetLastPInvokeError();
                        _ = Marshal.ReadIntPtr(System.IntPtr.Zero);
                    }
                }
            }
            """;
        var diagnostics = await AnalyzerRunner.RunAsync<OsDivergentFilesystemOnlyInCrossPlatformAnalyzer>(source, "Denice.CrossPlatform.MacOS");
        Assert.Equal(3, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal("DN0101", diagnostic.Id));
    }

    private static string NativeCallIn(string area, string library, string entryPoint) => $$"""
        using System.Runtime.InteropServices;
        namespace {{area}}
        {
            public sealed class Capability
            {
                [DllImport("{{library}}", EntryPoint = "{{entryPoint}}")]
                private static extern void Native();
                public void Run() => Native();
            }
        }
        """;
}
