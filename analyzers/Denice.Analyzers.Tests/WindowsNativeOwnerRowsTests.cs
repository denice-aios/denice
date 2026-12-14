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
/// The Windows rows of the production native owner table (step 4): ANGLE, Direct3D 11, DXGI and Media Foundation are owned
/// by the adapters in <c>Denice.CrossPlatform.Windows.Native</c>'s hardware area; user32, shcore, ole32, combase, winmm, mmdevapi and
/// kernel32's module, page-protection and ordinal lookups by the owners in <c>Denice.CrossPlatform.Windows.Native</c>
/// (step 10). Every Windows assembly is enforced, so only an owner class may call its library or use <c>Marshal</c>. Run
/// with the production analyzers.
/// </summary>
public class WindowsNativeOwnerRowsTests
{
    private const string HardwareNamespace = "Denice.CrossPlatform.Windows.Native.Hardware";
    private const string PerOs = "Denice.CrossPlatform.Windows";
    private const string WindowsNative = "Denice.CrossPlatform.Windows.Native";
    private const string Desktop = HardwareNamespace + ".Desktop";
    private const string Recording = HardwareNamespace + ".Recording";

    // The production owner interfaces, declared the way the product declares them.
    private const string OwnerInterfaces = """
        namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop
        {
            public interface IAngle { }
            public interface IGraphicsAdapters { }
            public interface IGpuDevice { }
            public interface IGpuTexture { }
            public interface IGpuFence { }
            public interface IGpuSharedFence { }
        }

        namespace Denice.CrossPlatform.Windows.Native.Hardware.Recording
        {
            public interface IVideoProcessor { }
            public interface ISinkWriter { }
            public interface IMediaReader { }
        }
        """;

    [Theory]
    [InlineData(NativeOwners.Angle, "EGL_Initialize", Desktop, "IAngle")]
    [InlineData(NativeOwners.Angle, "glFinish", Desktop, "IAngle")]
    [InlineData(NativeOwners.Angle, "", Desktop, "IAngle")]
    [InlineData(NativeOwners.Dxgi, "CreateDXGIFactory1", Desktop, "IGraphicsAdapters")]
    [InlineData(NativeOwners.D3D11, "D3D11CreateDevice", Desktop, "IGraphicsAdapters")]
    [InlineData(NativeOwners.D3D11, "ID3D11Device", Desktop, "IGpuDevice")]
    [InlineData(NativeOwners.D3D11, "ID3D11Texture2D", Desktop, "IGpuTexture")]
    [InlineData(NativeOwners.D3D11, "ID3D11Query", Desktop, "IGpuFence")]
    [InlineData(NativeOwners.D3D11, "ID3D11Fence", Desktop, "IGpuSharedFence")]
    [InlineData(NativeOwners.D3D11, "ID3D11VideoProcessor", Recording, "IVideoProcessor")]
    [InlineData(NativeOwners.MediaFoundationPlatform, "MFStartup", Recording, "ISinkWriter")]
    [InlineData(NativeOwners.MediaFoundationPlatform, "MFCreateMediaType", Recording, "ISinkWriter")]
    [InlineData(NativeOwners.MediaFoundationPlatform, "MFCreateDXGISurfaceBuffer", Recording, "ISinkWriter")]
    [InlineData(NativeOwners.MediaFoundationReadWrite, "MFCreateSinkWriterFromURL", Recording, "ISinkWriter")]
    [InlineData(NativeOwners.MediaFoundationReadWrite, "MFCreateSourceReaderFromURL", Recording, "IMediaReader")]
    public void EachWindowsRow_ResolvesToItsOwnerInTheHardwareArea(string library, string symbol, string ownerNamespace, string owner)
    {
        OwnerRow row = Assert.IsType<OwnerRow>(NativeOwners.Resolve(library, symbol));

        Assert.Equal(ownerNamespace, row.Namespace);
        Assert.Equal(owner, row.Name);
        Assert.True(row.Gate(CSharpCompilation.Create(WindowsNative)));
        Assert.False(row.Gate(CSharpCompilation.Create(PerOs)));
    }

    [Theory]
    [InlineData(NativeOwners.D3D11, "D3D11CreateDeviceAndSwapChain")]
    [InlineData(NativeOwners.Dxgi, "CreateDXGIFactory2")]
    [InlineData(NativeOwners.MediaFoundationPlatform, "MFCreateVideoSampleAllocatorEx")]
    [InlineData(NativeOwners.Kernel32, "VirtualAlloc")]
    [InlineData(NativeOwners.Advapi32, "RegSetValueExW")]
    public void AnUnlistedSymbol_HasNoWindowsOwner(string library, string symbol) =>
        Assert.Null(NativeOwners.Resolve(library, symbol));

    [Theory]
    [InlineData(NativeOwners.User32, "CreateWindowExW")]
    [InlineData(NativeOwners.User32, "SetWindowTextW")]
    [InlineData(NativeOwners.User32, "")]
    [InlineData(NativeOwners.Shcore, "SetProcessDpiAwareness")]
    public void User32AndShcore_AreOwnedByTheWin32WindowInTheNativeAssembly(string library, string symbol)
    {
        OwnerRow row = Assert.IsType<OwnerRow>(NativeOwners.Resolve(library, symbol));

        Assert.Equal(WindowsNative, row.Namespace);
        Assert.Equal("IWin32Window", row.Name);
        Assert.True(row.Gate(CSharpCompilation.Create(WindowsNative)));
        Assert.False(row.Gate(CSharpCompilation.Create(PerOs)));
    }

    [Theory]
    [InlineData(NativeOwners.Ole32, "CoInitializeEx", "IComRuntime")]
    [InlineData(NativeOwners.Ole32, "CoCreateInstance", "IComRuntime")]
    [InlineData(NativeOwners.Ole32, "CoTaskMemAlloc", "IComRuntime")]
    [InlineData(NativeOwners.Combase, "RoActivateInstance", "IComRuntime")]
    [InlineData(NativeOwners.Combase, "", "IComRuntime")]
    [InlineData(NativeOwners.Kernel32, "GetModuleHandleW", "IImagePatcher")]
    [InlineData(NativeOwners.Kernel32, "VirtualProtect", "IImagePatcher")]
    [InlineData(NativeOwners.Kernel32, "GetProcAddress", "IImagePatcher")]
    [InlineData(NativeOwners.MMDevApi, "", "IImagePatcher")]
    [InlineData(NativeOwners.WinMM, "waveOutOpen", "IWaveOutHooks")]
    [InlineData(NativeOwners.WinMM, "", "IWaveOutHooks")]
    public void TheComRuntimeTheModulePatcherAndTheWaveOutHooks_AreOwnedInTheNativeAssembly(string library, string symbol, string owner)
    {
        OwnerRow row = Assert.IsType<OwnerRow>(NativeOwners.Resolve(library, symbol));

        Assert.Equal(WindowsNative, row.Namespace);
        Assert.Equal(owner, row.Name);
        Assert.True(row.Gate(CSharpCompilation.Create(WindowsNative)));
        Assert.False(row.Gate(CSharpCompilation.Create(PerOs)));
    }

    [Theory]
    [InlineData(NativeOwners.Kernel32Dll, "CreateFileW")]
    [InlineData(NativeOwners.Kernel32Dll, "LockFileEx")]
    [InlineData(NativeOwners.WinTrust, "WinVerifyTrust")]
    [InlineData(NativeOwners.WinTrust, "")]
    public void TheFileCallsAndAuthenticode_AreOwnedByTheFilesystemOwnerInThePerOsAssembly(string library, string symbol)
    {
        OwnerRow row = Assert.IsType<OwnerRow>(NativeOwners.Resolve(library, symbol));

        Assert.Equal("Denice.Abstractions.Contracts", row.Namespace);
        Assert.Equal("IPlatformFileSystem", row.Name);
        Assert.True(row.Gate(CSharpCompilation.Create(PerOs)));
        Assert.False(row.Gate(CSharpCompilation.Create(WindowsNative)));
    }

    [Theory]
    [InlineData(NativeOwners.Ole32, "CoCreateInstance", ".Browser")]
    [InlineData(NativeOwners.Ole32, "CoInitializeEx", ".Recording")]
    [InlineData(NativeOwners.Kernel32, "GetModuleHandleW", ".Desktop")]
    [InlineData(NativeOwners.Kernel32, "VirtualProtect", ".Browser")]
    [InlineData(NativeOwners.Kernel32, "GetProcAddress", ".Browser")]
    [InlineData(NativeOwners.User32, "SetWindowTextW", ".Desktop")]
    public async Task AnOwnedImport_InThePerOsAssembly_IsRefused(string library, string entryPoint, string area) =>
        AssertDeclarationAndCallReported(await RunDn0101Async(Import(PerOs + area, string.Empty, library, entryPoint), PerOs));

    [Theory]
    [InlineData(NativeOwners.Kernel32Dll, "GetSystemFirmwareTable")]
    [InlineData(NativeOwners.Kernel32Dll, "IsWow64Process2")]
    [InlineData(NativeOwners.Kernel32Dll, "GetLogicalProcessorInformationEx")]
    [InlineData(NativeOwners.Advapi32, "RegGetValueW")]
    public void TheSystemInformationReads_AreOwnedByThePlatformSystemInThePerOsAssembly(string library, string symbol)
    {
        OwnerRow row = Assert.IsType<OwnerRow>(NativeOwners.Resolve(library, symbol));

        Assert.Equal("Denice.Abstractions.Contracts", row.Namespace);
        Assert.Equal("IPlatformSystem", row.Name);
        Assert.True(row.Gate(CSharpCompilation.Create(PerOs)));
        Assert.False(row.Gate(CSharpCompilation.Create(WindowsNative)));
    }

    [Fact]
    public void EveryWindowsSymbolHasExactlyOneOwner()
    {
        // A family's symbols never overlap another family of the same library: one key, one owner.
        string[] libraries = [NativeOwners.Angle, NativeOwners.D3D11, NativeOwners.Dxgi, NativeOwners.MediaFoundationPlatform, NativeOwners.MediaFoundationReadWrite];
        foreach (string library in libraries)
        {
            ImmutableArray<NativeOwnerEntry> rows = NativeOwners.Table.Entries.Where(entry => string.Equals(entry.Library, library, StringComparison.Ordinal)).ToImmutableArray();
            Assert.NotEmpty(rows);
            Assert.Equal(rows.Sum(entry => entry.Symbols.Count), rows.SelectMany(entry => entry.Symbols).Distinct(StringComparer.Ordinal).Count());
        }
    }

    [Fact]
    public void EveryDn0104WindowsLibrary_IsOwnedOnlyByTheNativeAssembly() =>
        AssertEveryDn0104LibraryIsOwnedOnlyBy(WindowsNative);

    [Theory]
    [InlineData("EGL_Initialize")]
    [InlineData("glFinish")]
    public async Task TheAngleOwnerClassInTheHardwareArea_MayCallAngle(string entryPoint) =>
        Assert.Empty(await RunDn0101Async(Import(Desktop, "IAngle", NativeOwners.Angle, entryPoint), WindowsNative));

    [Theory]
    [InlineData(Desktop, "")]
    [InlineData(Desktop, "IGpuDevice")]
    [InlineData(Recording, "ISinkWriter")]
    public async Task ANonOwnerClassInTheHardwareArea_CallingAngle_IsReported(string area, string owner) =>
        AssertDeclarationAndCallReported(await RunDn0101Async(Import(area, owner, NativeOwners.Angle, "EGL_Initialize"), WindowsNative));

    [Fact]
    public async Task AnAngleImport_InThePerOsAssembly_IsRefused() =>
        AssertDeclarationAndCallReported(await RunDn0101Async(Import(PerOs + ".Desktop", string.Empty, NativeOwners.Angle, "EGL_Initialize"), PerOs));

    [Theory]
    [InlineData(Recording, "ISinkWriter")]
    [InlineData(Recording, "IMediaReader")]
    [InlineData(Desktop, "IAngle")]
    public async Task AMarshalUse_InAnOwnerClass_IsAllowed(string area, string owner) =>
        Assert.Empty(await RunDn0101Async(MarshalUse(area, owner), WindowsNative));

    [Fact]
    public async Task AMarshalUse_OutsideEveryOwnerClass_IsReported() =>
        Assert.Equal(OsDivergentFilesystemOnlyInCrossPlatformAnalyzer.DiagnosticId, Assert.Single(await RunDn0101Async(MarshalUse(Recording, string.Empty), WindowsNative)).Id);

    [Theory]
    [InlineData(NativeOwners.Kernel32, "VirtualProtect", ".Recording")]
    [InlineData(NativeOwners.Kernel32, "VirtualProtect", ".Desktop")]
    public async Task TheHardwareArea_MayNotPatchImages(string library, string entryPoint, string area)
    {
        // Page protection is the module patcher's (IImagePatcher in Denice.CrossPlatform.Windows.Native), in neither the
        // per-OS library nor the hardware area.
        AssertDeclarationAndCallReported(await RunDn0101Async(Import(PerOs + ".Browser", string.Empty, library, entryPoint), PerOs));
        AssertDeclarationAndCallReported(await RunDn0101Async(Import(HardwareNamespace + area, string.Empty, library, entryPoint), WindowsNative));
        Assert.False(CrossPlatformBoundary.IsOsLibrary(WindowsNative));
        Assert.True(CrossPlatformBoundary.IsOsLibrary(PerOs));
    }

    [Fact]
    public async Task UnsafeCode_InTheHardwareArea_IsAllowedOnlyInAnOwner()
    {
        // The hardware owners are native owner classes compiled into the *.Native assembly, so DN0105 allows their unsafe
        // code; in a class that owns no library, the unsafe modifier and the pointer type are each reported.
        Assert.Empty(await AnalyzerRunner.RunAsync(new UnsafeOnlyInNativeOwnerAnalyzer(), Unsafe(Recording, "ISinkWriter"), WindowsNative, allowUnsafe: true));
        ImmutableArray<Diagnostic> reported = await AnalyzerRunner.RunAsync(new UnsafeOnlyInNativeOwnerAnalyzer(), Unsafe(Recording, string.Empty), WindowsNative, allowUnsafe: true);

        Assert.Equal(2, reported.Length);
        Assert.All(reported, diagnostic => Assert.Equal(UnsafeOnlyInNativeOwnerAnalyzer.DiagnosticId, diagnostic.Id));
    }

    private static string Implements(string owner) =>
        string.IsNullOrEmpty(owner) ? string.Empty : " : " + OwnerNamespaceOf(owner) + "." + owner;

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

    private static string MarshalUse(string area, string owner) => OwnerInterfaces + $$"""

        namespace {{area}}
        {
            public sealed class Subject{{Implements(owner)}}
            {
                public void Copy(short[] samples, System.IntPtr destination) => System.Runtime.InteropServices.Marshal.Copy(samples, 0, destination, samples.Length);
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

    private static string OwnerNamespaceOf(string owner) => owner switch
    {
        "IVideoProcessor" or "ISinkWriter" or "IMediaReader" => Recording,
        _ => Desktop,
    };
}
