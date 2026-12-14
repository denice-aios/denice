// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0109's marks, <c>[Owned]</c> and <c>[Borrowed]</c> from <c>Denice.Abstractions.Ownership</c>: an argument passed to an
/// <c>[Owned]</c> parameter leaves the caller, even when the callee's body is followed; one passed to a <c>[Borrowed]</c>
/// parameter stays with the caller; a method must dispose an <c>[Owned]</c> parameter or pass it on, and must not dispose a
/// <c>[Borrowed]</c> one or hand it to an <c>[Owned]</c> parameter. Everything a mark does not touch is reported as CA2000
/// reports it.
/// </summary>
public class DisposeOwnedObjectsAnalyzerMarkTests
{
    private const string Types = """
        using System;
        using System.IO;
        using Denice.Abstractions.Ownership;

        internal sealed class A : IDisposable
        {
            public void Dispose()
            {
            }
        }

        """;

    [Fact]
    public async Task AnArgumentToAnOwnedParameter_LeavesTheCaller_EvenWhenTheCalleeIsFollowed()
    {
        const string code = "class C { void M() { var a = new A(); Take(a); } static void Take([Owned] IDisposable owned) => owned.Dispose(); }";

        Assert.Empty(await RunAsync(code));
    }

    [Fact]
    public async Task AnArgumentToAnOwnedParameter_LeavesTheCaller_WhenTheCalleeKeepsIt()
    {
        const string code = "class C { IDisposable _kept; void M() { var a = new A(); Take(a); } void Take([Owned] IDisposable owned) => _kept = owned; }";

        Assert.Empty(await RunAsync(code));
    }

    [Fact]
    public async Task AnOwnedParameterNeverDisposed_IsReported_AtTheParameter_AndNotAtTheCaller()
    {
        const string code = "class C { void M() { var a = new A(); Take(a); } protected virtual void Take([Owned] IDisposable owned) { } }";

        Diagnostic diagnostic = Assert.Single(await RunAsync(code));

        AssertAt(code, diagnostic, "owned");
        Assert.StartsWith("Parameter 'owned' is marked [Owned]", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnOwnedParameterDisposedOnSomePaths_IsReported()
    {
        const string code = "class C { void M([Owned] IDisposable owned, bool f) { if (f) { owned.Dispose(); } } }";

        AssertAt(code, Assert.Single(await RunAsync(code)), "owned");
    }

    [Theory]
    [InlineData("owned.Dispose();")]
    [InlineData("using (owned) { }")]
    [InlineData("Pass(owned);")]
    [InlineData("_kept = owned;")]
    public async Task AnOwnedParameterDisposedOrPassedOn_IsNotReported(string use)
    {
        string code = "class C { IDisposable _kept; void M([Owned] IDisposable owned) { " + use + " } protected virtual void Pass([Owned] IDisposable next) => next.Dispose(); }";

        Assert.Empty(await RunAsync(code));
    }

    [Fact]
    public async Task AnOwnedParameterReturned_IsNotReported()
    {
        const string code = "class C { IDisposable M([Owned] IDisposable owned) { return owned; } }";

        Assert.Empty(await RunAsync(code));
    }

    [Fact]
    public async Task AnArgumentToABorrowedParameter_StaysWithTheCaller_SoTheCalleesDisposeDoesNotCount()
    {
        const string code = "class C { void M() { var a = new A(); Look(a); } static void Look([Borrowed] IDisposable borrowed) { borrowed.GetHashCode(); } }";

        AssertAt(code, Assert.Single(await RunAsync(code)), "new A()");
    }

    [Fact]
    public async Task ATransferTypeToABorrowedConstructorParameter_StaysWithTheCaller()
    {
        const string code = """
            class W : IDisposable { private readonly Stream _s; public W([Borrowed] Stream s) { _s = s; } public void Dispose() { } }
            class C { void M() { using var w = new W(File.OpenRead("x")); } }
            """;

        AssertAt(code, Assert.Single(await RunAsync(code)), "File.OpenRead(\"x\")");
    }

    [Fact]
    public async Task AnArgumentToABorrowedParameter_DisposedByTheCaller_IsNotReported()
    {
        const string code = "class C { void M() { var a = new A(); Look(a); a.Dispose(); } static void Look([Borrowed] IDisposable borrowed) { } }";

        Assert.Empty(await RunAsync(code));
    }

    [Theory]
    [InlineData("borrowed.Dispose();", "borrowed.Dispose()")]
    [InlineData("using (borrowed) { }", "borrowed")]
    [InlineData("Pass(borrowed);", "borrowed")]
    [InlineData("Helper(borrowed);", "Helper(borrowed)")]
    public async Task ABorrowedParameterDisposed_IsReported_WhereItIsDisposed(string use, string at)
    {
        string code = "class C { void M([Borrowed] IDisposable borrowed) { " + use + " } protected virtual void Pass([Owned] IDisposable next) => next.Dispose(); static void Helper(IDisposable d) => d.Dispose(); }";

        Diagnostic diagnostic = Assert.Single(await RunAsync(code));

        AssertAt(code, diagnostic, at);
        Assert.StartsWith("Parameter 'borrowed' is marked [Borrowed]", diagnostic.Message(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABorrowedParameterKeptOrUsed_IsNotReported()
    {
        const string code = "class C { IDisposable _kept; void M([Borrowed] IDisposable borrowed) { _kept = borrowed; borrowed.GetHashCode(); } }";

        Assert.Empty(await RunAsync(code));
    }

    [Fact]
    public async Task AMark_ChangesOnlyItsOwnSpot()
    {
        // Take's first parameter is marked; its second is not, and Use has no marks: those spots report as CA2000 does.
        const string code = """
            class C
            {
                void M()
                {
                    var a = new A();
                    var b = new A();
                    var c = new A();
                    Take(a, b);
                    Use(c);
                }

                protected virtual void Take([Owned] IDisposable owned, IDisposable plain) => owned.Dispose();

                protected virtual void Use(IDisposable plain) { }
            }
            """;

        (IReadOnlyList<string> ca2000, IReadOnlyList<string> dn0109) = await DisposeOwnedObjectsRunner.CompareAsync(Types + code);

        Assert.Equal(3, ca2000.Count);
        Assert.Equal(ca2000.Where(key => !key.StartsWith(LineOf(code, "var a"), StringComparison.Ordinal)), dn0109);
    }

    private static async Task<ImmutableArray<Diagnostic>> RunAsync(string code) =>
        await DisposeOwnedObjectsRunner.RunAsync(new DisposeOwnedObjectsAnalyzer(), Types + code).ConfigureAwait(false);

    private static void AssertAt(string code, Diagnostic diagnostic, string text)
    {
        diagnostic.AssertReported(DisposeOwnedObjectsAnalyzer.DiagnosticId);
        Microsoft.CodeAnalysis.Text.TextSpan span = diagnostic.Location.SourceSpan;
        Assert.Equal(text, (Types + code).Substring(span.Start, span.Length));
    }

    private static string LineOf(string code, string text)
    {
        string[] lines = (Types + code).Split('\n');
        int line = Array.FindIndex(lines, candidate => candidate.Contains(text, StringComparison.Ordinal));
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{line},");
    }
}
