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
/// type's tree holds a service is reported; the code calls ServiceLookup.Get where it uses the service.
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
    [InlineData("Other.Library")]
    public async Task TestAssembliesTheLookupAndNonDeniceCode_AreNotAnalysed(string assembly)
    {
        Assert.Empty(await RunAsync(Holder("private readonly IFoo _foo = new Foo();"), assembly));
    }

    private static string Holder(string members) => ServiceRuleSources.Types + $$"""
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
}
