// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0120: the service locator keeps Landorphan's <c>IocServiceLocator</c> shape. Every case runs on the REAL
/// <c>src/Denice.Composition</c> source files, compiled as the build compiles them (with the build's two
/// <c>InternalsVisibleTo</c> grants), so the real locator is proven to comply and each case changes exactly one thing
/// in it, or in a test assembly that references it, and proves that one change fails the build.
/// </summary>
public class LocatorSurfaceAnalyzerTests
{
    private const string CompositionAssembly = "Denice.Composition";

    private const string TestsAssembly = "Denice.Tests";

    private const string Grants = """
        [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Denice.Tests")]
        [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Denice.TestHelpers")]
        """;

    private const string GetForward = "where T : class => TheLocator.Resolve<T>();";

    private const string LookupClass = "internal sealed class Lookup : ILocator\n{";

    // A test file of Denice.Tests outside the locator's own tests, and one inside them.
    private const string OtherTestFile = "/repo/tests/Denice.Tests/Settings/ReachTests.cs";

    private const string LocatorTestFile = "/repo/tests/Denice.Tests/Composition/ReachTests.cs";

    // Makes a layer, calls the isolated-layer hook, and makes a resolution: the lookup's internals.
    private const string ReachIntoInternals = """
        using Denice.Composition;

        namespace Denice.Tests;

        internal static class Reach
        {
            internal static object Made() => new Layer();

            internal static object Hooked() => Layer.TestHookCreateIsolatedLayer();

            internal static object Resolved() => new Resolution(Layer.TestHookCreateIsolatedLayer());
        }
        """;

    private static readonly IReadOnlyDictionary<string, string> NoFiles = ImmutableDictionary<string, string>.Empty;

    [Fact]
    public async Task TheRealLocator_FollowsTheShape()
    {
        Assert.Empty(await RunOnCompositionAsync(Composition()));
    }

    [Fact]
    public async Task ANewPublicStaticMethodOnServiceLookup_FailsTheBuild()
    {
        // An "already resolved" shortcut beside Get: it is not on the surface, and no interface member is paired with it
        // to forward to.
        ImmutableArray<Diagnostic> diagnostics = await RunOnCompositionAsync(Composition().With(
            "ServiceLookup.cs",
            GetForward,
            GetForward + "\n\n    public static T Remembered<T>()\n        where T : class => TheLocator.Resolve<T>();"));

        diagnostics.AssertAllReported(LocatorSurfaceAnalyzer.DiagnosticId);
        Assert.All(diagnostics, diagnostic => Assert.Equal("Denice.Composition.ServiceLookup.Remembered<T>()", Subject(diagnostic)));
        Assert.Equal(
            [LocatorSurfaceAnalyzer.NotAForward, LocatorSurfaceAnalyzer.NotOnSurface],
            diagnostics.Select(Why).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("Resolver.cs", "public abstract class Resolver\n{", "public abstract class Resolver\n{\n    public int Count => 0;\n", "Denice.Composition.Resolver.Count")]
    [InlineData("Registrar.cs", "public abstract class Registrar\n{", "public abstract class Registrar\n{\n    public void Clear() { }\n", "Denice.Composition.Registrar.Clear()")]
    [InlineData("IServiceLookup.cs", "public interface IServiceLookup\n{", "public interface IServiceLookup\n{\n    int Count => 0;\n", "Denice.Composition.IServiceLookup.Count")]
    [InlineData("TypeName.cs", "internal static class TypeName", "public static class TypeName", "Denice.Composition.TypeName")]
    public async Task AnyOtherPublicTypeOrMember_FailsTheBuild(string file, string find, string replace, string reported)
    {
        Diagnostic diagnostic = Assert.Single(await RunOnCompositionAsync(Composition().With(file, find, replace)));

        AssertReported(diagnostic, reported, LocatorSurfaceAnalyzer.NotOnSurface);
    }

    [Fact]
    public async Task AStaticForwardThatSkipsTheInterface_FailsTheBuild()
    {
        // Get answered through the test-layer side, not IServiceLookup.Resolve: a second way to a service.
        Diagnostic diagnostic = Assert.Single(await RunOnCompositionAsync(Composition().With(
            "ServiceLookup.cs", GetForward, "where T : class => Process.Production<T>();")));

        AssertReported(diagnostic, "Denice.Composition.ServiceLookup.Get<T>()", LocatorSurfaceAnalyzer.NotAForward);
    }

    [Fact]
    public async Task ASecondFactory_FailsTheBuild()
    {
        // A second way to make the locator, even inside ServiceLookup and handed out only as its interfaces: both
        // creations are reported, so there is one locator, made once.
        ImmutableArray<Diagnostic> diagnostics = await RunOnCompositionAsync(Composition().With(
            "ServiceLookup.cs",
            "    internal static ITestLayers Process => TheLocator;",
            "    internal static ITestLayers Process => TheLocator;\n\n    internal static ILocator NewForTests() => new Lookup();"));

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal(LocatorSurfaceAnalyzer.SecondFactory, Why(diagnostic)));
    }

    [Fact]
    public async Task ATestOutsideTheLocatorsOwnTests_ThatReachesItsInternals_FailsTheBuild()
    {
        // Making a layer, calling the isolated-layer hook (twice), and making a resolution are the locator's own tests'
        // business.
        ImmutableArray<Diagnostic> diagnostics = await RunOnTestsAsync(ReachIntoInternals);

        diagnostics.AssertAllReported(LocatorSurfaceAnalyzer.DiagnosticId);
        Assert.Equal(
            [
                LocatorSurfaceAnalyzer.LayerMadeOutside,
                LocatorSurfaceAnalyzer.OnlyInLocatorTests,
                LocatorSurfaceAnalyzer.OnlyInLocatorTests,
                LocatorSurfaceAnalyzer.OnlyInLocatorTests,
            ],
            diagnostics.OrderBy(diagnostic => diagnostic.Location.SourceSpan.Start).Select(Why));
    }

    [Fact]
    public async Task TheLocatorsOwnTests_UseTheIsolatedLayerHook_ButStillMakeNoLayerThemselves()
    {
        // In Denice.Tests' Composition folder the hook and the lookup's internals are allowed, as Landorphan's container
        // tests use TestHookCreateIsolatedContainer; making a layer with new is still a second way to a container.
        Diagnostic diagnostic = Assert.Single(await RunOnTestsAsync(ReachIntoInternals, LocatorTestFile));

        AssertReported(diagnostic, "Layer", LocatorSurfaceAnalyzer.LayerMadeOutside);
    }

    [Fact]
    public async Task AnInstanceThatIsNotTheLookupInterface_FailsTheBuild()
    {
        Diagnostic diagnostic = Assert.Single(await RunOnCompositionAsync(Composition().With(
            "ServiceLookup.cs", "public static IServiceLookup Instance => TheLocator;", "public static object Instance => TheLocator;")));

        AssertReported(diagnostic, "Denice.Composition.ServiceLookup.Instance", LocatorSurfaceAnalyzer.InstanceNotTheInterface);
    }

    [Theory]
    [InlineData("    public int Count => 0;\n", "Denice.Composition.Lookup.Count")]
    [InlineData("    internal void Peek() { }\n", "Denice.Composition.Lookup.Peek()")]
    [InlineData("    internal int Peeked;\n", "Denice.Composition.Lookup.Peeked")]
    public async Task AMemberOfTheImplementationACallerCanUse_FailsTheBuild(string member, string reported)
    {
        Diagnostic diagnostic = Assert.Single(await RunOnCompositionAsync(Composition().With(
            "Lookup.cs", LookupClass, LookupClass + "\n" + member)));

        AssertReported(diagnostic, reported, LocatorSurfaceAnalyzer.ImplementationMemberExposed);
    }

    [Fact]
    public async Task AnImplementationThatIsNotSealed_FailsTheBuild()
    {
        Diagnostic diagnostic = Assert.Single(await RunOnCompositionAsync(Composition().With(
            "Lookup.cs", LookupClass, "internal class Lookup : ILocator\n{")));

        AssertReported(diagnostic, "Denice.Composition.Lookup", LocatorSurfaceAnalyzer.ImplementationExposed);
    }

    [Fact]
    public async Task AMemberThatHandsOutTheImplementation_FailsTheBuild()
    {
        // A field, a method's return, a parameter and a property: each carries the implementation type out.
        ImmutableArray<Diagnostic> diagnostics = await RunOnCompositionAsync(Composition().AddFile("""
            namespace Denice.Composition;

            internal static class BackDoor
            {
                internal static Lookup? Kept;

                internal static Lookup? Find() => null;

                internal static void Take(Lookup lookup) => Kept = lookup;

                internal static IReadOnlyList<Lookup> All => [];
            }
            """));

        Assert.Equal(4, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Contains(LocatorSurfaceAnalyzer.CarriesImplementation, diagnostic.Message(), StringComparison.Ordinal));
        Assert.Equal(
            ["Denice.Composition.BackDoor.All", "Denice.Composition.BackDoor.Find()", "Denice.Composition.BackDoor.Kept", "Denice.Composition.BackDoor.Take(Denice.Composition.Lookup)"],
            diagnostics.Select(Subject).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AGrantOfInternalsBeyondTheTests_FailsTheBuild()
    {
        Diagnostic diagnostic = Assert.Single(await RunOnCompositionAsync(Composition().AddFile(
            """[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Denice.Runtime")]""")));

        AssertReported(diagnostic, "Denice.Runtime", LocatorSurfaceAnalyzer.ForbiddenGrant);
    }

    [Fact]
    public async Task AGrantToTheTestsWithAPublicKey_IsTheSameGrant()
    {
        Assert.Empty(await RunOnCompositionAsync(Composition().With(
            "Grants.cs", "\"Denice.Tests\"", "\"Denice.Tests, PublicKey=0024000004800000\"")));
    }

    [Fact]
    public async Task ATestThatReachesTheLocatorPastItsInterfaces_FailsTheBuild()
    {
        // The tests hold every internal of the lookup, yet may reach the locator only through its interfaces: making
        // one, keeping one as its own type, and casting or type-testing an interface to another type all fail.
        const string source = """
            using Denice.Composition;

            namespace Denice.Tests;

            internal static class Reach
            {
                internal static object Made() => new Lookup();

                internal static object Cast() => (Lookup)ServiceLookup.Process;

                internal static bool Manager() => ServiceLookup.Instance is IServiceLookupManager;

                internal static object? Layers() => ServiceLookup.Instance as ITestLayers;

                internal static bool Pattern() => ServiceLookup.Instance is ITestLayers layers && layers.BeginReal() is not null;
            }
            """;

        ImmutableArray<Diagnostic> diagnostics = await RunOnTestsAsync(source);

        diagnostics.AssertAllReported(LocatorSurfaceAnalyzer.DiagnosticId);
        Assert.Equal(
            [
                LocatorSurfaceAnalyzer.MadeOutsideServiceLookup,
                LocatorSurfaceAnalyzer.ReachesPastInterface,
                LocatorSurfaceAnalyzer.ReachesPastInterface,
                LocatorSurfaceAnalyzer.ReachesPastInterface,
                LocatorSurfaceAnalyzer.ReachesPastInterface,
            ],
            diagnostics.OrderBy(diagnostic => diagnostic.Location.SourceSpan.Start).Select(Why));
    }

    [Fact]
    public async Task ATestThatUsesTheInterfacesAndTheTestLayers_IsFine()
    {
        const string source = """
            using Denice.Composition;

            namespace Denice.Tests;

            internal static class Uses
            {
                internal static string Get() => ServiceLookup.Get<string>() + ServiceLookup.Instance.Resolve<string>();

                internal static int All() => ServiceLookup.All<string>().Count + ServiceLookup.Instance.ResolveAll<string>().Count;

                internal static Layer Begin() => ServiceLookup.Process.Begin(fallsThrough: true);

                internal static void Production() => ServiceLookup.Process.End(ServiceLookup.Process.BeginReal());
            }
            """;

        Assert.Empty(await RunOnTestsAsync(source));
    }

    [Fact]
    public async Task TheSameShapeInAnotherAssembly_IsNotTheLocator()
    {
        // The rule keys on the lookup's own assembly: the same files compiled as another assembly, with a public extra,
        // are not Denice.Composition's surface.
        Assert.Empty(await AnalyzerRunner.RunOnProjectAsync<LocatorSurfaceAnalyzer>(
            Composition().AddFile("namespace Denice.Composition;\n\npublic sealed class Extra { }"), "Denice.Decoy", NoFiles, string.Empty));
    }

    private static Dictionary<string, string> Composition()
    {
        string folder = Path.Combine(RepositoryFiles.FindRepositoryRoot(), "src", CompositionAssembly);
        Dictionary<string, string> files = Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Where(path => !RepositoryFiles.IsUnderIntermediateOutput(path, folder))
            .ToDictionary(path => Path.GetFileName(path), path => File.ReadAllText(path).ReplaceLineEndings("\n"), StringComparer.Ordinal);
        files["Grants.cs"] = Grants;
        return files;
    }

    private static Task<ImmutableArray<Diagnostic>> RunOnCompositionAsync(Dictionary<string, string> files) =>
        AnalyzerRunner.RunOnProjectAsync<LocatorSurfaceAnalyzer>(files, CompositionAssembly, NoFiles, string.Empty);

    private static Task<ImmutableArray<Diagnostic>> RunOnTestsAsync(string source, string path = OtherTestFile) =>
        AnalyzerRunner.RunOnProjectAsync<LocatorSurfaceAnalyzer>(
            new Dictionary<string, string>(StringComparer.Ordinal) { [path] = source }, TestsAssembly, Composition(), CompositionAssembly);

    private static void AssertReported(Diagnostic diagnostic, string subject, string why)
    {
        diagnostic.AssertReported(LocatorSurfaceAnalyzer.DiagnosticId);
        Assert.Equal(subject, Subject(diagnostic));
        Assert.Equal(why, Why(diagnostic));
    }

    // The message is "'{subject}' {why}".
    private static string Subject(Diagnostic diagnostic)
    {
        string message = diagnostic.Message();
        return message[1..message.IndexOf("' ", StringComparison.Ordinal)];
    }

    private static string Why(Diagnostic diagnostic)
    {
        string message = diagnostic.Message();
        return message[(message.IndexOf("' ", StringComparison.Ordinal) + 2)..];
    }
}
