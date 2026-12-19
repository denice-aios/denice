// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

public class NoClassInAbstractionsAnalyzerPositiveTests
{
    [Fact]
    public async Task PlainClassInAbstractions_IsReported()
    {
        const string source = """
            namespace Sample.Abstractions
            {
                public class Widget
                {
                }
            }
            """;

        ImmutableArray<Diagnostic> diagnostics = await AnalyzerRunner.RunAsync<NoClassInAbstractionsAnalyzer>(source);

        Diagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal("DN0001", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal("Widget", AnalyzerRunner.SpanText(source, diagnostic));
    }

    [Fact]
    public async Task PlainClassInContractsSubNamespace_IsReported()
    {
        const string source = """
            namespace Sample.Abstractions.Contracts
            {
                public class Widget
                {
                }
            }
            """;

        ImmutableArray<Diagnostic> diagnostics = await AnalyzerRunner.RunAsync<NoClassInAbstractionsAnalyzer>(source);

        Diagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal("DN0001", diagnostic.Id);
        Assert.Equal("Widget", AnalyzerRunner.SpanText(source, diagnostic));
    }

    [Fact]
    public async Task PlainClassDeepUnderAbstractions_IsReported()
    {
        const string source = """
            namespace Sample.Abstractions.Foo.Bar
            {
                public class Widget
                {
                }
            }
            """;

        ImmutableArray<Diagnostic> diagnostics = await AnalyzerRunner.RunAsync<NoClassInAbstractionsAnalyzer>(source);

        Diagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal("DN0001", diagnostic.Id);
        Assert.Equal("Widget", AnalyzerRunner.SpanText(source, diagnostic));
    }

    [Fact]
    public async Task StaticClassInAbstractions_IsReported()
    {
        const string source = """
            namespace Sample.Abstractions
            {
                public static class Helpers
                {
                }
            }
            """;

        Assert.Single(await AnalyzerRunner.RunAsync<NoClassInAbstractionsAnalyzer>(source));
    }
}
