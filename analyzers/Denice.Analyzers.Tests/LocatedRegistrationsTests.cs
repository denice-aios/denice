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
    [InlineData("r.Add<IFoo>(new Foo());", "App.IFoo", "App.Foo")]
    [InlineData("r.Add<IFoo>((new Foo()));", "App.IFoo", "App.Foo")]
    [InlineData("r.Add(new Foo());", "App.Foo", "App.Foo")]
    [InlineData("r.Add<Foo>(new());", "App.Foo", "App.Foo")]
    public async Task AnAddCallWithANewItem_LocatesTheTypeAndTheClassItMakes(string body, string located, string made)
    {
        LocatedRegistration registration = Assert.Single(await ReadAsync(body));

        Assert.Equal(located, Name(registration.Located));
        Assert.Equal(made, Name(registration.Implementation!));
    }

    [Theory]
    [InlineData("IFoo made = new Foo(); r.Add<IFoo>(made);", "the item is IdentifierName")]
    [InlineData("r.Add<IFoo>(Holder.Made);", "the item is SimpleMemberAccessExpression")]
    public async Task AnAddCallWithAnExistingItem_LocatesTheTypeOnly_AndSaysWhy(string body, string why)
    {
        string source = ServiceRuleSources.Registration(body) + """
            namespace App
            {
                internal static class Holder
                {
                    internal static readonly IFoo Made = new Foo();
                }
            }
            """;

        LocatedRegistration registration = Assert.Single(await ReadSourceAsync(source));

        Assert.Equal("App.IFoo", Name(registration.Located));
        Assert.Null(registration.Implementation);
        Assert.Equal(why, registration.NoImplementation);
    }

    [Theory]
    [InlineData("src/Denice.Engine/Registration.cs", true)]
    [InlineData("C:\\repo\\src\\Denice.CrossPlatform.MacOS\\PlatformServices.cs", true)]
    [InlineData("PlatformServices.cs", true)]
    [InlineData("src/Denice.Engine/Registration.Tests.cs", false)]
    [InlineData("src/Denice.Engine/MyRegistration.cs", false)]
    [InlineData("src/Denice.Engine/registration.cs", false)]
    [InlineData("src/Registration.cs/Other.cs", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsRegistrationFile_IsTrueOnlyForTheTwoNames(string? path, bool expected)
    {
        Assert.Equal(expected, LocatedRegistrations.IsRegistrationFile(path));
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

    [Fact]
    public async Task ARegistrationWhoseFactoryNamesATypeTheCompilationCannotSee_DoesNotBind_AndIsNotRead()
    {
        // A build that cannot see the class (a project it could not read) binds no method for the call, so what it
        // registers is unknown: it is not read as a registration, and it is reported as unbound.
        string source = ServiceRuleSources.Registration("r.Shared<IFoo>(_ => new Missing()); r.Shared<Foo>(_ => new Foo());");
        Compilation compilation = await AnalyzerRunner.CompileAsync(source, ServiceRuleSources.DeniceAssembly, "CS0246");
        SyntaxTree tree = compilation.SyntaxTrees.Single();
        SemanticModel model = compilation.GetSemanticModel(tree);

        (Location site, CandidateReason reason, string? error) = Assert.Single(LocatedRegistrations.Unbound(tree, model, CancellationToken.None));
        Assert.StartsWith("CS0246 ", error, System.StringComparison.Ordinal);
        Assert.Contains("new Missing()", (await tree.GetTextAsync()).ToString(site.SourceSpan), System.StringComparison.Ordinal);
        Assert.NotEqual(CandidateReason.None, reason);
        Assert.Equal("App.Foo", Name(Assert.Single(LocatedRegistrations.In(tree, model, CancellationToken.None)).Located));
    }

    [Fact]
    public async Task EveryCallThatBinds_IsNotUnbound()
    {
        Compilation compilation = await AnalyzerRunner.CompileAsync(ServiceRuleSources.Registration("r.Shared<IFoo>(_ => new Foo()); r.Add<IFoo>(new Foo());"), ServiceRuleSources.DeniceAssembly);
        SyntaxTree tree = compilation.SyntaxTrees.Single();

        Assert.Empty(LocatedRegistrations.Unbound(tree, compilation.GetSemanticModel(tree), CancellationToken.None));
    }

    [Fact]
    public async Task ACallOfAnotherRegisterMethod_IsReadWithItsAssembly_AndAnyOtherRegisterIsNot()
    {
        string source = ServiceRuleSources.Registration("App.More.Register(r); App.More.Register(1);") + """
            namespace App
            {
                internal static class More
                {
                    internal static void Register(Denice.Composition.Registrar r) { }

                    internal static void Register(int notARegistrar) { }
                }
            }
            """;
        Compilation compilation = await AnalyzerRunner.CompileAsync(source, ServiceRuleSources.DeniceAssembly);
        SyntaxTree tree = compilation.SyntaxTrees.Single();

        (Location site, string assembly) = Assert.Single(LocatedRegistrations.RegisterCallsIn(tree, compilation.GetSemanticModel(tree), CancellationToken.None));
        Assert.Equal(ServiceRuleSources.DeniceAssembly, assembly);
        Assert.Equal("App.More.Register(r)", (await tree.GetTextAsync()).ToString(site.SourceSpan));
        Assert.Empty(LocatedRegistrations.Unbound(tree, compilation.GetSemanticModel(tree), CancellationToken.None));
    }

    // Program starts production with ServiceLookup.Run(Registration.Register, app, report): the registrations are the first of
    // more arguments, in a file that names only Run.
    [Theory]
    [InlineData("Start(stored)", "Start(Registration.Register)")]
    [InlineData("Run(stored, () => 0, new object())", "Run(Registration.Register, () => 0, new object())")]
    public async Task AStartOrRunGivenARegisterMethodGroup_NamesTheRoot_AndOneGivenAStoredDelegateDoesNot(string stored, string call)
    {
        string source = ServiceRuleSources.Registration(string.Empty) + $$"""
            namespace App
            {
                internal static class Program
                {
                    internal static void Main(System.Action<Denice.Composition.Registrar> stored)
                    {
                        _ = Denice.Composition.ServiceLookup.{{call}};
                        _ = Denice.Composition.ServiceLookup.{{stored}};
                    }
                }
            }
            """;
        Assert.True(LocatedRegistrations.MayStart(source));
        Compilation compilation = await AnalyzerRunner.CompileAsync(source, ServiceRuleSources.LookupAssembly);
        SyntaxTree tree = compilation.SyntaxTrees.Single();

        (Location site, string assembly) = Assert.Single(LocatedRegistrations.StartsIn(tree, compilation.GetSemanticModel(tree), CancellationToken.None));
        Assert.Equal(ServiceRuleSources.LookupAssembly, assembly);
        Assert.Contains(call, (await tree.GetTextAsync()).ToString(site.SourceSpan), System.StringComparison.Ordinal);
        Assert.False(LocatedRegistrations.MayStart("class A { }"));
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
