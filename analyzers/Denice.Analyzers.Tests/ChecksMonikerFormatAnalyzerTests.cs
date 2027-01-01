// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0124 (checks-moniker-format): every <c>[Checks("…")]</c> names a requirement by a moniker of the valid format,
/// eng/work/workitem.py's <c>MONIKER</c>: lower-case letters, digits and hyphens ending in <c>-r</c> and a number. The
/// attribute lives in a referenced assembly named Denice.TestHelpers, as it does in reality, so only the real attribute is
/// judged, and a test without it is never reported.
/// </summary>
public class ChecksMonikerFormatAnalyzerTests
{
    // A stand-in for Denice.TestHelpers.ChecksAttribute, compiled into an assembly of that name.
    private const string TestHelpers = """
        namespace Denice.TestHelpers
        {
            [System.AttributeUsage(System.AttributeTargets.Method, AllowMultiple = true)]
            public sealed class ChecksAttribute : System.Attribute
            {
                public ChecksAttribute(string moniker) => Moniker = moniker;

                public string Moniker { get; }
            }
        }
        """;

    [Theory]
    [InlineData("Tabs_R3")]
    [InlineData("TABS-R3")]
    [InlineData("tabs")]
    [InlineData("tabs-r")]
    [InlineData("tabs-3")]
    [InlineData("-r3")]
    [InlineData("tabs--r3")]
    [InlineData("tabs-r3 ")]
    [InlineData("tabs-r3-")]
    [InlineData("tabs-r3\\n")]
    [InlineData("tabs-rthree")]
    [InlineData("")]
    public async Task AMonikerOfAnotherFormat_IsReported(string moniker)
    {
        ArgumentNullException.ThrowIfNull(moniker);
        string source = Test($"[Denice.TestHelpers.Checks(\"{moniker}\")]");

        Diagnostic diagnostic = Assert.Single(await RunAsync(source));

        Assert.Equal("DN0124", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal($"Denice.TestHelpers.Checks(\"{moniker}\")", AnalyzerRunner.SpanText(source, diagnostic));
        string expected = $"\"{moniker.Replace("\\n", "\n", StringComparison.Ordinal)}\" is not a valid moniker. Use lower-case letters, digits and hyphens ending in -r<number>, e.g. tabs-r3.";
        Assert.Equal(expected, diagnostic.GetMessage(CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("tabs-r3")]
    [InlineData("a-r1")]
    [InlineData("release-tracking-r12")]
    [InlineData("x9-0a-r0")]
    public async Task AMonikerOfTheValidFormat_IsNotReported(string moniker)
    {
        Assert.Empty(await RunAsync(Test($"[Denice.TestHelpers.Checks(\"{moniker}\")]")));
    }

    [Fact]
    public async Task EachChecksOfATestIsJudgedOnItsOwn()
    {
        string source = Test("""[Denice.TestHelpers.Checks("tabs-r3"), Denice.TestHelpers.Checks("tabs_r4"), Denice.TestHelpers.Checks(Monikers.Restore)]""");

        Diagnostic diagnostic = Assert.Single(await RunAsync(source));

        Assert.Equal("Denice.TestHelpers.Checks(\"tabs_r4\")", AnalyzerRunner.SpanText(source, diagnostic));
    }

    [Fact]
    public async Task AConstantIsJudgedByItsValue()
    {
        string source = Test("[Denice.TestHelpers.Checks(Monikers.Wrong)]");

        Diagnostic diagnostic = Assert.Single(await RunAsync(source));

        Assert.Contains("\"Restore-R1\"", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANullMonikerIsReported()
    {
        Diagnostic diagnostic = Assert.Single(await RunAsync(Test("[Denice.TestHelpers.Checks(null)]")));

        Assert.Equal("DN0124", diagnostic.Id);
    }

    [Fact]
    public async Task ATestWithoutChecks_IsNotReported()
    {
        Assert.Empty(await RunAsync(Test(string.Empty)));
    }

    [Fact]
    public async Task AnotherChecksAttribute_IsNotReported()
    {
        // The same name in the test assembly itself is not Denice.TestHelpers' attribute.
        const string source = """
            namespace Denice.TestHelpers
            {
                [System.AttributeUsage(System.AttributeTargets.Method, AllowMultiple = true)]
                public sealed class ChecksAttribute : System.Attribute
                {
                    public ChecksAttribute(string moniker) => Moniker = moniker;

                    public string Moniker { get; }
                }
            }

            namespace App
            {
                public sealed class Tests
                {
                    [Denice.TestHelpers.Checks("Not A Moniker")]
                    public void Test() { }
                }
            }
            """;

        Assert.Empty(await AnalyzerRunner.RunAsync<ChecksMonikerFormatAnalyzer>(source, "Denice.Tests"));
    }

    [Fact]
    public async Task AnAssemblyOutsideTheTestSystem_IsNotJudged()
    {
        Assert.Empty(await AnalyzerRunner.RunWithReferenceAsync<ChecksMonikerFormatAnalyzer>(
            Test("[Denice.TestHelpers.Checks(\"Not A Moniker\")]"), "Denice.Engine", TestHelpers, "Denice.TestHelpers"));
    }

    [Fact]
    public void ThePatternIsTheWorkValidatorsMoniker()
    {
        string workItem = File.ReadAllText(Path.Combine(RepositoryFiles.FindRepositoryRoot(), "eng", "work", "workitem.py"));

        // A Windows checkout ends the file's lines with \r\n, and $ in multiline mode matches only before \n.
        Match moniker = Regex.Match(workItem, "^MONIKER = re\\.compile\\(r\"(?<pattern>[^\"]+)\"\\)\\r?$", RegexOptions.Multiline, TimeSpan.FromSeconds(1));

        Assert.True(moniker.Success, "eng/work/workitem.py no longer defines MONIKER = re.compile(r\"...\")");
        Assert.Equal(ChecksMonikerFormatAnalyzer.MonikerPattern, moniker.Groups["pattern"].Value);
    }

    // A test class whose one test carries the given attributes, with constants a [Checks] can name.
    private static string Test(string attributes) => $$"""
        namespace App
        {
            public static class Monikers
            {
                public const string Restore = "restore-r1";
                public const string Wrong = "Restore-R1";
            }

            public sealed class Tests
            {
                {{attributes}}
                public void Test() { }
            }
        }
        """;

    private static Task<ImmutableArray<Diagnostic>> RunAsync(string source) =>
        AnalyzerRunner.RunWithReferenceAsync<ChecksMonikerFormatAnalyzer>(source, "Denice.Tests", TestHelpers, "Denice.TestHelpers");
}
