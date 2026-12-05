// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Immutable;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0045, the construction rule: a service class is made only inside its own assembly's Register method (a static
/// Register(Registrar)), lambdas included, and its constructors are internal or private.
/// </summary>
public class ConstructionOnlyInRegisterAnalyzerTests
{
    [Fact]
    public async Task AServiceMadeOnlyInRegister_IsNotReported()
    {
        Assert.Empty(await RunAsync(Registration("r.Shared<IFoo>(_ => new Foo());")));
    }

    [Fact]
    public async Task AServiceMadeInALocalFunctionInsideRegister_IsNotReported()
    {
        Assert.Empty(await RunAsync(Registration("""
            r.Shared<IFoo>(_ => Make());

            static IFoo Make() => new Foo();
            """)));
    }

    [Theory]
    [InlineData("internal static IFoo Create() => new Foo();")]
    [InlineData("internal IFoo Make() => new Foo();")]
    [InlineData("internal static IFoo Shared { get; } = new Foo();")]
    [InlineData("internal static void Register(int r) => _ = new Foo();")]
    [InlineData("internal static IFoo Typed() { Foo made = new(); return made; }")]
    public async Task AServiceMadeAnywhereElse_IsReported(string member)
    {
        string source = Registration("r.Shared<IFoo>(_ => new Foo());") + $$"""
            namespace App
            {
                internal sealed class Elsewhere
                {
                    {{member}}
                }
            }
            """;

        Diagnostic diagnostic = Assert.Single(await RunAsync(source));

        diagnostic.AssertReported(ConstructionOnlyInRegisterAnalyzer.DiagnosticId);
        Assert.StartsWith("'Foo' is a service, made only in its assembly's Register method", diagnostic.Message(), StringComparison.Ordinal);
    }

    // Moved from the retired DN0003 (its loosening, Tim "keep-old-loosened"): a service with an internal constructor that
    // its Register method makes is still reported when the class makes itself again outside Register.
    [Fact]
    public async Task AnInternalConstructor_CalledAgainOutsideRegister_IsReported()
    {
        string source = Registration("r.Shared<IFoo>(_ => new Widget());") + """
            namespace App
            {
                internal sealed class Widget : IFoo
                {
                    internal Widget()
                    {
                    }

                    public void Run() { }

                    internal static IFoo Second() => new Widget();
                }
            }
            """;

        Diagnostic diagnostic = Assert.Single(await RunAsync(source));

        diagnostic.AssertReported(ConstructionOnlyInRegisterAnalyzer.DiagnosticId);
        Assert.StartsWith("'Widget' is a service, made only in its assembly's Register method", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AClassWithNoServiceInterface_IsMadeAnywhere()
    {
        string source = ServiceRuleSources.Types + """
            namespace App
            {
                internal static class Elsewhere
                {
                    internal static Plain Make() => new Plain();
                }
            }
            """;

        Assert.Empty(await RunAsync(source));
    }

    [Theory]
    [InlineData("public Widget() { }")]
    [InlineData("protected internal Widget() { }")]
    [InlineData("")]
    public async Task AServiceWithAPublicConstructor_IsReported(string constructor)
    {
        string source = ServiceRuleSources.Types + $$"""
            namespace App
            {
                public class Widget : IFoo
                {
                    {{constructor}}

                    public void Run() { }
                }
            }
            """;

        Diagnostic diagnostic = Assert.Single(await RunAsync(source));

        Assert.Equal("'Widget' is a service, so its constructor is internal or private, never public or protected", diagnostic.Message());
    }

    [Fact]
    public async Task AnAbstractServiceBase_MayHaveAProtectedConstructor()
    {
        string source = ServiceRuleSources.Types + """
            namespace App
            {
                public abstract class WidgetBase : IFoo
                {
                    protected WidgetBase() { }

                    public abstract void Run();
                }
            }
            """;

        Assert.Empty(await RunAsync(source));
    }

    [Fact]
    public async Task ATestAssembly_MakesWhatItNeeds()
    {
        string source = ServiceRuleSources.Types + """
            namespace App
            {
                public static class Tests
                {
                    internal static IFoo Make() => new Foo();
                }
            }
            """;

        Assert.Empty(await RunAsync(source, "Denice.CrossPlatform.Tests"));
    }

    /// <summary>The fixture types and an assembly's Register method with the given body.</summary>
    /// <param name="body">The Register method's statements.</param>
    /// <returns>The fixture source.</returns>
    internal static string Registration(string body) => ServiceRuleSources.Lookup + ServiceRuleSources.Types + $$"""
        namespace App
        {
            internal static class Registration
            {
                internal static void Register(Denice.Composition.Registrar r)
                {
                    {{body}}
                }
            }
        }

        """;

    private static Task<ImmutableArray<Diagnostic>> RunAsync(string source, string assembly = ServiceRuleSources.DeniceAssembly) =>
        AnalyzerRunner.RunAsync<ConstructionOnlyInRegisterAnalyzer>(source, assembly);
}
