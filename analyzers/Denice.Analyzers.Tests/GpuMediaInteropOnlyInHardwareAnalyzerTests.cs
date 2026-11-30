// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0104: an operating system's GPU, graphics and video-encode native code — P/Invoke declarations and calls naming its
/// GPU/media libraries, its managed GPU types (SkiaSharp GR*), and its export resolvers — lives only in that OS's
/// <c>Denice.CrossPlatform.&lt;OS&gt;.Hardware</c> assembly. macOS and Windows are enforced; the Linux profile is described
/// but not enforced, so its build stays untouched.
/// </summary>
public class GpuMediaInteropOnlyInHardwareAnalyzerTests
{
    private const string MacOs = "Denice.CrossPlatform.MacOS";
    private const string MacOsHardware = "Denice.CrossPlatform.MacOS.Hardware";
    private const string Windows = "Denice.CrossPlatform.Windows";
    private const string WindowsHardware = "Denice.CrossPlatform.Windows.Hardware";

    // A stand-in for the Vortice Direct3D 11, DXGI and Media Foundation bindings and the Skia GPU context: the rule matches
    // the namespaces and the GR prefix, never the packages.
    private const string VorticeStubs = """
        namespace Vortice.Direct3D11
        {
            public class ID3D11Device
            {
                public void Flush() { }
            }
        }

        namespace Vortice.DXGI
        {
            public enum Format
            {
                Unknown,
                NV12,
            }
        }

        namespace Vortice.MediaFoundation
        {
            public class IMFSinkWriter
            {
                public void BeginWriting() { }
            }

            public static class MediaFactory
            {
                public static IMFSinkWriter Create() => new IMFSinkWriter();
            }
        }

        namespace SkiaSharp
        {
            public class GRContext
            {
                public void Flush() { }
            }
        }
        """;

    private const string VorticeUse = """
        public static class Compositor
        {
            public static void Draw(Vortice.Direct3D11.ID3D11Device device) => device.Flush();

            public static object Pick() => Vortice.DXGI.Format.NV12;

            public static void Write() => Vortice.MediaFoundation.MediaFactory.Create().BeginWriting();

            public static void Compose(SkiaSharp.GRContext context) => context.Flush();
        }
        """;

    // A stand-in for the SkiaSharp GPU and CPU API: the rule matches the namespace and the GR prefix, never the package.
    private const string SkiaStubs = """
        namespace SkiaSharp
        {
            public class GRContext
            {
                public static GRContext CreateMetal() => new GRContext();
                public void Flush() { }
            }

            public class GRMtlTextureInfo { }

            public class SKSurface
            {
                public static SKSurface Create() => new SKSurface();
                public void Flush() { }
            }

            public static class Gpu
            {
                public static GRContext Make() => new GRContext();
            }
        }
        """;

    [Theory]
    [InlineData("/System/Library/Frameworks/Metal.framework/Metal")]
    [InlineData("/System/Library/Frameworks/QuartzCore.framework/QuartzCore")]
    [InlineData("/System/Library/Frameworks/IOSurface.framework/IOSurface")]
    [InlineData("/System/Library/Frameworks/CoreVideo.framework/CoreVideo")]
    [InlineData("/System/Library/Frameworks/AVFoundation.framework/AVFoundation")]
    public async Task AMacGpuOrMediaImport_OutsideTheHardwareAssembly_IsReported(string library)
    {
        Diagnostic diagnostic = Assert.Single(await AnalyzerRunner.RunAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(DllImport(library), MacOs));

        Assert.Equal("DN0104", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Contains(MacOsHardware, diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), System.StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Denice.Engine")]
    [InlineData("Denice.CrossPlatform.Tests")]
    [InlineData("Denice.CrossPlatform")]
    public async Task AMacGpuImport_InAnyOtherAssembly_IsReported(string assembly) =>
        Assert.Equal("DN0104", Assert.Single(await AnalyzerRunner.RunAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(DllImport("/System/Library/Frameworks/Metal.framework/Metal"), assembly)).Id);

    [Fact]
    public async Task ALibraryImportNamingTheLibraryThroughAConstant_IsReported()
    {
        const string source = """
            using System.Runtime.InteropServices;

            internal static partial class Native
            {
                private const string CoreVideo = "/System/Library/Frameworks/CoreVideo.framework/CoreVideo";

                [LibraryImport(CoreVideo)]
                internal static partial nint CVPixelBufferGetIOSurface(nint buffer);

                internal static partial nint CVPixelBufferGetIOSurface(nint buffer) => 0;
            }
            """;

        Assert.Equal("DN0104", Assert.Single(await AnalyzerRunner.RunAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(source, MacOs)).Id);
    }

    [Fact]
    public async Task ACallFromThePerOsAssemblyIntoAHardwareImport_IsReported()
    {
        const string hardware = """
            using System.Runtime.InteropServices;

            public static class MetalNative
            {
                [DllImport("/System/Library/Frameworks/Metal.framework/Metal")]
                public static extern nint MTLCreateSystemDefaultDevice();
            }
            """;
        const string source = """
            public static class Window
            {
                public static nint Open() => MetalNative.MTLCreateSystemDefaultDevice();
            }
            """;

        Diagnostic diagnostic = Assert.Single(await AnalyzerRunner.RunWithReferenceAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(source, MacOs, hardware, MacOsHardware));

        Assert.Contains("MetalNative.MTLCreateSystemDefaultDevice", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), System.StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/System/Library/Frameworks/AVFoundation.framework/AVFoundation")]
    [InlineData("/System/Library/Frameworks/QuartzCore.framework/QuartzCore")]
    [InlineData("/System/Library/Frameworks/CoreVideo.framework/CoreVideo")]
    public async Task ARuntimeLoadOfAMacGpuOrMediaLibrary_OutsideTheHardwareAssembly_IsReported(string library)
    {
        string source = $$"""
            using System.Runtime.InteropServices;

            internal static class Loader
            {
                internal static nint Load() => NativeLibrary.Load("{{library}}");

                internal static bool TryLoad() => NativeLibrary.TryLoad("{{library}}", out _);
            }
            """;

        ImmutableArray<Diagnostic> diagnostics = await AnalyzerRunner.RunAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(source, MacOs);

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal("DN0104", diagnostic.Id));
    }

    [Fact]
    public async Task AnExportLookedUpOnAHandleFromAGpuMediaLoad_IsReported()
    {
        const string source = """
            using System.Runtime.InteropServices;

            internal static class Constants
            {
                private const string AvFoundation = "/System/Library/Frameworks/AVFoundation.framework/AVFoundation";
                private static readonly nint Framework = NativeLibrary.Load(AvFoundation);

                internal static nint FromField() => NativeLibrary.GetExport(Framework, "AVMediaTypeAudio");

                internal static bool FromLocal()
                {
                    nint framework = NativeLibrary.Load(AvFoundation);
                    return NativeLibrary.TryGetExport(framework, "AVFormatIDKey", out _);
                }
            }
            """;

        ImmutableArray<Diagnostic> diagnostics = await AnalyzerRunner.RunAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(source, MacOs);

        // Two loads and the two lookups on their handles.
        Assert.Equal(4, diagnostics.Length);
        Assert.Equal(2, diagnostics.Count(diagnostic => diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("Export", System.StringComparison.Ordinal)));
    }

    [Fact]
    public async Task RuntimeLoadsOfOtherLibrariesAndUnknownPaths_AreNotReported()
    {
        const string source = """
            using System.Runtime.InteropServices;

            internal static class Loader
            {
                internal static nint Speech() => NativeLibrary.Load("/System/Library/Frameworks/AVFAudio.framework/AVFAudio");

                internal static nint Runtime() => NativeLibrary.GetExport(NativeLibrary.Load("/usr/lib/libobjc.A.dylib"), "objc_msgSend");

                internal static nint Any(string path) => NativeLibrary.Load(path);
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(source, MacOs));
    }

    [Fact]
    public async Task ARuntimeLoadInTheMacOsHardwareAssembly_IsNotReported()
    {
        const string source = """
            using System.Runtime.InteropServices;

            internal static class Loader
            {
                private static readonly nint Framework = NativeLibrary.Load("/System/Library/Frameworks/AVFoundation.framework/AVFoundation");

                internal static nint Key() => NativeLibrary.GetExport(Framework, "AVVideoCodecKey");
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(source, MacOsHardware));
    }

    [Fact]
    public async Task SkiaGpuTypes_InTheMacOsAssembly_AreReportedAtEachWrittenTypeAndInstanceUse()
    {
        const string source = """
            using SkiaSharp;

            public static class Compositor
            {
                public static void Draw(GRContext context) => context.Flush();

                public static void Implicit()
                {
                    var context = Gpu.Make();
                    context.Flush();
                }
            }
            """;

        ImmutableArray<Diagnostic> diagnostics = await AnalyzerRunner.RunWithReferenceAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(source, MacOs, SkiaStubs, "SkiaSharp");

        // The parameter's written GRContext and its Flush; the implicitly typed local (var binds to GRContext) and the Flush
        // on it, though the source never spells the type.
        Assert.Equal(4, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal("DN0104", diagnostic.Id));
    }

    [Fact]
    public async Task AStaticGpuFactory_IsReportedOnceAtItsWrittenTypeName()
    {
        const string source = """
            using SkiaSharp;

            public static class Compositor
            {
                public static object Create() => GRContext.CreateMetal();
            }
            """;

        Diagnostic diagnostic = Assert.Single(await AnalyzerRunner.RunWithReferenceAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(source, MacOs, SkiaStubs, "SkiaSharp"));

        Assert.Contains("SkiaSharp.GRContext", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), System.StringComparison.Ordinal);
    }

    [Fact]
    public async Task SkiaGpuTypes_InAnAssemblyBuiltForMacOs_AreReported()
    {
        // The reference is the macOS per-OS assembly (carrying the stand-in Skia types), so the engine is in the macOS build.
        const string source = """
            public static class Engine
            {
                public static SkiaSharp.GRMtlTextureInfo Texture() => null!;
            }
            """;

        Assert.Equal("DN0104", Assert.Single(await AnalyzerRunner.RunWithReferenceAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(source, "Denice.Engine", SkiaStubs, MacOs)).Id);
    }

    [Fact]
    public async Task GpuCodeInTheMacOsHardwareAssembly_IsNotReported()
    {
        const string source = """
            using System.Runtime.InteropServices;
            using SkiaSharp;

            public static class MetalWindow
            {
                [DllImport("/System/Library/Frameworks/Metal.framework/Metal")]
                private static extern nint MTLCreateSystemDefaultDevice();

                public static nint Device() => MTLCreateSystemDefaultDevice();

                public static void Draw(GRContext context) => context.Flush();
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunWithReferenceAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(source, MacOsHardware, SkiaStubs, "SkiaSharp"));
    }

    [Theory]
    [InlineData("/usr/lib/libobjc.A.dylib")]
    [InlineData("/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox")]
    [InlineData("/System/Library/Frameworks/CoreMedia.framework/CoreMedia")]
    [InlineData("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    [InlineData("/System/Library/Frameworks/AppKit.framework/AppKit")]
    public async Task TheRuntimeAudioAndApplicationLibraries_StayInTheMacOsAssembly(string library) =>
        Assert.Empty(await AnalyzerRunner.RunAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(DllImport(library), MacOs));

    [Fact]
    public async Task SkiaCpuTypes_AreNotReported()
    {
        const string source = """
            using SkiaSharp;

            public static class Compositor
            {
                public static void Draw() => SKSurface.Create().Flush();
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunWithReferenceAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(source, MacOs, SkiaStubs, "SkiaSharp"));
    }

    [Theory]
    [InlineData("Denice.CrossPlatform.Linux")]
    [InlineData("Denice.Engine")]
    public async Task SkiaGpuTypes_OutsideTheMacOsAndWindowsBuilds_AreNotReportedUntilThatOsIsSwitchedOn(string assembly)
    {
        const string source = """
            using SkiaSharp;

            public static class Compositor
            {
                public static void Draw(GRContext context) => context.Flush();
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunWithReferenceAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(source, assembly, SkiaStubs, "SkiaSharp"));
    }

    [Theory]
    [InlineData("Denice.CrossPlatform.Linux", "libEGL.so.1")]
    [InlineData("Denice.CrossPlatform.Linux", "libcuda.so.1")]
    [InlineData("Denice.CrossPlatform.Linux", "libgstgl-1.0.so.0")]
    public async Task LinuxGpuImports_AreNotEnforcedYet(string assembly, string library) =>
        Assert.Empty(await AnalyzerRunner.RunAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(DllImport(library), assembly));

    [Fact]
    public void TheMacOsAndWindowsProfilesAreEnforced_AndEachOsNamesItsHardwareAssembly()
    {
        ImmutableArray<HardwareInteropProfile> profiles = HardwareInteropProfile.All;

        Assert.Equal(
            new[] { ("Denice.CrossPlatform.MacOS", MacOsHardware, true), (Windows, WindowsHardware, true), ("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Hardware", false) },
            profiles.Select(profile => (profile.OperatingSystemAssembly, profile.HardwareAssembly, profile.IsEnforced)));
    }

    [Fact]
    public void TheWindowsAndLinuxProfiles_DescribeTheirGpuSurfaceForWhenTheyAreSwitchedOn()
    {
        HardwareInteropProfile windows = HardwareInteropProfile.All[1];
        HardwareInteropProfile linux = HardwareInteropProfile.All[2];

        Assert.Contains("av_libglesv2", windows.Libraries);
        Assert.Contains(("Vortice.Direct3D11", string.Empty), windows.GpuTypes);
        Assert.Contains(("Vortice.MediaFoundation", string.Empty), windows.GpuTypes);
        Assert.Contains("libGLESv2.so.2", linux.Libraries);
        Assert.Contains("libgstcuda-1.0.so.0", linux.Libraries);
        Assert.Contains(("System.Runtime.InteropServices", "NativeLibrary", "GetExport"), linux.ExportResolvers);
    }

    [Theory]
    [InlineData(Windows)]
    [InlineData("Denice.Engine")]
    [InlineData("Denice.CrossPlatform.Tests")]
    [InlineData("Denice.CrossPlatform")]
    public async Task AnAngleImport_OutsideTheWindowsHardwareAssembly_IsReported(string assembly)
    {
        Diagnostic diagnostic = Assert.Single(await AnalyzerRunner.RunAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(DllImport("av_libglesv2"), assembly));

        Assert.Equal("DN0104", diagnostic.Id);
        Assert.Contains(WindowsHardware, diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), System.StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACallFromTheWindowsAssemblyIntoAnAngleImport_IsReported()
    {
        const string hardware = """
            using System.Runtime.InteropServices;

            public static class AngleNative
            {
                [DllImport("av_libglesv2", EntryPoint = "EGL_GetError")]
                public static extern int GetError();
            }
            """;
        const string source = """
            public static class Context
            {
                public static int Error() => AngleNative.GetError();
            }
            """;

        Diagnostic diagnostic = Assert.Single(await AnalyzerRunner.RunWithReferenceAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(source, Windows, hardware, WindowsHardware));

        Assert.Contains("AngleNative.GetError", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), System.StringComparison.Ordinal);
    }

    [Fact]
    public async Task VorticeAndSkiaGpuTypes_InTheWindowsAssembly_AreReportedAtEachWrittenTypeAndInstanceUse()
    {
        ImmutableArray<Diagnostic> diagnostics = await AnalyzerRunner.RunWithReferenceAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(VorticeUse, Windows, VorticeStubs, "Vortice");
        string[] messages = diagnostics.Select(diagnostic => diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture)).ToArray();

        Assert.All(diagnostics, diagnostic => Assert.Equal("DN0104", diagnostic.Id));
        Assert.All(messages, message => Assert.Contains(WindowsHardware, message, System.StringComparison.Ordinal));
        foreach (string type in new[] { "Vortice.Direct3D11.ID3D11Device", "Vortice.DXGI.Format", "Vortice.MediaFoundation.MediaFactory", "SkiaSharp.GRContext" })
        {
            Assert.Contains(messages, message => message.Contains(type, System.StringComparison.Ordinal));
        }

        // The parameter's written ID3D11Device and its Flush; Format; MediaFactory and BeginWriting on the sink writer it
        // returns, though the source never spells IMFSinkWriter; the written GRContext and its Flush.
        Assert.Equal(7, diagnostics.Length);
    }

    [Fact]
    public async Task VorticeTypes_InAnAssemblyBuiltForWindows_AreReported()
    {
        // The reference is the Windows per-OS assembly (carrying the stand-in Vortice types), so the engine is in the Windows build.
        const string source = """
            public static class Engine
            {
                public static Vortice.Direct3D11.ID3D11Device Device() => null!;
            }
            """;

        Assert.Equal("DN0104", Assert.Single(await AnalyzerRunner.RunWithReferenceAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(source, "Denice.Engine", VorticeStubs, Windows)).Id);
    }

    [Fact]
    public async Task GpuCodeInTheWindowsHardwareAssembly_IsNotReported()
    {
        const string source = """
            using System.Runtime.InteropServices;

            public static class Adapters
            {
                [DllImport("av_libglesv2", EntryPoint = "EGL_GetError")]
                private static extern int GetError();

                public static int Error() => GetError();

                public static void Draw(Vortice.Direct3D11.ID3D11Device device, SkiaSharp.GRContext context)
                {
                    device.Flush();
                    context.Flush();
                    Vortice.MediaFoundation.MediaFactory.Create().BeginWriting();
                }
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunWithReferenceAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(source, WindowsHardware, VorticeStubs, "Vortice"));
    }

    [Fact]
    public async Task VorticeTypes_OutsideTheWindowsBuild_AreNotReported()
    {
        // In the macOS build only the shared Skia GPU type is confined; the Vortice bindings are Windows' own.
        ImmutableArray<Diagnostic> diagnostics = await AnalyzerRunner.RunWithReferenceAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(VorticeUse, MacOs, VorticeStubs, "Vortice");

        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("Vortice", System.StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("user32.dll")]
    [InlineData("kernel32.dll")]
    [InlineData("ole32.dll")]
    [InlineData("wintrust.dll")]
    [InlineData("winmm.dll")]
    public async Task TheWindowingAudioAndSystemLibraries_StayInTheWindowsAssembly(string library) =>
        Assert.Empty(await AnalyzerRunner.RunAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(DllImport(library), Windows));

    private static string DllImport(string library) => $$"""
        using System.Runtime.InteropServices;

        internal static class Native
        {
            [DllImport("{{library}}")]
            internal static extern nint Call();
        }
        """;
}
