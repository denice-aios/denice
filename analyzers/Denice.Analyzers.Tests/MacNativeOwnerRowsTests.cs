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
/// The macOS rows of the production native owner table (steps 4 and 10): the hardware adapters own their GPU, window and
/// encode libraries in <c>Denice.CrossPlatform.MacOS.Hardware</c>; the Objective-C runtime, Core Foundation, Core Media,
/// native-memory, AudioToolbox, image-patcher, speech-hook and AppKit-application owners live in
/// <c>Denice.CrossPlatform.MacOS.Native</c>; the POSIX variant owns Security and libc <c>pathconf</c> in
/// <c>Denice.CrossPlatform.MacOS</c>. Every macOS assembly is enforced, so only an owner class may call its library. Run
/// with the production analyzers.
/// </summary>
public class MacNativeOwnerRowsTests
{
    private const string Hardware = "Denice.CrossPlatform.MacOS.Hardware";
    private const string HardwareNamespace = "Denice.CrossPlatform.MacOS.Native.Hardware";
    private const string Native = "Denice.CrossPlatform.MacOS.Native";
    private const string PerOs = "Denice.CrossPlatform.MacOS";
    private const string Desktop = HardwareNamespace + ".Desktop";
    private const string Recording = HardwareNamespace + ".Recording";

    // The production owner interfaces, declared the way the product declares them.
    private const string OwnerInterfaces = """
        namespace Denice.CrossPlatform.MacOS.Native.Hardware.Desktop { public interface IMetalWindow { } }
        namespace Denice.CrossPlatform.MacOS.Native.Hardware.Recording { public interface IVideoWriter { } public interface IPixelBuffer { } }
        namespace Denice.CrossPlatform.MacOS.Native { public interface IObjectiveCRuntime { } public interface ICoreFoundation { } public interface INativeMemory { } public interface ICoreMedia { } public interface IAudioToolbox { } }
        """;

    [Theory]
    [InlineData(NativeOwners.LibObjC, "objc_msgSend", Native, "IObjectiveCRuntime")]
    [InlineData(NativeOwners.LibObjC, "objc_msgSend_stret", Native, "IObjectiveCRuntime")]
    [InlineData(NativeOwners.LibObjC, "", Native, "IObjectiveCRuntime")]
    [InlineData(NativeOwners.CoreFoundation, "CFRelease", Native, "ICoreFoundation")]
    [InlineData(NativeOwners.LibSystem, "memmove", Native, "INativeMemory")]
    [InlineData(NativeOwners.CoreMedia, "CMClockGetHostTimeClock", Native, "ICoreMedia")]
    [InlineData(NativeOwners.CoreMedia, "CMSampleBufferCreateReady", Native, "ICoreMedia")]
    [InlineData(NativeOwners.LibObjC, "objc_msgSendSuper", Native, "IObjectiveCRuntime")]
    [InlineData(NativeOwners.Foundation, "NSLog", Native, "IObjectiveCRuntime")]
    [InlineData(NativeOwners.LibSystem, "free", Native, "IObjectiveCRuntime")]
    [InlineData(NativeOwners.LibSystem, "_NSConcreteGlobalBlock", Native, "IObjectiveCRuntime")]
    [InlineData(NativeOwners.LibSystem, "_dyld_image_count", Native, "IImagePatcher")]
    [InlineData(NativeOwners.LibSystem, "_dyld_get_image_vmaddr_slide", Native, "IImagePatcher")]
    [InlineData(NativeOwners.LibSystem, "vm_protect", Native, "IImagePatcher")]
    [InlineData(NativeOwners.LibSystem, "mach_task_self_", Native, "IImagePatcher")]
    [InlineData(NativeOwners.AudioToolbox, "AudioOutputUnitStart", Native, "IAudioToolbox")]
    [InlineData(NativeOwners.AudioToolbox, "AudioConverterFillComplexBuffer", Native, "IAudioToolbox")]
    [InlineData(NativeOwners.AVFAudio, "", Native, "ISpeechSynthesizerHook")]
    [InlineData(NativeOwners.AppKit, "NSApplication", Native, "IAppKitApplication")]
    [InlineData(NativeOwners.AppKit, "NSWorkspace", Native, "IAccessibilityDisplay")]
    [InlineData(NativeOwners.AppKit, "NSWorkspaceAccessibilityDisplayOptionsDidChangeNotification", Native, "IAccessibilityDisplay")]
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
    [InlineData(NativeOwners.AppKit, "NSMenu")]
    [InlineData(NativeOwners.AVFoundation, "AVSpeechSynthesizer")]
    [InlineData(NativeOwners.CoreVideo, "CVPixelBufferRelease")]
    [InlineData(NativeOwners.Foundation, "NSStringFromClass")]
    public void AnUnlistedSymbolOfAnUmbrellaOrSharedLibrary_HasNoMacOwnerYet(string library, string symbol) =>
        Assert.Null(NativeOwners.Resolve(library, symbol));

    [Theory]
    [InlineData(NativeOwners.Security, "SecStaticCodeCheckValidity")]
    [InlineData("libc", "pathconf")]
    public void TheCodeSignatureAndCaseQuery_AreOwnedByThePosixVariantInThePerOsAssembly(string library, string symbol)
    {
        OwnerRow row = Assert.IsType<OwnerRow>(NativeOwners.Resolve(library, symbol));

        Assert.Equal("Denice.CrossPlatform.Posix", row.Namespace);
        Assert.Equal("IPosixVariant", row.Name);
        Assert.True(row.Gate(CSharpCompilation.Create(PerOs)));
        Assert.False(row.Gate(CSharpCompilation.Create(Native)));
    }

    [Fact]
    public void TheMachineModelRead_IsOwnedByThePlatformSystemInThePerOsAssembly()
    {
        OwnerRow row = Assert.IsType<OwnerRow>(NativeOwners.Resolve(NativeOwners.PosixLibC, "sysctlbyname"));

        Assert.Equal("Denice.Abstractions.Contracts", row.Namespace);
        Assert.Equal("IPlatformSystem", row.Name);
        Assert.True(row.Gate(CSharpCompilation.Create(PerOs)));
        Assert.False(row.Gate(CSharpCompilation.Create(Native)));
    }

    [Fact]
    public void EveryDn0104MacLibrary_IsOwnedOnlyByTheHardwareAssembly() =>
        AssertEveryDn0104LibraryIsOwnedOnlyBy(Hardware);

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

    [Fact]
    public async Task AudioToolbox_IsCalledOnlyByItsNativeOwner()
    {
        // The per-OS library and the hardware assembly no longer have a list that allows AudioToolbox: only the
        // IAudioToolbox owner in the native assembly may call it.
        Assert.Empty(await RunDn0101Async(Import(Native, "IAudioToolbox", NativeOwners.AudioToolbox, "AudioOutputUnitStart"), Native));
        AssertDeclarationAndCallReported(await RunDn0101Async(Import(PerOs + ".Browser", string.Empty, NativeOwners.AudioToolbox, "AudioOutputUnitStart"), PerOs));
        AssertDeclarationAndCallReported(await RunDn0101Async(Import(Desktop, string.Empty, NativeOwners.AudioToolbox, "AudioOutputUnitStart"), Hardware));
        Assert.False(CrossPlatformBoundary.IsOsLibrary(Hardware));
        Assert.False(CrossPlatformBoundary.IsOsLibrary(Native));
        Assert.True(CrossPlatformBoundary.IsOsLibrary(PerOs));
    }

    [Theory]
    [InlineData(NativeOwners.LibObjC, "objc_msgSend", PerOs + ".Desktop")]
    [InlineData(NativeOwners.LibSystem, "memmove", PerOs + ".Desktop")]
    [InlineData(NativeOwners.CoreMedia, "CMClockGetTime", PerOs + ".Recording")]
    [InlineData(NativeOwners.CoreFoundation, "CFRelease", PerOs + ".Recording")]
    public async Task AnOwnedLibrary_InThePerOsAssembly_IsRefused(string library, string entryPoint, string perOsArea)
    {
        // The per-OS library is enforced: these go through their owners in Denice.CrossPlatform.MacOS.Native.
        AssertDeclarationAndCallReported(await RunDn0101Async(Import(perOsArea, string.Empty, library, entryPoint), PerOs));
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
}
