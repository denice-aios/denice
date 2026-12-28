// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// Which type parameters reach the lookup, as both DN0111 and the located-types pass find them: one the lookup is asked
/// for, and one passed on to such a type parameter, of a method or a type, to any depth, but never a lookup's own type
/// parameter; named the same from source and from metadata, with no comma.
/// </summary>
public class LookupForwardersTests
{
    private const string Source = """
        namespace App
        {
            internal static class Methods
            {
                internal static T Direct<T>() where T : class => Denice.Composition.ServiceLookup.Get<T>();

                internal static T Passed<T>() where T : class => Direct<T>();

                internal static T Unrelated<T>(T value) => value;

                internal static TSecond Two<TFirst, TSecond>(TFirst first, int count) where TSecond : class => new Holder<TSecond>().Value;
            }

            internal sealed class Holder<T>
                where T : class
            {
                internal T Value => Denice.Composition.ServiceLookup.Get<T>();
            }
        }

        """;

    [Fact]
    public async Task TheForwardedTypeParameters_AreTheLookupsAndThosePassedOnToThem_OfMethodsAndTypes()
    {
        HashSet<string> forwarded = LookupForwarders.Find(await UsesAsync(), []);

        Assert.Equal(
            ["M:App.Methods.Direct``1~``0#0", "M:App.Methods.Passed``1~``0#0", "M:App.Methods.Two``2(``0;System.Int32)~``1#1", "T:App.Holder`1#0"],
            forwarded.Order(System.StringComparer.Ordinal));
    }

    [Fact]
    public async Task AnotherAssemblysForwardedTypeParameter_SeedsTheSearch()
    {
        HashSet<string> forwarded = LookupForwarders.Find(await UsesAsync(), ["M:Remote.Forward.Get``1~``0#0"]);

        Assert.Contains("M:Remote.Forward.Get``1~``0#0", forwarded);
        Assert.DoesNotContain(forwarded, id => id.StartsWith("M:App.Methods.Unrelated", System.StringComparison.Ordinal));
    }

    // The fixture's ServiceLookup.Get<T> and All<T>, compiled with the source, pass their T to IServiceLookup.Resolve<T> and
    // ResolveAll<T>, as the real lookup does: each is itself a lookup, checked where it is called, so neither T forwards.
    [Theory]
    [InlineData("Resolve", "Get")]
    [InlineData("ResolveAll", "All")]
    public async Task ALookupsOwnTypeParameter_PassedToTheLocator_IsNeverAForwarder(string locatorMember, string lookupMember)
    {
        IReadOnlyCollection<ISymbol> uses = await UsesAsync();
        IMethodSymbol forward = uses.OfType<IMethodSymbol>().First(use => string.Equals(use.Name, locatorMember, System.StringComparison.Ordinal));
        ITypeParameterSymbol passed = Assert.IsAssignableFrom<ITypeParameterSymbol>(Assert.Single(LookupForwarders.Passed(forward, [])));
        Assert.Equal(lookupMember, passed.DeclaringMethod?.Name);

        HashSet<string> forwarded = LookupForwarders.Find(uses, []);

        string? id = LookupForwarders.Id(passed);
        Assert.NotNull(id);
        Assert.DoesNotContain(id, forwarded);
        Assert.DoesNotContain(forwarded, id => id.StartsWith("M:Denice.Composition.ServiceLookup.", System.StringComparison.Ordinal));
    }

    // Every member the source uses, resolved as DN0111 and the pass resolve them.
    private static async Task<IReadOnlyCollection<ISymbol>> UsesAsync()
    {
        Compilation compilation = await AnalyzerRunner.CompileAsync(ServiceRuleSources.Lookup + Source, ServiceRuleSources.LookupAssembly).ConfigureAwait(false);
        SyntaxTree tree = compilation.SyntaxTrees.Single();
        SemanticModel model = compilation.GetSemanticModel(tree);
        return (await tree.GetRootAsync().ConfigureAwait(false)).DescendantNodes()
            .Select(node => model.GetOperation(node, CancellationToken.None))
            .OfType<IOperation>()
            .Select(operation => MemberUseScanner.Resolve(operation).Member)
            .OfType<ISymbol>()
            .Where(LookupForwarders.MayPass)
            .ToList();
    }
}
