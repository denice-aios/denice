// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// What is located, as the located-types pass reads it from every project: each Registrar.Shared&lt;T&gt; and
/// Registrar.Each&lt;T&gt; call locates its T, and the class its factory makes with new is a located implementation, each
/// named by its CLR metadata name.
/// </summary>
public class LocatedRegistrationsTests
{
    [Fact]
    public async Task ASharedCallWithANewFactory_LocatesTheTypeAndTheClassItMakes()
    {
        LocatedRegistration registration = Assert.Single(await ReadAsync("r.Shared<IFoo>(_ => new Foo());"));

        Assert.Equal("App.IFoo", Name(registration.Located));
        Assert.Equal("App.Foo", Name(registration.Implementation!));
        Assert.Null(registration.NoImplementation);
    }

    [Theory]
    [InlineData("r.Each<IFoo>(_ => (new Foo()));")]
    [InlineData("r.Shared(_ => new Foo());")]
    [InlineData("r.Shared<Foo>(_ => new());")]
    public async Task EachAnInferredTypeAndATargetTypedNew_AreRead(string body)
    {
        LocatedRegistration registration = Assert.Single(await ReadAsync(body));

        Assert.Equal("App.Foo", Name(registration.Implementation!));
    }

    [Theory]
    [InlineData("r.Shared<IFoo>(l => l.Get<Foo>());", "the factory's result is InvocationExpression")]
    [InlineData("r.Shared<IFoo>(l => { return new Foo(); });", "the factory has a block body")]
    [InlineData("r.Shared<IFoo>(Make); static IFoo Make(Denice.Composition.Resolver l) => new Foo();", "the factory is IdentifierName")]
    public async Task AFactoryOfAnotherShape_LocatesTheTypeOnly_AndSaysWhy(string body, string why)
    {
        LocatedRegistration registration = Assert.Single(await ReadAsync(body));

        Assert.Equal("App.IFoo", Name(registration.Located));
        Assert.Null(registration.Implementation);
        Assert.Equal(why, registration.NoImplementation);
    }

    [Fact]
    public async Task APrivateNestedClass_IsNamedByItsMetadataName()
    {
        string source = ServiceRuleSources.Lookup + ServiceRuleSources.Types + """
            namespace App
            {
                internal static class Registration
                {
                    internal static void Register(Denice.Composition.Registrar r) => r.Shared<IFoo>(_ => new Hidden<int>());

                    private sealed class Hidden<T> : IFoo
                    {
                        public void Run() { }
                    }
                }
            }
            """;

        LocatedRegistration registration = Assert.Single(await ReadSourceAsync(source));

        Assert.Equal("App.Registration+Hidden`1", Name(registration.Implementation!));
    }

    [Fact]
    public async Task ATypeParameter_HasNoName_AndSaysWhy()
    {
        string source = ServiceRuleSources.Lookup + ServiceRuleSources.Types + """
            namespace App
            {
                internal static class Forwarder
                {
                    internal static void Add<T>(Denice.Composition.Registrar r) where T : class => r.Shared<T>(_ => null!);
                }
            }
            """;

        LocatedRegistration registration = Assert.Single(await ReadSourceAsync(source));

        Assert.Null(LocatedRegistrations.NameOf(registration.Located, out string? whyNot));
        Assert.Equal("is a type parameter", whyNot);
    }

    [Fact]
    public async Task AMethodNamedSharedOnAnotherType_IsNotARegistration()
    {
        string source = ServiceRuleSources.Types + """
            namespace App
            {
                internal sealed class Layer
                {
                    internal Layer Shared<T>(System.Func<object, T> make) => this;

                    internal void Use() => Shared<IFoo>(_ => new Foo()).Shared<IFoo>(_ => new Foo());
                }
            }
            """;

        Assert.Empty(await ReadSourceAsync(source));
    }

    private static string? Name(ITypeSymbol type) => LocatedRegistrations.NameOf(type, out _);

    private static Task<IReadOnlyList<LocatedRegistration>> ReadAsync(string body) => ReadSourceAsync(ServiceRuleSources.Registration(body));

    private static async Task<IReadOnlyList<LocatedRegistration>> ReadSourceAsync(string source)
    {
        Compilation compilation = await AnalyzerRunner.CompileAsync(source, ServiceRuleSources.DeniceAssembly).ConfigureAwait(false);
        SyntaxTree tree = compilation.SyntaxTrees.Single();
        return LocatedRegistrations.In(tree, compilation.GetSemanticModel(tree), CancellationToken.None).ToList();
    }
}
