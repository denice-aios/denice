// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0110 with no marks reports what CA2213 and CA1001 report: each case runs the real CA2213 and CA1001 and DN0110 over
/// the same source with the same options and asserts the same reports, by location and message. Each case covers one
/// behaviour listed in DisposeOwnedObjectsAnalyzer.md and states how many reports CA2213 and CA1001 make there.
/// </summary>
public class DisposeOwnedFieldsAnalyzerEquivalenceTests
{
    private const string Types = """
        using System;
        using System.IO;
        using System.Threading.Tasks;

        internal class A : IDisposable
        {
            public void Dispose()
            {
            }
        }

        internal interface ISink
        {
            void Take(A a);
        }

        """;

    /// <summary>Gets the cases: name, options, how many reports CA2213 and CA1001 make, and the code after the shared types.</summary>
    public static TheoryData<string, string, int, string> Cases { get; } = new()
    {
        { "created in constructor, disposed", string.Empty, 0, "class C : IDisposable { readonly A _a; C() { _a = new A(); } public void Dispose() { _a.Dispose(); } }" },
        { "created in constructor, not disposed", string.Empty, 1, "class C : IDisposable { readonly A _a; C() { _a = new A(); } public void Dispose() { } }" },
        { "created in a method, not disposed", string.Empty, 1, "class C : IDisposable { A _a; void Open() { _a = new A(); } public void Dispose() { } }" },
        { "created through a local, not disposed", string.Empty, 1, "class C : IDisposable { A _a; C() { var a = new A(); _a = a; } public void Dispose() { } }" },
        { "initializer, not disposed", string.Empty, 1, "class C : IDisposable { readonly A _a = new A(); public void Dispose() { } }" },
        { "null initializer, not disposed", string.Empty, 1, "class C : IDisposable { A _a = null; public void Dispose() { } }" },
        { "initializer, conditional dispose", string.Empty, 0, "class C : IDisposable { A _a = new A(); public void Dispose() { _a?.Dispose(); } }" },
        { "disposed on some paths", string.Empty, 0, "class C : IDisposable { A _a = new A(); bool _f; public void Dispose() { if (_f) { _a.Dispose(); } } }" },
        { "disposed in Dispose(bool)", string.Empty, 0, "class C : IDisposable { A _a = new A(); public void Dispose() { Dispose(true); } protected virtual void Dispose(bool disposing) { if (disposing) { _a.Dispose(); } } }" },
        { "disposed in a helper", string.Empty, 0, "class C : IDisposable { A _a = new A(); public void Dispose() { Release(); } void Release() { _a.Dispose(); } }" },
        { "handed to a method not followed", string.Empty, 1, "class C : IDisposable { A _a = new A(); ISink _sink; public void Dispose() { _sink.Take(_a); } }" },
        { "stored elsewhere in Dispose", string.Empty, 1, "class C : IDisposable { A _a = new A(); public static A Last; public void Dispose() { Last = _a; } }" },
        { "Close", string.Empty, 0, "class C : IDisposable { StreamReader _r = new StreamReader(\"x\"); public void Dispose() { _r.Close(); } }" },
        { "async dispose", string.Empty, 0, "class C : IAsyncDisposable { A _a = new A(); public ValueTask DisposeAsync() { _a.Dispose(); return default; } }" },
        { "never-dispose field type", string.Empty, 0, "class C : IDisposable { readonly MemoryStream _m = new MemoryStream(); public void Dispose() { } }" },
        { "transfer-type constructor parameter", string.Empty, 1, "class C : IDisposable { readonly Stream _s; C(Stream s) { _s = s; } public void Dispose() { } }" },
        { "other constructor parameter", string.Empty, 0, "class C : IDisposable { readonly A _a; C(A a) { _a = a; } public void Dispose() { } }" },
        { "returned by a call", string.Empty, 1, "class C : IDisposable { readonly A _a; C() { _a = Make(); } static A Make() => new A(); public void Dispose() { } }" },
        { "static field", string.Empty, 0, "class C : IDisposable { static A s_a = new A(); public void Dispose() { } }" },
        { "not disposable, created in constructor", string.Empty, 1, "class C { readonly A _a; C() { _a = new A(); } }" },
        { "not disposable, initializer", string.Empty, 1, "class C { readonly A _b = new A(); readonly A _a = new A(); }" },
        { "not disposable, from a parameter", string.Empty, 0, "class C { readonly A _a; C(A a) { _a = a; } }" },
        { "not disposable, from a call", string.Empty, 0, "class C { readonly A _a; C() { _a = Make(); } static A Make() => new A(); }" },
        { "interprocedural off", "interprocedural_analysis_kind=None", 1, "class C : IDisposable { A _a = new A(); public void Dispose() { Release(); } void Release() { _a.Dispose(); } }" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Dn0110_ReportsWhatCa2213AndCa1001Report(string name, string options, int theirReports, string code)
    {
        (IReadOnlyList<string> theirs, IReadOnlyList<string> ours) = await DisposeOwnedObjectsRunner.CompareFieldsAsync(Types + code, options);

        Assert.True(theirs.Count == theirReports, $"{name}: CA2213 and CA1001 reported {theirs.Count}, the case expects {theirReports}");
        Assert.Equal(theirs, ours);
    }
}
