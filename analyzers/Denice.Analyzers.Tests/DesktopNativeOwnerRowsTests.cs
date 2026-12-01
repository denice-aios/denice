// Copyright (c) Denice.ai. All rights reserved.

using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using static Denice.Analyzers.Tests.ProductionOwnerRows;

namespace Denice.Analyzers.Tests;

/// <summary>
/// The shared desktop core's row of the production native owner table (step 9): in <c>Denice.Desktop</c>
/// ICefRuntimeLoader owns libcef, loads it by the path the CEF locator finds, and binds the CEF binding's imports to it.
/// Denice.Desktop is enforced, so no other class there may load a library or set an import resolver. Run with the
/// production analyzers.
/// </summary>
public class DesktopNativeOwnerRowsTests
{
    private const string Browser = CrossPlatformBoundary.DesktopName + ".Browser";

    private const string OwnerInterfaces = """
        namespace Denice.Desktop.Browser { public interface ICefRuntimeLoader { } }
        """;

    [Fact]
    public void Libcef_IsOwnedByTheCefRuntimeLoaderInTheDesktopCore()
    {
        OwnerRow row = Assert.IsType<OwnerRow>(NativeOwners.Resolve(NativeOwners.LibCef, string.Empty));

        Assert.Equal(Browser, row.Namespace);
        Assert.Equal("ICefRuntimeLoader", row.Name);
        Assert.True(row.LoadsPackagedLibrary);
        Assert.True(row.Gate(CSharpCompilation.Create(CrossPlatformBoundary.DesktopName)));
        Assert.False(row.Gate(CSharpCompilation.Create(CrossPlatformBoundary.LinuxName)));
    }

    [Fact]
    public async Task OnlyTheLoader_MayLoadTheDeployedCefLibraryAndBindItsImports()
    {
        Assert.Empty(await RunDn0101Async(Loader(" : ICefRuntimeLoader"), CrossPlatformBoundary.DesktopName));

        // Two uses outside the owner: the computed-path load and the import resolver.
        Assert.Equal(2, (await RunDn0101Async(Loader(string.Empty), CrossPlatformBoundary.DesktopName)).Length);
    }

    private static string Loader(string implements) => OwnerInterfaces + $$"""

        namespace Denice.Desktop.Browser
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
