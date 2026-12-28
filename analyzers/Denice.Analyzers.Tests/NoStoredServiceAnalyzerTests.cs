// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Immutable;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0044, never store a service: an instance field, an auto-property or a captured primary-constructor parameter whose
/// type's tree holds a service is reported; the code calls ServiceLookup.Get where it uses the service. A service is a
/// located type: registered through Registrar.Shared or Registrar.Each, or made with new by such a registration's factory,
/// in any project of the solution, as the binary categories file lists them.
/// </summary>
public class NoStoredServiceAnalyzerTests
{
    [Theory]
    [InlineData("private readonly IFoo _foo = new Foo();", "_foo")]
    [InlineData("internal IFoo Service { get; } = new Foo();", "Service")]
    [InlineData("private Foo? _concrete;", "_concrete")]
    [InlineData("private readonly System.Collections.Generic.List<IFoo> _all = [];", "_all")]
    [InlineData("private readonly System.Func<IFoo>? _maker;", "_maker")]
    [InlineData("private readonly System.TimeProvider _clock = System.TimeProvider.System;", "_clock")]
    public async Task AnObjectKeepingAService_IsReported(string member, string name)
    {
        Diagnostic diagnostic = Assert.Single(await RunAsync(Holder(member)));

        diagnostic.AssertReported(NoStoredServiceAnalyzer.DiagnosticId);
        Assert.StartsWith($"'{name}' keeps a service", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACapturedPrimaryConstructorParameter_IsReported_ByItsName()
    {
        string source = ServiceRuleSources.Types + """
            namespace App
            {
                internal sealed class Holder(IFoo foo)
                {
                    internal void Use() => foo.Run();
                }
            }
            """;

        Diagnostic diagnostic = Assert.Single(await RunAsync(source));

        Assert.StartsWith("'foo' keeps a service (App.IFoo)", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("private readonly IFoo _got = Denice.Composition.ServiceLookup.Get<IFoo>();")]
    [InlineData("private readonly IFoo _got = Denice.Composition.ServiceLookup.Instance.Resolve<IFoo>();")]
    public async Task AServiceGotThroughTheLocator_AndKept_IsReported(string member)
    {
        // Through the static forward or through IServiceLookup itself, a service kept in a field is still kept.
        Diagnostic diagnostic = Assert.Single(await RunAsync(ServiceRuleSources.Lookup + Holder(member)));

        diagnostic.AssertReported(NoStoredServiceAnalyzer.DiagnosticId);
        Assert.StartsWith("'_got' keeps a service", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("private readonly Plain _plain = new Plain();")]
    [InlineData("private readonly IComThing? _com;")]
    [InlineData("private readonly string _name = \"n\";")]
    [InlineData("internal IFoo Computed => new Foo();")]
    [InlineData("private static readonly IFoo Shared = new Foo();")]
    public async Task AnObjectKeepingNoService_IsNotReported(string member)
    {
        Assert.Empty(await RunAsync(Holder(member)));
    }

    [Theory]
    [InlineData("Denice.CrossPlatform.Tests")]
    [InlineData("Denice.TestHelpers")]
    [InlineData("Denice.Composition")]
    public async Task TestAssembliesAndTheLookup_AreNotAnalysed(string assembly)
    {
        Assert.Empty(await RunAsync(Holder("private readonly IFoo _foo = new Foo();"), assembly));
    }

    [Fact]
    public async Task ALocatedInterface_IsAService()
    {
        ImmutableArray<AdditionalText> file = ServiceRuleSources.Locating("Denice.Engine", "App.IFoo", string.Empty);

        Diagnostic diagnostic = Assert.Single(await RunAsync(Holder("private readonly IFoo? _foo; private readonly Foo? _made;"), file));

        Assert.StartsWith("'_foo' keeps a service (App.IFoo?)", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALocatedImplementation_IsAService()
    {
        ImmutableArray<AdditionalText> file = ServiceRuleSources.Locating("Denice.Engine", string.Empty, "App.Foo");

        Diagnostic diagnostic = Assert.Single(await RunAsync(Holder("private readonly IFoo? _foo; private readonly Foo? _made;"), file));

        Assert.StartsWith("'_made' keeps a service (App.Foo?)", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADeniceClassImplementingADeniceInterface_ThatIsNotLocated_IsNotAService()
    {
        ImmutableArray<AdditionalText> file = ServiceRuleSources.Locating("Denice.Engine", "App.IOther", "App.Other");

        Assert.Empty(await RunAsync(Holder("private readonly IFoo _foo = new Foo(); private readonly Foo _concrete = new Foo();"), file));
    }

    [Fact]
    public async Task ATypeLocatedByABinaryThisAssemblyDoesNotReference_IsAService()
    {
        // Denice.Desktop is not referenced by the compilation under analysis (Denice.Engine): the whole solution counts.
        ImmutableArray<AdditionalText> file = ServiceRuleSources.Locating("Denice.Desktop", "App.IFoo", string.Empty);

        Assert.Single(await RunAsync(Holder("private readonly IFoo? _foo;"), file));
    }

    [Fact]
    public async Task ALocatedTypeDeclaredInAReferencedAssembly_IsAService()
    {
        Diagnostic diagnostic = Assert.Single(await AnalyzerRunner.RunWithReferenceAsync<NoStoredServiceAnalyzer>(
            HolderOf("private readonly IFoo? _foo;"), ServiceRuleSources.DeniceAssembly, ServiceRuleSources.Types, "Denice.Settings", ServiceRuleSources.FooAndClock));

        Assert.StartsWith("'_foo' keeps a service (App.IFoo?)", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACompilationGivenNoCategoriesFile_SeesNoService()
    {
        Assert.Empty(await RunAsync(Holder("private readonly IFoo _foo = new Foo();"), ImmutableArray<AdditionalText>.Empty));
    }

    [Fact]
    public async Task ALocatedTypeOutsideADeniceAssembly_IsStillAService()
    {
        Assert.Single(await RunAsync(Holder("private readonly IFoo _foo = new Foo();"), "Other.Library"));
    }

    private static string Holder(string members) => ServiceRuleSources.Types + HolderOf(members);

    private static string HolderOf(string members) => $$"""
        namespace App
        {
            internal sealed class Holder
            {
                {{members}}
            }
        }
        """;

    private static Task<ImmutableArray<Diagnostic>> RunAsync(string source, string assembly = ServiceRuleSources.DeniceAssembly) =>
        AnalyzerRunner.RunAsync<NoStoredServiceAnalyzer>(source, assembly, ServiceRuleSources.FooAndClock);

    private static Task<ImmutableArray<Diagnostic>> RunAsync(string source, ImmutableArray<AdditionalText> file) =>
        AnalyzerRunner.RunAsync<NoStoredServiceAnalyzer>(source, ServiceRuleSources.DeniceAssembly, file);
}
