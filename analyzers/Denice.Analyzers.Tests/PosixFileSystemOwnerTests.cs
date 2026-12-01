// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// The shared POSIX file system's owners under DN0101 (core-layering design, step 13), run with the production native
/// owner table. In the enforced <c>Denice.CrossPlatform.Posix</c> assembly the table's libc row lets only the class
/// implementing <c>IPlatformFileSystem</c> declare and call <c>rename</c>/<c>open</c>/<c>flock</c>. In the macOS library
/// the class implementing <c>IPosixVariant</c> is the file system's OS half and owns its own rows (libc <c>pathconf</c>, Security);
/// in any other assembly it may not.
/// </summary>
public class PosixFileSystemOwnerTests
{
    private const string PosixAssembly = "Denice.CrossPlatform.Posix";

    // The shared PosixFileSystem shape: its libc binding is a private member of the owner class itself.
    private const string PosixOwnerSource = """
        using System.Runtime.InteropServices;

        namespace Denice.Abstractions.Contracts
        {
            public interface IPlatformFileSystem { }
        }

        namespace Denice.CrossPlatform.Posix
        {
            public sealed class PosixFileSystem : Denice.Abstractions.Contracts.IPlatformFileSystem
            {
                [DllImport("libc", EntryPoint = "rename", SetLastError = true)]
                private static extern int Rename(string oldPath, string newPath);

                public int Run() => Rename("a", "b") == 0 ? 0 : Marshal.GetLastPInvokeError();
            }
        }
        """;

    // The same binding in a sibling class of the same assembly, which does not implement IPlatformFileSystem.
    private const string PosixSiblingSource = """
        using System.Runtime.InteropServices;

        namespace Denice.CrossPlatform.Posix
        {
            public sealed class PosixHelper
            {
                [DllImport("libc", EntryPoint = "rename", SetLastError = true)]
                private static extern int Rename(string oldPath, string newPath);

                public int Run() => Rename("a", "b");
            }
        }
        """;

    // A libc call outside the owned family: no row, so banned even in the owner class.
    private const string UnownedLibcSource = """
        using System.Runtime.InteropServices;

        namespace Denice.Abstractions.Contracts
        {
            public interface IPlatformFileSystem { }
        }

        namespace Denice.CrossPlatform.Posix
        {
            public sealed class PosixFileSystem : Denice.Abstractions.Contracts.IPlatformFileSystem
            {
                [DllImport("libc", EntryPoint = "unlink", SetLastError = true)]
                private static extern int Unlink(string path);

                public int Run() => Unlink("a");
            }
        }
        """;

    // The macOS variant shape: the pathconf case query and a Marshal read, inside the IPosixVariant implementer.
    private const string VariantSource = """
        using System.Runtime.InteropServices;

        namespace Denice.CrossPlatform.Posix
        {
            public interface IPosixVariant { }
        }

        namespace Variant
        {
            public sealed class MacPosixVariant : Denice.CrossPlatform.Posix.IPosixVariant
            {
                [DllImport("libc", EntryPoint = "pathconf", SetLastError = true)]
                private static extern long PathConf(string path, int name);

                public long Run() => PathConf("/", 11) + Marshal.GetLastPInvokeError();
            }
        }
        """;

    // The same calls in a class that does not implement IPosixVariant.
    private const string VariantSiblingSource = """
        using System.Runtime.InteropServices;

        namespace Variant
        {
            public sealed class Sibling
            {
                [DllImport("libc", EntryPoint = "pathconf", SetLastError = true)]
                private static extern long PathConf(string path, int name);

                public long Run() => PathConf("/", 11) + Marshal.GetLastPInvokeError();
            }
        }
        """;

    [Theory]
    [InlineData("rename")]
    [InlineData("open")]
    [InlineData("flock")]
    public void ProductionTable_OwnsTheLibcFileCallsByThePlatformFileSystemInThePosixAssembly(string symbol)
    {
        OwnerRow row = Assert.IsType<OwnerRow>(NativeOwners.Resolve("libc", symbol));

        Assert.Equal("Denice.Abstractions.Contracts", row.Namespace);
        Assert.Equal("IPlatformFileSystem", row.Name);
        Assert.False(row.LoadsPackagedLibrary);
    }

    [Fact]
    public void ProductionTable_OwnsPathconfByThePosixVariantInTheMacOsAssembly()
    {
        OwnerRow row = Assert.IsType<OwnerRow>(NativeOwners.Resolve("libc", "pathconf"));

        Assert.Equal("Denice.CrossPlatform.Posix", row.Namespace);
        Assert.Equal("IPosixVariant", row.Name);
        Assert.True(row.Gate(CSharpCompilation.Create("Denice.CrossPlatform.MacOS")));
        Assert.False(row.Gate(CSharpCompilation.Create(PosixAssembly)));
    }

    [Theory]
    [InlineData("unlink")]
    [InlineData("")]
    public void ProductionTable_OwnsNoOtherLibcSymbol(string symbol) =>
        Assert.Null(NativeOwners.Resolve("libc", symbol));

    [Fact]
    public async Task OwnedLibcCall_InThePlatformFileSystemInThePosixAssembly_IsNotReported() =>
        Assert.Empty(await RunAsync(PosixOwnerSource, PosixAssembly));

    [Fact]
    public async Task OwnedLibcCall_InASiblingClass_IsReported() =>
        AssertReported(await RunAsync(PosixSiblingSource, PosixAssembly));

    [Fact]
    public async Task UnownedLibcCall_InThePlatformFileSystem_IsReported() =>
        AssertReported(await RunAsync(UnownedLibcSource, PosixAssembly));

    [Fact]
    public async Task OwnedLibcCall_InThePlatformFileSystemInAnotherEnforcedAssembly_IsReported() =>
        AssertReported(await RunAsync(PosixOwnerSource, "Denice.Engine"));

    [Fact]
    public async Task NativeCall_InThePosixVariantInMacOs_IsNotReported() =>
        Assert.Empty(await RunAsync(VariantSource, "Denice.CrossPlatform.MacOS"));

    [Theory]
    [InlineData("Denice.CrossPlatform.Windows")]
    [InlineData(PosixAssembly)]
    [InlineData("Denice.CrossPlatform")]
    [InlineData("Denice.Engine")]
    public async Task NativeCall_InThePosixVariantElsewhere_IsReported(string assemblyName) =>
        AssertReported(await RunAsync(VariantSource, assemblyName));

    [Fact]
    public async Task NativeCall_InANonVariantSiblingInMacOs_IsReported() =>
        AssertReported(await RunAsync(VariantSiblingSource, "Denice.CrossPlatform.MacOS"));

    private static Task<ImmutableArray<Diagnostic>> RunAsync(string source, string assemblyName) =>
        AnalyzerRunner.RunAsync<OsDivergentFilesystemOnlyInCrossPlatformAnalyzer>(source, assemblyName);

    private static void AssertReported(ImmutableArray<Diagnostic> diagnostics)
    {
        Assert.NotEmpty(diagnostics);
        Assert.All(diagnostics, diagnostic => Assert.Equal(OsDivergentFilesystemOnlyInCrossPlatformAnalyzer.DiagnosticId, diagnostic.Id));
    }
}
