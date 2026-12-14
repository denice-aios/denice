// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0110 and <c>[Owned]</c>: a field assigned an <c>[Owned]</c> parameter's object (directly or through a local) is owned
/// by its type as a field assigned a created object is: the type must be disposable and its Dispose method must dispose
/// the field. A field from an unmarked parameter is not owned, as CA2213 and CA1001 decide.
/// </summary>
public class DisposeOwnedFieldsAnalyzerMarkTests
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
    public async Task AFieldFromAnOwnedParameter_DisposedInDispose_IsNotReported()
    {
        const string code = "class C : IDisposable { readonly A _a; C([Owned] A a) { _a = a; } public void Dispose() { _a.Dispose(); } }";

        Assert.Empty(await RunAsync(code));
    }

    [Theory]
    [InlineData("_a = a;")]
    [InlineData("var kept = a; _a = kept;")]
    public async Task AFieldFromAnOwnedParameter_NotDisposed_IsReported_NamingTheFieldAndTheParameter(string assignment)
    {
        string code = "class C : IDisposable { readonly A _a; C([Owned] A a) { " + assignment + " } public void Dispose() { } }";

        Diagnostic diagnostic = Assert.Single(await RunAsync(code));

        AssertAt(code, diagnostic, "_a");
        Assert.Equal(
            "'C' owns field '_a', which holds what [Owned] parameter 'a' was given, but never disposes it. Change the Dispose method on 'C' to call Close or Dispose on this field.",
            diagnostic.Message());
    }

    [Fact]
    public async Task AFieldFromAnOwnedParameter_InATypeThatIsNotDisposable_IsReported()
    {
        const string code = "class C { readonly A _a; C([Owned] A a) { _a = a; } }";

        Diagnostic diagnostic = Assert.Single(await RunAsync(code));

        AssertAt(code, diagnostic, "_a");
        Assert.Equal(
            "Type 'C' owns field '_a', which holds what [Owned] parameter 'a' was given, but is not disposable. Make 'C' disposable and dispose the field.",
            diagnostic.Message());
    }

    [Theory]
    [InlineData("class C : IDisposable { readonly A _a; C(A a) { _a = a; } public void Dispose() { } }")]
    [InlineData("class C { readonly A _a; C(A a) { _a = a; } }")]
    public async Task AFieldFromAnUnmarkedParameter_IsUnchanged(string code)
    {
        (IReadOnlyList<string> theirs, IReadOnlyList<string> ours) = await DisposeOwnedObjectsRunner.CompareFieldsAsync(Types + code);

        Assert.Empty(theirs);
        Assert.Empty(ours);
    }

    [Fact]
    public async Task AFieldFromABorrowedTransferTypeParameter_IsNotOwned()
    {
        // Unmarked, a Stream constructor parameter's object kept in a field is owned (CA2213); [Borrowed] says it is not.
        const string code = "class C : IDisposable { readonly Stream _s; C([Borrowed] Stream s) { _s = s; } public void Dispose() { } }";

        Assert.Empty(await RunAsync(code));
    }

    [Fact]
    public async Task AnOwnedParameterKeptInAField_IsPassedOn_ForDn0109()
    {
        const string code = "class C : IDisposable { readonly A _a; C([Owned] A a) { _a = a; } public void Dispose() { _a.Dispose(); } }";

        Assert.Empty(await DisposeOwnedObjectsRunner.RunAsync(new DisposeOwnedObjectsAnalyzer(), Types + code));
    }

    private static async Task<ImmutableArray<Diagnostic>> RunAsync(string code) =>
        await DisposeOwnedObjectsRunner.RunAsync(new DisposeOwnedFieldsAnalyzer(), Types + code).ConfigureAwait(false);

    private static void AssertAt(string code, Diagnostic diagnostic, string text)
    {
        diagnostic.AssertReported(DisposeOwnedFieldsAnalyzer.DiagnosticId);
        Microsoft.CodeAnalysis.Text.TextSpan span = diagnostic.Location.SourceSpan;
        Assert.Equal(text, (Types + code).Substring(span.Start, span.Length));
    }
}
