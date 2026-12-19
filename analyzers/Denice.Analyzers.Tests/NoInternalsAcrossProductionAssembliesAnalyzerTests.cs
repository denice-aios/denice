// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

public class NoInternalsAcrossProductionAssembliesAnalyzerTests
{
    private const string RuleId = NoInternalsAcrossProductionAssembliesAnalyzer.DiagnosticId;

    private const string Producer = "Denice.Producer";

    private const string Consumer = "Denice.Consumer";

    private const string TestConsumer = "Denice.Consumer.Tests";

    private const string AnalyzerConsumer = "Denice.Rules";

    private const string TestProducer = "Denice.Producer.Helpers";

    // The categories file as eng/binary-categories.targets writes it: two production assemblies, a test assembly, an
    // analyzer, and a test assembly that declares internals of its own.
    private const string Yaml = """
        binaries:
          - name: Denice.Producer
            type: production
            language: dotnet
            references: []
            internalsVisibleTo: [Denice.Consumer, Denice.Consumer.Tests, Denice.Rules]
          - name: Denice.Consumer
            type: production
            language: dotnet
            references: [Denice.Producer]
            internalsVisibleTo: []
          - name: Denice.Consumer.Tests
            type: test
            language: dotnet
            references: [Denice.Producer]
            internalsVisibleTo: []
          - name: Denice.Rules
            type: analyzer
            language: dotnet
            references: [Denice.Producer]
            internalsVisibleTo: []
          - name: Denice.Producer.Helpers
            type: test
            language: dotnet
            references: []
            internalsVisibleTo: [Denice.Consumer]
        """;

    // The declaring assembly: every kind of internal a consumer can reach, granted to all three consumers.
    private const string ProducerSource = """
        using System;
        using System.Runtime.CompilerServices;

        [assembly: InternalsVisibleTo("Denice.Consumer")]
        [assembly: InternalsVisibleTo("Denice.Consumer.Tests")]
        [assembly: InternalsVisibleTo("Denice.Rules")]

        namespace Denice.Producer
        {
            internal class Hidden
            {
                public int Field;
                public int Property { get; set; }
                public event Action? Changed;
                public void Run() { }
                public void Deconstruct(out int first, out int second) { first = 0; second = 0; Changed?.Invoke(); }
                public static Hidden operator +(Hidden left, Hidden right) => left;
                public static implicit operator int(Hidden value) => 0;
                public static explicit operator Hidden(int value) => new Hidden();
            }

            internal interface IHidden { }

            internal delegate void HiddenHandler();

            internal sealed class HiddenAttribute : Attribute { }

            internal struct HiddenValue { }

            internal class HiddenException : Exception { }

            internal static class HiddenExtensions
            {
                public static void Poke(this string value) { }
            }

            public class Open
            {
                public void Visible() { }
                internal void Secret() { }
                internal static void StaticSecret() { }
                internal virtual void Overridable() { }
                protected internal void Shared() { }
                public static void Generic<T>() { }
                public class Inner { }
                internal class InnerHidden { }
            }

            public sealed class OpenAttribute(Type subject) : Attribute
            {
                public Type Subject { get; } = subject;
            }
        }
        """;

    private const string Prelude = """
        using System;
        using System.Collections.Generic;
        using Denice.Producer;

        namespace Denice.Consumer
        {

        """;

    private const string Postlude = "\n}\n";

    private const string Hidden = "Denice.Producer.Hidden";

    private const string IHidden = "Denice.Producer.IHidden";

    private const string HiddenHandler = "Denice.Producer.HiddenHandler";

    private const string HiddenValue = "Denice.Producer.HiddenValue";

    private const string HiddenException = "Denice.Producer.HiddenException";

    // Every compiled use and every declaration position, each with the subjects it must report, one per diagnostic.
    public static TheoryData<string, string[]> ReportedUses => new()
    {
        { "static class C { static void M() => new Open().Secret(); }", ["Denice.Producer.Open.Secret()"] },
        { "static class C { static void M() => Open.StaticSecret(); }", ["Denice.Producer.Open.StaticSecret()"] },
        { "static class C { static void M() => \"text\".Poke(); }", ["Denice.Producer.HiddenExtensions.Poke(string)"] },
        { "static class C { static object M() => new Hidden(); }", ["Denice.Producer.Hidden.Hidden()"] },
        { "static class C { static void M(object o) => ((Hidden)o).Run(); }", [Hidden, "Denice.Producer.Hidden.Run()"] },
        { "static class C { static int M(object o) => ((Hidden)o).Field; }", [Hidden, "Denice.Producer.Hidden.Field"] },
        { "static class C { static int M(object o) => ((Hidden)o).Property; }", [Hidden, "Denice.Producer.Hidden.Property"] },
        { "static class C { static void M(object o) => ((Hidden)o).Changed += () => { }; }", [Hidden, "Denice.Producer.Hidden.Changed"] },
        { "static class C { static int M(object o) => (int)(Hidden)o; }", [Hidden, "Denice.Producer.Hidden.implicit operator int(Denice.Producer.Hidden)"] },
        { "static class C { static object M() => (Hidden)1; }", [Hidden, "Denice.Producer.Hidden.explicit operator Denice.Producer.Hidden(int)"] },
        { "static class C { static object M(object o) => o as IHidden; }", [IHidden] },
        { "static class C { static object M(object o, object p) => (Hidden)o + (Hidden)p; }", [Hidden, Hidden, "Denice.Producer.Hidden.operator +(Denice.Producer.Hidden, Denice.Producer.Hidden)"] },
        { "static class C { static void Act() { } static object M() => new HiddenHandler(Act); }", [HiddenHandler] },
        { "static class C { static Type M() => typeof(Hidden); }", [Hidden] },
        { "static class C { static string M() => nameof(Hidden); }", [Hidden] },
        { "static class C { static object M() => default(HiddenValue); }", [HiddenValue] },
        { "static class C { static bool M(object o) => o is IHidden; }", [IHidden] },
        { "static class C { static bool M(object o) => o is Hidden h && h != null; }", [Hidden] },
        { "static class C { static int M(object o) => o switch { Hidden => 1, _ => 0 }; }", [Hidden] },
        { "static class C { static bool M(object o) => o is Hidden (0, 0); }", [Hidden, "Denice.Producer.Hidden.Deconstruct(out int, out int)"] },
        { "static class C { static object M() => new Hidden[1]; }", [Hidden] },
        { "static class C { static void M() { try { } catch (HiddenException) { } } }", [HiddenException] },
        { "static class C { static void M() => Open.Generic<Hidden>(); }", [Hidden] },
        { "static class C { static object M() => new List<Hidden>(); }", [Hidden] },
        { "static class C { static object M() => new Open.InnerHidden(); }", ["Denice.Producer.Open.InnerHidden.InnerHidden()"] },
        { "[Hidden] static class C { }", ["Denice.Producer.HiddenAttribute.HiddenAttribute()"] },
        { "[Open(typeof(Hidden))] static class C { }", [Hidden] },
        { "class C : Hidden { }", [Hidden] },
        { "class C : IHidden { }", [IHidden] },
        { "class C<T> where T : IHidden { }", [IHidden] },
        { "class C { internal Hidden? Field; }", [Hidden] },
        { "class C { internal Hidden? Property { get; set; } }", [Hidden] },
        { "class C { internal Hidden? Returned() => null; }", [Hidden] },
        { "class C { internal void Parameter(Hidden value) { } }", [Hidden] },
        { "class C { internal int this[Hidden key] => 0; }", [Hidden] },
        { "class C { internal event HiddenHandler? Raised; void Use() => Raised?.Invoke(); }", [HiddenHandler, "Denice.Producer.HiddenHandler.Invoke()"] },
        { "class C { internal List<Hidden[]>? Nested; }", [Hidden] },
        { "class C { void M() { Hidden? local = null; _ = local; } }", [Hidden] },
        { "class C { void M() { void Local(Hidden value) { } } }", [Hidden] },
        { "class C { void M() { Action<Hidden> act = (Hidden value) => { }; } }", [Hidden, Hidden] },
        { "class C : Open { internal override void Overridable() { } }", ["Denice.Producer.Open.Overridable()"] },
        { "static class C { static void M() => new Open().Shared(); }", ["Denice.Producer.Open.Shared()"] },
    };

    // Uses that need no grant, and an assembly's own internals: each reports nothing.
    public static TheoryData<string> QuietUses => new()
    {
        "static class C { static void M() => new Open().Visible(); }",
        "static class C { static void M() => Open.Generic<Open.Inner>(); }",
        "class C : Open { void M() => Shared(); }",
        "internal class Own { internal void Run() { } } static class C { static void M() => new Own().Run(); }",
    };

    // The three consumers that are not production: a test assembly and an analyzer each reach a producer internal.
    public static TheoryData<string> NonProductionConsumers => new() { TestConsumer, AnalyzerConsumer };

    [Theory]
    [MemberData(nameof(ReportedUses))]
    public async Task AProductionAssembly_UsingAnotherProductionAssemblysInternal_IsReported(string declarations, string[] expected)
    {
        ImmutableArray<Diagnostic> diagnostics = await RunAsync(declarations, Consumer);

        Assert.All(diagnostics, diagnostic => diagnostic.AssertReported(RuleId));
        Assert.Equal(expected.OrderBy(subject => subject, StringComparer.Ordinal), Subjects(diagnostics));
    }

    [Theory]
    [MemberData(nameof(QuietUses))]
    public async Task AProductionAssembly_UsingWhatNeedsNoGrant_IsNotReported(string declarations)
    {
        Assert.Empty(await RunAsync(declarations, Consumer));
    }

    [Theory]
    [MemberData(nameof(NonProductionConsumers))]
    public async Task ANonProductionAssembly_UsingAProductionInternal_IsNotReported(string consumer)
    {
        Assert.Empty(await RunAsync("static class C { static void M() => new Open().Secret(); }", consumer));
    }

    [Fact]
    public async Task APublicMemberOfAnInternalType_IsReported()
    {
        ImmutableArray<Diagnostic> diagnostics = await RunAsync("static class C { static void M(object o) => ((Hidden)o).Run(); }", Consumer);

        Assert.Contains("Denice.Producer.Hidden.Run()", Subjects(diagnostics));
    }

    [Fact]
    public async Task TheMessage_NamesTheUsingAssemblyTheSymbolAndItsAssembly()
    {
        Diagnostic diagnostic = Assert.Single(await RunAsync("static class C { static void M() => Open.StaticSecret(); }", Consumer));

        Assert.Equal(
            "'Denice.Consumer' uses 'Denice.Producer.Open.StaticSecret()', which is internal to the production assembly 'Denice.Producer'; production assemblies must not use each other's internals",
            diagnostic.Message());
    }

    [Fact]
    public async Task ACallInAChain_IsReportedAtTheCalledMembersName()
    {
        const string declarations = "static class C { static void M() => new Open()\n    .Secret(); }";

        Diagnostic diagnostic = Assert.Single(await RunAsync(declarations, Consumer));

        Assert.Equal("Secret", AnalyzerRunner.SpanText(Prelude + declarations + Postlude, diagnostic));
    }

    [Fact]
    public async Task WithoutTheCategoriesFile_NothingIsReported()
    {
        ImmutableArray<Diagnostic> diagnostics = await AnalyzerRunner.RunWithReferenceAsync<NoInternalsAcrossProductionAssembliesAnalyzer>(
            Prelude + "static class C { static void M() => new Open().Secret(); }" + Postlude,
            Consumer,
            ProducerSource,
            Producer);

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task AnInternalOfANonProductionAssembly_IsNotReported()
    {
        const string helperSource = """
            using System.Runtime.CompilerServices;
            [assembly: InternalsVisibleTo("Denice.Consumer")]
            namespace Denice.Producer.Helpers { internal static class Helper { internal static void Help() { } } }
            """;

        ImmutableArray<Diagnostic> diagnostics = await AnalyzerRunner.RunWithReferenceAsync<NoInternalsAcrossProductionAssembliesAnalyzer>(
            "namespace Denice.Consumer { static class C { static void M() => Denice.Producer.Helpers.Helper.Help(); } }",
            Consumer,
            helperSource,
            TestProducer,
            CategoriesFile());

        Assert.Empty(diagnostics);
    }

    private static async Task<ImmutableArray<Diagnostic>> RunAsync(string declarations, string consumer)
    {
        return await AnalyzerRunner.RunWithReferenceAsync<NoInternalsAcrossProductionAssembliesAnalyzer>(
            Prelude + declarations + Postlude,
            consumer,
            ProducerSource,
            Producer,
            CategoriesFile()).ConfigureAwait(false);
    }

    private static ImmutableArray<AdditionalText> CategoriesFile()
    {
        return ImmutableArray.Create<AdditionalText>(new InMemoryText("/repo/eng/obj/" + BinaryCategories.FileName, Yaml));
    }

    // The subject each diagnostic names: the text between "uses '" and "', which is internal", spelled here in the test
    // layer, never read back off the analyzer.
    private static string[] Subjects(ImmutableArray<Diagnostic> diagnostics)
    {
        const string before = " uses '";
        const string after = "', which is internal";
        return diagnostics
            .Select(diagnostic => diagnostic.Message())
            .Select(message =>
            {
                int start = message.IndexOf(before, StringComparison.Ordinal) + before.Length;
                return message.Substring(start, message.IndexOf(after, StringComparison.Ordinal) - start);
            })
            .OrderBy(subject => subject, StringComparer.Ordinal)
            .ToArray();
    }
}
