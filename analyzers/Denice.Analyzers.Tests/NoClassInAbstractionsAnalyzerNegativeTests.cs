// Copyright (c) Denice.ai. All rights reserved.

using System.Threading.Tasks;
using Denice.Analyzers;
using Xunit;

namespace Denice.Analyzers.Tests;

public class NoClassInAbstractionsAnalyzerNegativeTests
{
    [Fact]
    public async Task InterfaceInAbstractions_IsNotReported()
    {
        const string source = """
            namespace Sample.Abstractions
            {
                public interface IWidget
                {
                }
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<NoClassInAbstractionsAnalyzer>(source));
    }

    [Fact]
    public async Task EnumInAbstractions_IsNotReported()
    {
        const string source = """
            namespace Sample.Abstractions
            {
                public enum Color
                {
                    Red,
                }
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<NoClassInAbstractionsAnalyzer>(source));
    }

    [Fact]
    public async Task RecordInAbstractions_IsNotReported()
    {
        const string source = """
            namespace Sample.Abstractions
            {
                public record Point(int X, int Y);
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<NoClassInAbstractionsAnalyzer>(source));
    }

    [Fact]
    public async Task DelegateInAbstractions_IsNotReported()
    {
        const string source = """
            namespace Sample.Abstractions
            {
                public delegate void Handler();
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<NoClassInAbstractionsAnalyzer>(source));
    }

    [Fact]
    public async Task StructInAbstractions_IsNotReported()
    {
        const string source = """
            namespace Sample.Abstractions
            {
                public struct Size
                {
                    public int Width;
                }
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<NoClassInAbstractionsAnalyzer>(source));
    }

    [Fact]
    public async Task ClassInSimilarlyNamedNamespace_IsNotReported()
    {
        const string source = """
            namespace Sample.AbstractionsHelper
            {
                public class Widget
                {
                }
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<NoClassInAbstractionsAnalyzer>(source));
    }

    [Fact]
    public async Task ClassInUnrelatedNamespace_IsNotReported()
    {
        const string source = """
            namespace Sample.Services
            {
                public class Widget
                {
                }
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<NoClassInAbstractionsAnalyzer>(source));
    }

    [Fact]
    public async Task AbstractClassInAbstractions_IsNotReported()
    {
        const string source = """
            namespace Sample.Abstractions
            {
                public abstract class Widget
                {
                }
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<NoClassInAbstractionsAnalyzer>(source));
    }

    [Fact]
    public async Task AttributeInAbstractions_IsNotReported()
    {
        const string source = """
            namespace Sample.Abstractions
            {
                [System.AttributeUsage(System.AttributeTargets.Parameter)]
                public sealed class MarkAttribute : System.Attribute
                {
                }
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<NoClassInAbstractionsAnalyzer>(source));
    }
}
