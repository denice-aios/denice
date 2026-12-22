// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Immutable;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0024: a static never holds a service, directly, in its type's tree, or inside the fields of what it holds ("close");
/// never is mutable state; and the one exemption is a native callback slot read only inside an [UnmanagedCallersOnly]
/// method of its own type ("strict").
/// </summary>
public class NoStaticServiceHolderAnalyzerTests
{
    [Theory]
    [InlineData("private static readonly IFoo Field = new Foo();")]
    [InlineData("internal static IFoo Shared { get; } = new Foo();")]
    [InlineData("private static readonly Foo Concrete = new Foo();")]
    [InlineData("private static readonly System.Func<IFoo> Maker = () => null!;")]
    [InlineData("private static readonly System.TimeProvider Clock = System.TimeProvider.System;")]
    [InlineData("internal static IFoo Computed => null!;")]
    public async Task AStaticHoldingAService_IsReported(string member)
    {
        Diagnostic diagnostic = Assert.Single(await RunAsync(Holder(member)));

        diagnostic.AssertReported(NoStaticServiceHolderAnalyzer.DiagnosticId);
        Assert.Contains("holds a service;", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AStaticHoldingAServiceInsideAFieldOfWhatItHolds_IsReported_AllTheWayDown()
    {
        string source = Holder("""
            private static readonly Outer Kept = new Outer();

            private sealed class Outer
            {
                internal Inner Middle = new Inner();
            }

            private sealed class Inner
            {
                internal IFoo? Service;
            }
            """);

        Diagnostic diagnostic = Assert.Single(await RunAsync(source));

        Assert.Contains("'Kept' holds a service inside a field of what it holds", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("private static int count;", "is mutable state")]
    [InlineData("internal static string Name { get; set; } = string.Empty;", "is mutable state")]
    [InlineData("private static readonly System.Collections.Generic.Dictionary<string, int> Table = new();", "is a mutable collection")]
    [InlineData("private static readonly System.Collections.Concurrent.ConcurrentQueue<int> Queue = new();", "is a mutable collection")]
    [InlineData("private static Plain? last;", "is mutable state")]
    public async Task MutableStaticState_IsReported(string member, string why)
    {
        Diagnostic diagnostic = Assert.Single(await RunAsync(Holder(member)));

        Assert.Contains(why, diagnostic.Message(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("private const int Limit = 3;")]
    [InlineData("private static readonly string Name = \"fixed\";")]
    [InlineData("private static readonly int[] Sizes = [1, 2];")]
    [InlineData("private static readonly System.Collections.Generic.IReadOnlyDictionary<string, int> Table = new System.Collections.Generic.Dictionary<string, int>();")]
    [InlineData("private static readonly Plain Data = new Plain();")]
    [InlineData("private static readonly IComThing? Com = null;")]
    [InlineData("internal static int Computed => 3;")]
    public async Task AStaticThatHoldsNoServiceAndCannotChange_IsNotReported(string member)
    {
        Assert.Empty(await RunAsync(Holder(member)));
    }

    [Fact]
    public async Task ACallbackSlot_ReadOnlyInsideTheCallbackOfItsOwnType_IsNotReported()
    {
        string source = Holder("""
            private static IFoo? target;

            internal static void Install(IFoo value)
            {
                target = value;
                System.Threading.Volatile.Write(ref target, value);
                _ = System.Threading.Interlocked.Exchange(ref target, value);
            }

            [System.Runtime.InteropServices.UnmanagedCallersOnly]
            private static void Callback()
            {
                System.Threading.Volatile.Read(ref target)?.Run();
            }
            """);

        Assert.Empty(await RunAsync(source));
    }

    [Theory]
    [InlineData("internal static bool Occupied => target is not null;")]
    [InlineData("internal static IFoo? Target() => System.Threading.Volatile.Read(ref target);")]
    public async Task ACallbackSlot_ReadAnywhereElse_IsReported(string reader)
    {
        string source = Holder($$"""
            private static IFoo? target;

            {{reader}}

            [System.Runtime.InteropServices.UnmanagedCallersOnly]
            private static void Callback()
            {
                target?.Run();
            }
            """);

        Diagnostic diagnostic = Assert.Single(await RunAsync(source));

        Assert.Contains("'target' holds a service", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACallbackSlot_ReadInsideAnotherTypesCallback_IsReported()
    {
        string source = Holder("""
            internal static IFoo? target;

            private static class Other
            {
                [System.Runtime.InteropServices.UnmanagedCallersOnly]
                private static void Callback()
                {
                    target?.Run();
                }
            }
            """);

        Assert.Single(await RunAsync(source));
    }

    [Fact]
    public async Task AnInterfaceNothingLocates_IsNotAService_ButMutableStateStillIs()
    {
        string source = Holder("""
            private static readonly IFoo Service = new Foo();
            private static int count;
            """);

        Diagnostic diagnostic = Assert.Single(await AnalyzerRunner.RunAsync<NoStaticServiceHolderAnalyzer>(
            source, ServiceRuleSources.DeniceAssembly, ServiceRuleSources.Locating("Denice.Engine", "App.IOther", string.Empty)));

        Assert.Contains("'count' is mutable state", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheLookupsOwnAssembly_IsNotAnalysed()
    {
        Assert.Empty(await RunAsync(Holder("private static IFoo? kept;"), "Denice.Composition"));
    }

    [Fact]
    public async Task ATestAssemblysStatic_IsReported()
    {
        Assert.Single(await RunAsync(Holder("private static readonly IFoo Shared = new Foo();"), "Denice.CrossPlatform.Tests"));
    }

    [Theory]
    [InlineData("private static readonly IFoo Got = Denice.Composition.ServiceLookup.Get<IFoo>();")]
    [InlineData("private static readonly IFoo Got = Denice.Composition.ServiceLookup.Instance.Resolve<IFoo>();")]
    public async Task AStaticKeepingAServiceGotThroughTheLocator_IsReported(string member)
    {
        // Through the static forward or through IServiceLookup itself, a service kept in a static is still kept.
        Diagnostic diagnostic = Assert.Single(await RunAsync(ServiceRuleSources.Lookup + Holder(member)));

        diagnostic.AssertReported(NoStaticServiceHolderAnalyzer.DiagnosticId);
        Assert.StartsWith("Static 'Got' holds a service;", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnInstanceField_IsNotThisRulesConcern()
    {
        Assert.Empty(await RunAsync(Holder("private readonly IFoo service = new Foo();")));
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
        AnalyzerRunner.RunAsync<NoStaticServiceHolderAnalyzer>(source, assembly, ServiceRuleSources.FooAndClock);
}
