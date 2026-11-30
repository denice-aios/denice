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
/// The macOS rows of the production native owner table (step 4): the hardware adapters own their GPU, window and encode
/// libraries in <c>Denice.CrossPlatform.MacOS.Hardware</c>; the Objective-C runtime, Core Foundation and native-memory
/// owners live in <c>Denice.CrossPlatform.MacOS.Native</c>. Both assemblies are enforced, so only an owner class may call
/// its library, and the hardware assembly no longer inherits the per-OS <see cref="DesktopNativeInterop"/> lists. Run with
/// the production analyzers.
/// </summary>
public class MacNativeOwnerRowsTests
{
    private const string Hardware = "Denice.CrossPlatform.MacOS.Hardware";
    private const string Native = "Denice.CrossPlatform.MacOS.Native";
    private const string PerOs = "Denice.CrossPlatform.MacOS";
    private const string Desktop = Hardware + ".Desktop";
    private const string Recording = Hardware + ".Recording";

    // The production owner interfaces, declared the way the product declares them.
    private const string OwnerInterfaces = """
        namespace Denice.CrossPlatform.MacOS.Hardware.Desktop { public interface IMetalWindow { } }
        namespace Denice.CrossPlatform.MacOS.Hardware.Recording { public interface IVideoWriter { } public interface IPixelBuffer { } }
        namespace Denice.CrossPlatform.MacOS.Native { public interface IObjectiveCRuntime { } public interface ICoreFoundation { } public interface INativeMemory { } }
        """;

    [Theory]
    [InlineData(NativeOwners.LibObjC, "objc_msgSend", Native, "IObjectiveCRuntime")]
    [InlineData(NativeOwners.LibObjC, "objc_msgSend_stret", Native, "IObjectiveCRuntime")]
    [InlineData(NativeOwners.LibObjC, "", Native, "IObjectiveCRuntime")]
    [InlineData(NativeOwners.CoreFoundation, "CFRelease", Native, "ICoreFoundation")]
    [InlineData(NativeOwners.LibSystem, "memmove", Native, "INativeMemory")]
    [InlineData(NativeOwners.Metal, "MTLCreateSystemDefaultDevice", Desktop, "IMetalWindow")]
    [InlineData(NativeOwners.QuartzCore, "", Desktop, "IMetalWindow")]
    [InlineData(NativeOwners.IOSurface, "", Desktop, "IMetalWindow")]
    [InlineData(NativeOwners.AppKit, "NSWindow", Desktop, "IMetalWindow")]
    [InlineData(NativeOwners.AppKit, "NSView", Desktop, "IMetalWindow")]
    [InlineData(NativeOwners.CoreVideo, "CVPixelBufferPoolCreatePixelBufferWithAuxAttributes", Recording, "IVideoWriter")]
    [InlineData(NativeOwners.CoreVideo, "kCVPixelBufferPoolAllocationThresholdKey", Recording, "IVideoWriter")]
    [InlineData(NativeOwners.CoreVideo, "CVPixelBufferLockBaseAddress", Recording, "IPixelBuffer")]
    [InlineData(NativeOwners.CoreVideo, "CVPixelBufferGetIOSurface", Recording, "IPixelBuffer")]
    [InlineData(NativeOwners.AVFoundation, "AVAssetWriter", Recording, "IVideoWriter")]
    [InlineData(NativeOwners.AVFoundation, "AVMediaTypeVideo", Recording, "IVideoWriter")]
    public void EachMacRow_ResolvesToItsOwner(string library, string symbol, string ownerNamespace, string owner)
    {
        OwnerRow row = Assert.IsType<OwnerRow>(NativeOwners.Resolve(library, symbol));

        Assert.Equal(ownerNamespace, row.Namespace);
        Assert.Equal(owner, row.Name);
        Assert.True(row.Gate(CSharpCompilation.Create(string.Equals(ownerNamespace, Native, StringComparison.Ordinal) ? Native : Hardware)));
        Assert.False(row.Gate(CSharpCompilation.Create(PerOs)));
    }

    [Theory]
    [InlineData(NativeOwners.LibSystem, "unlink")]
    [InlineData(NativeOwners.AppKit, "NSApplication")]
    [InlineData(NativeOwners.AVFoundation, "AVSpeechSynthesizer")]
    [InlineData(NativeOwners.CoreVideo, "CVPixelBufferRelease")]
    public void AnUnlistedSymbolOfAnUmbrellaOrSharedLibrary_HasNoMacOwnerYet(string library, string symbol) =>
        Assert.Null(NativeOwners.Resolve(library, symbol));

    [Fact]
    public void EveryDn0104MacLibrary_IsOwnedOnlyByTheHardwareAssembly()
    {
        // DN0104's library list is a self-check against the table: every macOS GPU/media library has rows, and every row of
        // it is gated to the hardware assembly.
        HardwareInteropProfile mac = HardwareInteropProfile.All.Single(profile => string.Equals(profile.HardwareAssembly, Hardware, StringComparison.Ordinal));
        Compilation hardware = CSharpCompilation.Create(Hardware);

        Assert.All(mac.Libraries, library =>
        {
            ImmutableArray<NativeOwnerEntry> rows = NativeOwners.Table.Entries.Where(entry => string.Equals(entry.Library, library, StringComparison.Ordinal)).ToImmutableArray();
            Assert.NotEmpty(rows);
            Assert.All(rows, entry => Assert.True(entry.Owner.Gate(hardware)));
        });
    }

    [Theory]
    [InlineData(NativeOwners.Metal, "MTLCreateSystemDefaultDevice", Desktop, "IMetalWindow")]
    [InlineData(NativeOwners.CoreVideo, "CVPixelBufferGetIOSurface", Recording, "IPixelBuffer")]
    [InlineData(NativeOwners.CoreVideo, "CVPixelBufferPoolCreatePixelBufferWithAuxAttributes", Recording, "IVideoWriter")]
    public async Task TheOwnerClassInTheHardwareAssembly_MayCallItsLibrary(string library, string entryPoint, string area, string owner) =>
        Assert.Empty(await RunDn0101Async(Import(area, owner, library, entryPoint), Hardware));

    [Theory]
    [InlineData(NativeOwners.Metal, "MTLCreateSystemDefaultDevice", Desktop, "")]
    [InlineData(NativeOwners.CoreVideo, "CVPixelBufferGetIOSurface", Recording, "")]
    [InlineData(NativeOwners.CoreVideo, "CVPixelBufferGetIOSurface", Recording, "IVideoWriter")]
    [InlineData(NativeOwners.CoreVideo, "CVPixelBufferPoolCreatePixelBufferWithAuxAttributes", Recording, "IPixelBuffer")]
    [InlineData(NativeOwners.Metal, "MTLCreateSystemDefaultDevice", Recording, "IVideoWriter")]
    public async Task ANonOwnerClassInTheHardwareAssembly_CallingMetalOrCoreVideo_IsReported(string library, string entryPoint, string area, string owner) =>
        AssertDeclarationAndCallReported(await RunDn0101Async(Import(area, owner, library, entryPoint), Hardware));

    [Fact]
    public async Task TheObjectiveCRuntimeOwner_IsTheOnlyLibobjcCaller()
    {
        string native = Import(Native, "IObjectiveCRuntime", NativeOwners.LibObjC, "objc_msgSend");

        Assert.Empty(await RunDn0101Async(native, Native));

        // The GPU window owns Metal, not the runtime; and the runtime owner's class compiled into the hardware assembly is not
        // the owner either.
        AssertDeclarationAndCallReported(await RunDn0101Async(Import(Desktop, "IMetalWindow", NativeOwners.LibObjC, "objc_msgSend"), Hardware));
        AssertDeclarationAndCallReported(await RunDn0101Async(native, Hardware));
    }

    [Theory]
    [InlineData(NativeOwners.LibObjC, "objc_msgSend", PerOs + ".Desktop")]
    [InlineData(NativeOwners.LibSystem, "memmove", PerOs + ".Desktop")]
    [InlineData("/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox", "AudioOutputUnitStart", PerOs + ".Browser")]
    [InlineData("/System/Library/Frameworks/Foundation.framework/Foundation", "NSLog", PerOs + ".Desktop")]
    public async Task TheHardwareAssembly_NoLongerInheritsThePerOsLists(string library, string entryPoint, string perOsArea)
    {
        // Each of these is on Denice.CrossPlatform.MacOS's DesktopNativeInterop list (still legal in its Desktop/Browser
        // areas); the hardware assembly inherits none of it.
        Assert.Empty(await AnalyzerRunner.RunAsync<OsDivergentFilesystemOnlyInCrossPlatformAnalyzer>(Import(perOsArea, string.Empty, library, entryPoint), PerOs));

        AssertDeclarationAndCallReported(await RunDn0101Async(Import(Desktop, string.Empty, library, entryPoint), Hardware));
        Assert.False(CrossPlatformBoundary.IsOsLibrary(Hardware));
        Assert.False(CrossPlatformBoundary.IsOsLibrary(Native));
        Assert.True(CrossPlatformBoundary.IsOsLibrary(PerOs));
    }

    [Fact]
    public async Task UnsafeCode_IsReportedInTheHardwareAssemblyEvenInAnOwner_AndAllowedInANativeOwner()
    {
        string hardware = Unsafe(Desktop, "IMetalWindow");
        string native = Unsafe(Native, "INativeMemory");

        // The unsafe modifier and the pointer type, each reported: the hardware assembly is not a *.Native assembly.
        ImmutableArray<Diagnostic> reported = await AnalyzerRunner.RunAsync(new UnsafeOnlyInNativeOwnerAnalyzer(), hardware, Hardware, allowUnsafe: true);
        Assert.Equal(2, reported.Length);
        Assert.All(reported, diagnostic => Assert.Equal(UnsafeOnlyInNativeOwnerAnalyzer.DiagnosticId, diagnostic.Id));
        Assert.Empty(await AnalyzerRunner.RunAsync(new UnsafeOnlyInNativeOwnerAnalyzer(), native, Native, allowUnsafe: true));
    }

    private static string Import(string area, string owner, string library, string entryPoint)
    {
        string implements = string.IsNullOrEmpty(owner) ? string.Empty : " : " + OwnerNamespaceOf(owner) + "." + owner;
        return OwnerInterfaces + $$"""

            namespace {{area}}
            {
                using System.Runtime.InteropServices;

                public sealed class Subject{{implements}}
                {
                    [DllImport("{{library}}", EntryPoint = "{{entryPoint}}")]
                    private static extern void Native();
                    public void Run() => Native();
                }
            }
            """;
    }

    private static string Unsafe(string area, string owner) => OwnerInterfaces + $$"""

        namespace {{area}}
        {
            public sealed class Subject : {{OwnerNamespaceOf(owner)}}.{{owner}}
            {
                public unsafe int Read(int* value) => *value;
            }
        }
        """;

    private static string OwnerNamespaceOf(string owner) => owner switch
    {
        "IMetalWindow" => Desktop,
        "IVideoWriter" or "IPixelBuffer" => Recording,
        _ => Native,
    };

    private static Task<ImmutableArray<Diagnostic>> RunDn0101Async(string source, string assembly) =>
        AnalyzerRunner.RunAsync(new OsDivergentFilesystemOnlyInCrossPlatformAnalyzer(), source, assembly, allowUnsafe: true);

    private static void AssertDeclarationAndCallReported(ImmutableArray<Diagnostic> diagnostics)
    {
        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal(OsDivergentFilesystemOnlyInCrossPlatformAnalyzer.DiagnosticId, diagnostic.Id));
    }
}
