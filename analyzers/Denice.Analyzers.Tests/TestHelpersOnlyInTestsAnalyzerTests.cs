// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

public class TestHelpersOnlyInTestsAnalyzerTests
{
    private const string TestHelpersSource = """
        namespace Denice.TestHelpers
        {
            public sealed class TestLayer
            {
            }

            public static class TestLookup
            {
                public static TestLayer Begin() => new();
            }
        }
        """;

    private const string UseTestLookupSource = """
        using Denice.TestHelpers;

        public class Sample
        {
            public object Build() => TestLookup.Begin();
        }
        """;

    [Fact]
    public async Task TestHelpersType_UsedFromShippingAssembly_IsReported()
    {
        ImmutableArray<Diagnostic> diagnostics =
            await AnalyzerRunner.RunWithReferenceAsync<TestHelpersOnlyInTestsAnalyzer>(
                UseTestLookupSource, "Denice.Engine", TestHelpersSource, "Denice.TestHelpers");

        Diagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal("DN0018", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
    }

    [Theory]
    [InlineData("Denice.CrossPlatform.Linux")]
    [InlineData("Denice.CrossPlatform")]
    [InlineData("Denice.Engine")]
    public async Task TestProcess_UsedFromShippingAssembly_IsReported(string assembly)
    {
        // The test-only process owner can never become a product process launcher: no shipping assembly may reach it.
        const string testProcess = """
            namespace Denice.TestHelpers
            {
                public interface ITestProcess { }

                public sealed class TestProcess : ITestProcess
                {
                    private TestProcess() { }

                    public static ITestProcess Start(string executable) => new TestProcess();
                }
            }
            """;
        const string use = """
            public class Sample
            {
                public object Launch() => Denice.TestHelpers.TestProcess.Start("denice-speech");
            }
            """;

        Diagnostic diagnostic = Assert.Single(
            await AnalyzerRunner.RunWithReferenceAsync<TestHelpersOnlyInTestsAnalyzer>(use, assembly, testProcess, "Denice.TestHelpers"));
        Assert.Equal("DN0018", diagnostic.Id);
        Assert.Contains("TestProcess", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), System.StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestHelpersType_UsedFromTestAssembly_IsNotReported()
    {
        Assert.Empty(await AnalyzerRunner.RunWithReferenceAsync<TestHelpersOnlyInTestsAnalyzer>(
            UseTestLookupSource, "Denice.Tests", TestHelpersSource, "Denice.TestHelpers"));
    }

    [Fact]
    public async Task TestHelpersType_UsedFromTestHelpersItself_IsNotReported()
    {
        // The helpers assembly references its own types freely; the rule only stops shipping code reaching them.
        Assert.Empty(await AnalyzerRunner.RunWithReferenceAsync<TestHelpersOnlyInTestsAnalyzer>(
            UseTestLookupSource, "Denice.TestHelpers", TestHelpersSource, "Denice.TestHelpers"));
    }
}
