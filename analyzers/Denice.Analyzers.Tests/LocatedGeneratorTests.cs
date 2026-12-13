// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// The located generator: each Registrar.Shared&lt;T&gt; and Registrar.Each&lt;T&gt; call publishes its T as
/// [assembly: Located(typeof(T))], and the class its factory makes with new as [assembly: LocatedImplementation(typeof(X))].
/// </summary>
public class LocatedGeneratorTests
{
    private const string Located = "[assembly: global::Denice.Composition.LocatedAttribute(typeof(";
    private const string Implementation = "[assembly: global::Denice.Composition.LocatedImplementationAttribute(typeof(";

    [Fact]
    public async Task ASharedCallWithANewFactory_PublishesTheTypeAndTheClassItMakes()
    {
        string text = await GeneratedAsync("r.Shared<IFoo>(_ => new Foo());");

        Assert.Contains(Located + "global::App.IFoo))]", text, StringComparison.Ordinal);
        Assert.Contains(Implementation + "global::App.Foo))]", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("r.Each<IFoo>(_ => (new Foo()));")]
    [InlineData("r.Shared(_ => new Foo());")]
    [InlineData("r.Shared<Foo>(_ => new());")]
    public async Task EachAnInferredTypeAndATargetTypedNew_ArePublished(string registration)
    {
        string text = await GeneratedAsync(registration);

        Assert.Contains(Implementation + "global::App.Foo))]", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFactoryOfAnotherShape_PublishesTheTypeOnly_AndSaysWhy()
    {
        string text = await GeneratedAsync("r.Shared<IFoo>(l => l.Get<Foo>());");

        Assert.Contains(Located + "global::App.IFoo))]", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Implementation, text, StringComparison.Ordinal);
        Assert.Contains(
            "// No LocatedImplementationAttribute for global::App.IFoo: the factory's result is InvocationExpression, not a new expression.",
            text,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("r.Shared<IFoo>(l => { return new Foo(); });", "the factory has a block body")]
    [InlineData("r.Shared<IFoo>(Make); static IFoo Make(Denice.Composition.Resolver l) => new Foo();", "the factory is IdentifierName")]
    public async Task AFactoryThatIsNotAnExpressionLambda_SaysWhatItIs(string registration, string why)
    {
        string text = await GeneratedAsync(registration);

        Assert.Contains($"// No LocatedImplementationAttribute for global::App.IFoo: {why}, not a new expression.", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATypeAnAssemblyAttributeCannotName_IsNotPublished_AndSaysWhy()
    {
        string source = ServiceRuleSources.Lookup + ServiceRuleSources.Types + """
            namespace App
            {
                internal static class Registration
                {
                    internal static void Register(Denice.Composition.Registrar r) => r.Shared<IFoo>(_ => new Hidden());

                    private sealed class Hidden : IFoo
                    {
                        public void Run() { }
                    }
                }
            }
            """;

        string text = Assert.IsType<string>(await GeneratedFromAsync(source));

        Assert.Contains(Located + "global::App.IFoo))]", text, StringComparison.Ordinal);
        Assert.Contains(
            "// Not published as LocatedImplementationAttribute: global::App.Registration.Hidden is inside Hidden, whose accessibility is Private.",
            text,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSameTypeRegisteredTwice_IsPublishedOnce()
    {
        string text = await GeneratedAsync("r.Shared<IFoo>(_ => new Foo()); r.Each<IFoo>(_ => new Foo());");

        Assert.Single(text.Split('\n'), line => line.StartsWith(Located + "global::App.IFoo))]", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnAssemblyWithNoRegistration_GetsNoFile()
    {
        Assert.Null(await GeneratedFromAsync(ServiceRuleSources.Lookup + ServiceRuleSources.Types));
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

        Assert.Null(await GeneratedFromAsync(source));
    }

    [Fact]
    public async Task TheGeneratedFile_Compiles()
    {
        CSharpCompilation compilation = await CompileAsync(ServiceRuleSources.Registration("r.Shared<IFoo>(_ => new Foo()); r.Shared<IFoo>(l => l.Get<Foo>());"));

        CSharpCompilation generated = LocatedGeneration.Run(compilation);

        Assert.Equal(compilation.SyntaxTrees.Length + 1, generated.SyntaxTrees.Length);
        Assert.Empty(generated.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
    }

    private static async Task<string> GeneratedAsync(string body) => Assert.IsType<string>(await GeneratedFromAsync(ServiceRuleSources.Registration(body)).ConfigureAwait(false));

    private static async Task<string?> GeneratedFromAsync(string source) => LocatedGeneration.Text(await CompileAsync(source).ConfigureAwait(false));

    private static async Task<CSharpCompilation> CompileAsync(string source) =>
        (CSharpCompilation)await AnalyzerRunner.CompileAsync(source, ServiceRuleSources.DeniceAssembly).ConfigureAwait(false);
}
