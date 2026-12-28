// Copyright (c) Denice.ai. All rights reserved.

using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using static Denice.Analyzers.Tests.ProductionOwnerRows;

namespace Denice.Analyzers.Tests;

/// <summary>
/// The shared desktop core's row of the production native owner table: in <c>Denice.Desktop.Native</c> ICefRuntimeLoader
/// owns libcef, loads it by the path the CEF locator finds, and binds the CEF binding's imports to it. Every assembly is
/// enforced, so no other class there may load a library or set an import resolver, and the loader itself may not in
/// <c>Denice.Desktop</c>. Run with the production analyzers.
/// </summary>
public class DesktopNativeOwnerRowsTests
{
    private const string OwnerInterfaces = """
        namespace Denice.Desktop.Native { public interface ICefRuntimeLoader { } }
        """;

    [Fact]
    public void Libcef_IsOwnedByTheCefRuntimeLoaderInTheDesktopNativeAssembly()
    {
        OwnerRow row = Assert.IsType<OwnerRow>(NativeOwners.Resolve(NativeOwners.LibCef, string.Empty));

        Assert.Equal(CrossPlatformBoundary.DesktopNativeName, row.Namespace);
        Assert.Equal("ICefRuntimeLoader", row.Name);
        Assert.True(row.LoadsPackagedLibrary);
        Assert.True(row.Gate(CSharpCompilation.Create(CrossPlatformBoundary.DesktopNativeName)));
        Assert.False(row.Gate(CSharpCompilation.Create(CrossPlatformBoundary.DesktopName)));
        Assert.False(row.Gate(CSharpCompilation.Create(CrossPlatformBoundary.LinuxName)));
    }

    [Fact]
    public async Task OnlyTheLoader_MayLoadTheDeployedCefLibraryAndBindItsImports()
    {
        Assert.Empty(await RunDn0101Async(Loader(" : ICefRuntimeLoader"), CrossPlatformBoundary.DesktopNativeName));

        // Two uses outside the owner: the computed-path load and the import resolver.
        Assert.Equal(2, (await RunDn0101Async(Loader(string.Empty), CrossPlatformBoundary.DesktopNativeName)).Length);

        // The loader itself, compiled into the desktop core, is not the owner.
        Assert.Equal(2, (await RunDn0101Async(Loader(" : ICefRuntimeLoader"), CrossPlatformBoundary.DesktopName)).Length);
    }

    private static string Loader(string implements) => OwnerInterfaces + $$"""

        namespace Denice.Desktop.Native
        {
            using System.Runtime.InteropServices;

            public sealed class Subject{{implements}}
            {
                public void Load(string path)
                {
                    System.IntPtr handle = NativeLibrary.Load(path);
                    NativeLibrary.SetDllImportResolver(typeof(Subject).Assembly, (name, assembly, search) => handle);
                }
            }
        }
        """;
}
