// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Immutable;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// The consolidated construction rule (<see cref="GuardedConstructionAnalyzer"/>): DN0017 pins starting the service
/// lookup (<c>ServiceLookup.Start</c>, and <c>ServiceLookup.Run</c>, which starts it and ends it) to <c>Program</c> in Denice.Runtime, and DN0027 pins constructing the shared
/// overlay store to <c>FileSystemOverlay</c> in Denice.TestHelpers.
/// </summary>
public class GuardedConstructionAnalyzerTests
{
    // ---- DN0017 starting the lookup ----

    // The real lookup: ServiceRuleSources.Lookup compiled into the Denice.Composition assembly, so ServiceLookup
    // carries the namespace + name + assembly identity DN0017 pins on.
    private const string LookupSource = ServiceRuleSources.Lookup;

    // Production's composition point: Program in namespace Denice.Runtime starts the lookup with the top registration
    // method. Compiled into the real Denice.Runtime assembly it is the one legal caller.
    private const string StartFromProgramSource = """
        using Denice.Composition;

        namespace Denice.Runtime
        {
            internal static class Program
            {
                private static void Main() => _ = ServiceLookup.Start(r => { });
            }
        }
        """;

    // Production's composition point running the app: Program in Denice.Runtime is the one legal caller of Run too.
    private const string RunFromProgramSource = """
        using Denice.Composition;

        namespace Denice.Runtime
        {
            internal static class Program
            {
                private static int Main() => ServiceLookup.Run(r => { }, () => 0, null!);
            }
        }
        """;

    // Running the app deep in the graph starts production just as Start does, so it is reported the same.
    private const string RunFromDeepClassSource = """
        using Denice.Composition;

        namespace App
        {
            public class Deep
            {
                public int Begin() => ServiceLookup.Run(r => { }, () => 0, null!);
            }
        }
        """;

    // A class named Program in a DIFFERENT namespace: the composition point anchors on namespace + name, so this is
    // not it.
    private const string StartFromProgramInDifferentNamespaceSource = """
        using Denice.Composition;

        namespace Some.Other.Place
        {
            internal static class Program
            {
                private static void Main() => _ = ServiceLookup.Start(r => { });
            }
        }
        """;

    // Starting the lookup deep in the graph: everything below the composition point gets services with Get.
    private const string StartFromDeepClassSource = """
        using Denice.Composition;

        namespace App
        {
            public class Deep
            {
                public IServiceLookup Begin() => ServiceLookup.Start(r => { });
            }
        }
        """;

    // The method group captured instead of called: the capture reaches Start just the same, so it is reported too.
    private const string StartCapturedAsMethodGroupSource = """
        using System;
        using Denice.Composition;

        namespace App
        {
            public class Deep
            {
                public Func<Action<Registrar>, IServiceLookup> Capture() => ServiceLookup.Start;
            }
        }
        """;

    // The test helpers start production for a test process through the lookup's own test entry, never through
    // ServiceLookup.Start: a call to Start in a TestHelpers type is an ordinary caller and is reported.
    private const string StartFromTestHelpersSource = """
        using Denice.Composition;

        namespace Denice.TestHelpers
        {
            public static class TestLookup
            {
                public static IServiceLookup Begin() => ServiceLookup.Start(r => { });
            }
        }
        """;

    // Getting a service is not starting the lookup: ServiceLookup.Get anywhere is not DN0017's to judge.
    private const string GetFromDeepClassSource = """
        using Denice.Composition;

        namespace App
        {
            public class Deep
            {
                public Resolver Read() => ServiceLookup.Get<Resolver>();
            }
        }
        """;

    // A decoy ServiceLookup with the real namespace and name but declared in another assembly: it is not the lookup,
    // so its Start is left alone.
    private const string DecoyLookupStartSource = """
        namespace Denice.Composition
        {
            public static class ServiceLookup
            {
                public static object Start(System.Action<object> register) => null!;
            }
        }

        namespace App
        {
            public class Deep
            {
                public object Begin() => Denice.Composition.ServiceLookup.Start(r => { });
            }
        }
        """;

    // ---- DN0027 store construction ----

    // The shared overlay InMemoryFileSystemStore (internal to Denice.TestHelpers) constructed in TWO places: inside
    // FileSystemOverlay (the one legal site) and inside a sibling type (the off-site second construction DN0027
    // reports). Both live in the Denice.TestHelpers namespace, matching the namespace+name pin. Compiled into the
    // Denice.TestHelpers assembly, the gate DN0027 is scoped to.
    private const string StoreConstructedInsideAndOutsideOverlaySource = """
        namespace Denice.TestHelpers
        {
            internal sealed class InMemoryFileSystemStore { }

            public sealed class FileSystemOverlay
            {
                private static InMemoryFileSystemStore NewOverlay() => new InMemoryFileSystemStore();
            }

            public sealed class TestLayer
            {
                private static InMemoryFileSystemStore MakeOutside() => new InMemoryFileSystemStore();
            }
        }
        """;

    // The store constructed ONLY inside FileSystemOverlay — the one legal site — so nothing is reported.
    private const string StoreConstructedInsideOverlayOnlySource = """
        namespace Denice.TestHelpers
        {
            internal sealed class InMemoryFileSystemStore { }

            public sealed class FileSystemOverlay
            {
                private static InMemoryFileSystemStore NewOverlay() => new InMemoryFileSystemStore();
            }
        }
        """;

    // A type named FileSystemOverlay in ANOTHER namespace of the TestHelpers assembly: the site anchors on namespace
    // + name + assembly, so this is not it and its construction is reported.
    private const string StoreConstructedInOverlayOfAnotherNamespaceSource = """
        namespace Denice.TestHelpers
        {
            internal sealed class InMemoryFileSystemStore { }
        }

        namespace Denice.TestHelpers.Decoy
        {
            public sealed class FileSystemOverlay
            {
                private static Denice.TestHelpers.InMemoryFileSystemStore NewOverlay() => new Denice.TestHelpers.InMemoryFileSystemStore();
            }
        }
        """;

    [Fact]
    public async Task Start_InRuntimeProgram_IsNotReported()
    {
        Assert.Empty(await RunAgainstLookupAsync(StartFromProgramSource, SharedAnalyzerSources.RuntimeAssemblyName));
    }

    [Fact]
    public async Task Start_DeepInTheChain_IsReported_NamingTheCall()
    {
        Diagnostic diagnostic = Assert.Single(
            await RunAgainstLookupAsync(StartFromDeepClassSource, ServiceRuleSources.DeniceAssembly));

        diagnostic.AssertReported(GuardedConstructionAnalyzer.StartDiagnosticId);
        Assert.Equal("ServiceLookup.Start(r => { })", AnalyzerRunner.SpanText(StartFromDeepClassSource, diagnostic));
        Assert.Contains("ServiceLookup.Start", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_InRuntimeProgram_IsNotReported()
    {
        Assert.Empty(await RunAgainstLookupAsync(RunFromProgramSource, SharedAnalyzerSources.RuntimeAssemblyName));
    }

    [Fact]
    public async Task Run_DeepInTheChain_IsReported_NamingTheCall()
    {
        Diagnostic diagnostic = Assert.Single(
            await RunAgainstLookupAsync(RunFromDeepClassSource, ServiceRuleSources.DeniceAssembly));

        diagnostic.AssertReported(GuardedConstructionAnalyzer.StartDiagnosticId);
        Assert.Equal("ServiceLookup.Run(r => { }, () => 0, null!)", AnalyzerRunner.SpanText(RunFromDeepClassSource, diagnostic));
        Assert.Contains("ServiceLookup.Run", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Start_CapturedAsAMethodGroup_IsReported()
    {
        Diagnostic diagnostic = Assert.Single(
            await RunAgainstLookupAsync(StartCapturedAsMethodGroupSource, ServiceRuleSources.DeniceAssembly));

        diagnostic.AssertReported(GuardedConstructionAnalyzer.StartDiagnosticId);
        Assert.Equal("ServiceLookup.Start", AnalyzerRunner.SpanText(StartCapturedAsMethodGroupSource, diagnostic));
    }

    [Fact]
    public async Task Start_FromATestAssembly_IsReported()
    {
        Diagnostic diagnostic = Assert.Single(
            await RunAgainstLookupAsync(StartFromDeepClassSource, "Denice.Tests"));

        diagnostic.AssertReported(GuardedConstructionAnalyzer.StartDiagnosticId);
    }

    [Fact]
    public async Task Start_InTestHelpers_IsReported()
    {
        Diagnostic diagnostic = Assert.Single(
            await RunAgainstLookupAsync(StartFromTestHelpersSource, "Denice.TestHelpers"));

        diagnostic.AssertReported(GuardedConstructionAnalyzer.StartDiagnosticId);
    }

    [Fact]
    public async Task Start_InProgramNamedTypeInNonAllowedAssembly_IsReported()
    {
        // The Program type in the right namespace compiled into Engine is not the composition point.
        Diagnostic diagnostic = Assert.Single(
            await RunAgainstLookupAsync(StartFromProgramSource, ServiceRuleSources.DeniceAssembly));

        diagnostic.AssertReported(GuardedConstructionAnalyzer.StartDiagnosticId);
    }

    [Fact]
    public async Task Start_InProgramNamespaceButAnotherAssemblyName_IsReported()
    {
        // The composition point is anchored to the real compiled assembly name "Denice.Runtime"; a Program in the same
        // namespace compiled into any other assembly (here the old CLI name "denice") is not it, so it IS reported.
        Diagnostic diagnostic = Assert.Single(await RunAgainstLookupAsync(StartFromProgramSource, "denice"));

        diagnostic.AssertReported(GuardedConstructionAnalyzer.StartDiagnosticId);
    }

    [Fact]
    public async Task Start_InProgramNamedTypeInDifferentNamespaceOfRuntimeAssembly_IsReported()
    {
        // Nominal collision: a class named Program in a DIFFERENT namespace of the real assembly cannot self-grant —
        // the exemption anchors on namespace + name.
        Diagnostic diagnostic = Assert.Single(await RunAgainstLookupAsync(
            StartFromProgramInDifferentNamespaceSource, SharedAnalyzerSources.RuntimeAssemblyName));

        diagnostic.AssertReported(GuardedConstructionAnalyzer.StartDiagnosticId);
    }

    [Fact]
    public async Task Get_OutsideProgram_IsNotReported()
    {
        Assert.Empty(await RunAgainstLookupAsync(GetFromDeepClassSource, ServiceRuleSources.DeniceAssembly));
    }

    [Fact]
    public async Task Start_OnADecoyLookupInAnotherAssembly_IsNotReported()
    {
        Assert.Empty(await AnalyzerRunner.RunAsync<GuardedConstructionAnalyzer>(
            DecoyLookupStartSource, ServiceRuleSources.DeniceAssembly));
    }

    [Fact]
    public async Task StoreConstruction_OutsideOverlay_InTestHelpers_IsReported()
    {
        // DN0027: a second InMemoryFileSystemStore construction outside FileSystemOverlay, in the TestHelpers
        // compilation, is a build error; the construction inside the overlay is the one legal site and stays silent —
        // so exactly one diagnostic fires, the off-site one.
        Diagnostic diagnostic = Assert.Single(
            await AnalyzerRunner.RunAsync<GuardedConstructionAnalyzer>(
                StoreConstructedInsideAndOutsideOverlaySource, "Denice.TestHelpers"));

        diagnostic.AssertReported(GuardedConstructionAnalyzer.StoreDiagnosticId);
        Assert.True(
            diagnostic.Location.SourceSpan.Start
            > StoreConstructedInsideAndOutsideOverlaySource.IndexOf("MakeOutside", StringComparison.Ordinal));
        Assert.Contains(
            "InMemoryFileSystemStore",
            AnalyzerRunner.SpanText(StoreConstructedInsideAndOutsideOverlaySource, diagnostic),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task StoreConstruction_InsideOverlayOnly_IsNotReported()
    {
        // The one legal site: constructing the store inside FileSystemOverlay is never flagged.
        Assert.Empty(await AnalyzerRunner.RunAsync<GuardedConstructionAnalyzer>(
            StoreConstructedInsideOverlayOnlySource, "Denice.TestHelpers"));
    }

    [Fact]
    public async Task StoreConstruction_InOverlayOfAnotherNamespace_IsReported()
    {
        Diagnostic diagnostic = Assert.Single(await AnalyzerRunner.RunAsync<GuardedConstructionAnalyzer>(
            StoreConstructedInOverlayOfAnotherNamespaceSource, "Denice.TestHelpers"));

        diagnostic.AssertReported(GuardedConstructionAnalyzer.StoreDiagnosticId);
    }

    [Fact]
    public async Task StoreConstruction_OutsideOverlay_InNonTestHelpersAssembly_IsNotReported()
    {
        // DN0027 is gated to the Denice.TestHelpers compilation. The identical off-site construction compiled into a
        // DIFFERENT assembly is not reported — the store is internal to TestHelpers, so this within-TestHelpers rule
        // does not reach across assemblies.
        Assert.Empty(await AnalyzerRunner.RunAsync<GuardedConstructionAnalyzer>(
            StoreConstructedInsideAndOutsideOverlaySource, "Denice.Engine"));
    }

    private static Task<ImmutableArray<Diagnostic>> RunAgainstLookupAsync(string source, string assemblyName) =>
        AnalyzerRunner.RunWithReferenceAsync<GuardedConstructionAnalyzer>(
            source, assemblyName, LookupSource, ServiceRuleSources.LookupAssembly);
}
