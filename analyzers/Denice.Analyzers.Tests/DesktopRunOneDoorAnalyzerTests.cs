// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

public class DesktopRunOneDoorAnalyzerTests
{
    private const string RuleId = DesktopRunOneDoorAnalyzer.DiagnosticId;

    private const string DesktopAssembly = "Denice.Desktop";

    private const string PerOsAssembly = "Denice.CrossPlatform.MacOS";

    // The shared desktop run with its one door (Create), another member that must not be reached, an unguarded core type,
    // and a same-named decoy in another namespace of the same assembly.
    private const string DesktopSource = """
        namespace Denice.Desktop
        {
            public sealed class DesktopRun
            {
                public static object Create(object host) => null!;

                public static object Restart() => null!;
            }

            public sealed class RecordingPipeline
            {
                public static object Create() => null!;
            }
        }

        namespace DecoyNamespace
        {
            public sealed class DesktopRun
            {
                public static object Create(object host) => null!;
            }
        }
        """;

    [Fact]
    public async Task TheDoor_FromPlatformServices_IsNotReported()
    {
        Assert.Empty(await RunAsync(PerOsAssembly, Composition("PlatformServices", "Denice.Desktop.DesktopRun.Create(null!)")));
    }

    [Fact]
    public async Task TheDoor_FromALambdaInPlatformServices_IsNotReported()
    {
        Assert.Empty(await RunAsync(PerOsAssembly, Composition("PlatformServices", "((System.Func<object>)(() => Denice.Desktop.DesktopRun.Create(null!)))()")));
    }

    [Theory]
    [InlineData("Denice.CrossPlatform.MacOS")]
    [InlineData("Denice.CrossPlatform.Linux")]
    [InlineData("Denice.CrossPlatform.Windows")]
    public async Task TheDoor_FromAnotherTypeOfAPerOsLibrary_IsReported(string assembly)
    {
        ImmutableArray<Diagnostic> diagnostics = await RunAsync(assembly, Composition("MacDesktopHost", "Denice.Desktop.DesktopRun.Create(null!)"));

        Diagnostic diagnostic = Assert.Single(diagnostics);
        diagnostic.AssertReported(RuleId);
        Assert.Contains("the call site is not the per-OS Denice.CrossPlatform.PlatformServices", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.DoesNotContain("is not the permitted door", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnotherRunMember_FromPlatformServices_IsReported()
    {
        ImmutableArray<Diagnostic> diagnostics = await RunAsync(PerOsAssembly, Composition("PlatformServices", "Denice.Desktop.DesktopRun.Restart()"));

        Diagnostic diagnostic = Assert.Single(diagnostics);
        diagnostic.AssertReported(RuleId);
        Assert.Contains("'DesktopRun.Restart' is not the permitted door", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUnguardedDesktopType_FromAnyType_IsNotReported()
    {
        Assert.Empty(await RunAsync(PerOsAssembly, Composition("MacDesktopHost", "Denice.Desktop.RecordingPipeline.Create()")));
    }

    [Fact]
    public async Task ADecoyRunInAnotherNamespace_IsNotReported()
    {
        Assert.Empty(await RunAsync(PerOsAssembly, Composition("MacDesktopHost", "DecoyNamespace.DesktopRun.Create(null!)")));
    }

    [Fact]
    public async Task TheDoor_FromATypeNamedPlatformServicesInAnotherNamespace_IsReported()
    {
        const string source = """
            namespace Elsewhere
            {
                public static class PlatformServices
                {
                    public static object Build() => Denice.Desktop.DesktopRun.Create(null!);
                }
            }
            """;

        Assert.Single(await RunAsync(PerOsAssembly, source)).AssertReported(RuleId);
    }

    [Theory]
    [InlineData("Denice.CrossPlatform.Tests")]
    [InlineData("Denice.CrossPlatform.MacOS.Hardware")]
    public async Task AnAssemblyThatIsNotAPerOsLibrary_IsNotGated(string assembly)
    {
        Assert.Empty(await RunAsync(assembly, Composition("DesktopFixture", "Denice.Desktop.DesktopRun.Restart()")));
    }

    // A per-OS library type in the shared Denice.CrossPlatform namespace whose one method makes the given call.
    private static string Composition(string typeName, string call) => $$"""
        namespace Denice.CrossPlatform
        {
            public static class {{typeName}}
            {
                public static object Build() => {{call}};
            }
        }
        """;

    private static Task<ImmutableArray<Diagnostic>> RunAsync(string assembly, string source) =>
        AnalyzerRunner.RunWithReferenceAsync<DesktopRunOneDoorAnalyzer>(source, assembly, DesktopSource, DesktopAssembly);
}
