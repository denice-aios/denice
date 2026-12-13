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
/// in this assembly or any assembly it references.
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
        string source = ServiceRuleSources.Located + """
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
        string source = ServiceRuleSources.Registration("r.Shared<IFoo>(l => l.Get<IFoo>());") + HolderOf("private readonly IFoo? _foo;");

        Diagnostic diagnostic = Assert.Single(await RunAsync(source));

        Assert.StartsWith("'_foo' keeps a service (App.IFoo?)", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALocatedImplementation_IsAService()
    {
        string source = ServiceRuleSources.Registration("r.Each<IFoo>(_ => new Foo());") + HolderOf("private readonly Foo? _made;");

        Diagnostic diagnostic = Assert.Single(await RunAsync(source));

        Assert.StartsWith("'_made' keeps a service (App.Foo?)", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADeniceClassImplementingADeniceInterface_ThatIsNotLocated_IsNotAService()
    {
        string source = ServiceRuleSources.Registration(string.Empty)
            + HolderOf("private readonly IFoo _foo = new Foo(); private readonly Foo _concrete = new Foo();");

        Assert.Empty(await RunAsync(source));
    }

    [Fact]
    public async Task ATypeLocatedInAReferencedAssembly_IsAService()
    {
        Diagnostic diagnostic = Assert.Single(await RunWithReferenceAsync(HolderOf("private readonly IFoo? _foo;"), ServiceRuleSources.Located));

        Assert.StartsWith("'_foo' keeps a service (App.IFoo?)", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATypeFromAReferencedAssemblyThatDoesNotLocateIt_IsNotAService()
    {
        Assert.Empty(await RunWithReferenceAsync(HolderOf("private readonly IFoo? _foo;"), ServiceRuleSources.Registration(string.Empty)));
    }

    [Fact]
    public async Task ALocatedTypeOutsideADeniceAssembly_IsStillAService()
    {
        Assert.Single(await RunAsync(Holder("private readonly IFoo _foo = new Foo();"), "Other.Library"));
    }

    private static string Holder(string members) => ServiceRuleSources.Located + HolderOf(members);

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
        AnalyzerRunner.RunAsync<NoStoredServiceAnalyzer>(source, assembly);

    private static Task<ImmutableArray<Diagnostic>> RunWithReferenceAsync(string source, string referenceSource) =>
        AnalyzerRunner.RunWithReferenceAsync<NoStoredServiceAnalyzer>(source, ServiceRuleSources.DeniceAssembly, referenceSource, "Denice.Settings");
}
