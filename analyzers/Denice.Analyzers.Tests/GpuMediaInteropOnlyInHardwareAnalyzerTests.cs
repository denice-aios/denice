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
/// <c>Denice.CrossPlatform.&lt;OS&gt;.Hardware</c> assembly. macOS is enforced; the Windows and Linux profiles are described
/// but not enforced, so their builds stay untouched.
/// </summary>
public class GpuMediaInteropOnlyInHardwareAnalyzerTests
{
    private const string MacOs = "Denice.CrossPlatform.MacOS";
    private const string MacOsHardware = "Denice.CrossPlatform.MacOS.Hardware";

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
    [InlineData("Denice.CrossPlatform.Windows")]
    [InlineData("Denice.CrossPlatform.Linux")]
    [InlineData("Denice.Engine")]
    public async Task SkiaGpuTypes_OutsideTheMacOsBuild_AreNotReportedUntilThatOsIsSwitchedOn(string assembly)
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
    [InlineData("Denice.CrossPlatform.Windows", "av_libglesv2")]
    [InlineData("Denice.CrossPlatform.Linux", "libEGL.so.1")]
    [InlineData("Denice.CrossPlatform.Linux", "libcuda.so.1")]
    [InlineData("Denice.CrossPlatform.Linux", "libgstgl-1.0.so.0")]
    public async Task WindowsAndLinuxGpuImports_AreNotEnforcedYet(string assembly, string library) =>
        Assert.Empty(await AnalyzerRunner.RunAsync<GpuMediaInteropOnlyInHardwareAnalyzer>(DllImport(library), assembly));

    [Fact]
    public void OnlyTheMacOsProfileIsEnforced_AndEachOsNamesItsHardwareAssembly()
    {
        ImmutableArray<HardwareInteropProfile> profiles = HardwareInteropProfile.All;

        Assert.Equal(
            new[] { ("Denice.CrossPlatform.MacOS", MacOsHardware, true), ("Denice.CrossPlatform.Windows", "Denice.CrossPlatform.Windows.Hardware", false), ("Denice.CrossPlatform.Linux", "Denice.CrossPlatform.Linux.Hardware", false) },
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

    private static string DllImport(string library) => $$"""
        using System.Runtime.InteropServices;

        internal static class Native
        {
            [DllImport("{{library}}")]
            internal static extern nint Call();
        }
        """;
}
