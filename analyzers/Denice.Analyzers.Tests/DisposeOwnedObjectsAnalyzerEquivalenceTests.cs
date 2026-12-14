// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0109 with no marks reports what CA2000 reports: each case runs the real CA2000 and DN0109 over the same source with
/// the same options and asserts the same reports, by location and message. Each case covers one CA2000 behaviour listed
/// in DisposeOwnedObjectsAnalyzer.md and states how many reports CA2000 makes there, so a case that stopped exercising its
/// behaviour fails.
/// </summary>
public class DisposeOwnedObjectsAnalyzerEquivalenceTests
{
    private const string AllPaths = "dispose_analysis_kind=AllPaths";

    private const string Types = """
        using System;
        using System.Collections.Generic;
        using System.IO;
        using System.Threading;
        using System.Threading.Tasks;

        internal class A : IDisposable
        {
            public void Dispose()
            {
            }
        }

        internal sealed class Closable : IDisposable
        {
            public void Close()
            {
            }

            public void Dispose()
            {
            }
        }

        internal sealed class AsyncA : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => default;
        }

        internal sealed class MyStream : MemoryStream
        {
        }

        internal interface IMaker
        {
            void Make(out A made);

            bool TryMake(out A made);

            void Use(A used);

            void Work();
        }

        """;

    /// <summary>Gets the cases: name, options, how many reports CA2000 makes, and the code after the shared types.</summary>
    public static TheoryData<string, string, int, string> Cases { get; } = new()
    {
        { "creation not disposed", string.Empty, 1, "class C { void M() { var a = new A(); } }" },
        { "Dispose call", string.Empty, 0, "class C { void M() { var a = new A(); a.Dispose(); } }" },
        { "using statement", string.Empty, 0, "class C { void M() { using (var a = new A()) { } } }" },
        { "using declaration", string.Empty, 0, "class C { void M() { using var a = new A(); } }" },
        { "await using", string.Empty, 0, "class C { async Task M() { await using var a = new AsyncA(); } }" },
        { "async disposable not disposed", string.Empty, 1, "class C { void M() { var a = new AsyncA(); } }" },
        { "DisposeAsync call", string.Empty, 0, "class C { async Task M() { var a = new AsyncA(); await a.DisposeAsync(); } }" },
        { "Close call", string.Empty, 0, "class C { void M() { var c = new Closable(); c.Close(); } }" },
        { "disposed on some paths", string.Empty, 1, "class C { void M(bool f) { var a = new A(); if (f) { a.Dispose(); } } }" },
        { "null check before dispose", string.Empty, 0, "class C { void M(bool f) { A a = f ? new A() : null; if (a != null) { a.Dispose(); } } }" },
        { "conditional access dispose", string.Empty, 0, "class C { void M(bool f) { A a = f ? new A() : null; a?.Dispose(); } }" },
        { "disposed only in a catch", string.Empty, 1, "class C { void M(IMaker m) { A a = null; try { a = new A(); m.Work(); } catch (Exception) { a?.Dispose(); } } }" },
        { "static Open method creates", string.Empty, 1, "class C { void M() { var s = File.OpenRead(\"x\"); } }" },
        { "followed method creates and returns", string.Empty, 1, "class C { void M() { var a = Make(); } static A Make() => new A(); }" },
        { "out argument of a call not followed", string.Empty, 1, "class C { void M(IMaker m) { m.Make(out var a); } }" },
        { "Try pattern false path", string.Empty, 0, "class C { void M(IMaker m) { if (m.TryMake(out var a)) { a.Dispose(); } } }" },
        { "TryGet last out argument", string.Empty, 0, "class C { void M(Dictionary<int, A> d) { d.TryGetValue(1, out var a); } }" },
        { "never-dispose types", string.Empty, 0, "class C { void M() { var m = new MemoryStream(); var r = new StringReader(\"\"); var t = Task.Run(() => { }); } }" },
        { "type derived from MemoryStream", string.Empty, 1, "class C { void M() { var s = new MyStream(); } }" },
        { "returned", string.Empty, 0, "class C { A M() { var a = new A(); return a; } }" },
        { "stored in field, property, array", string.Empty, 0, "class C { A _a; A P { get; set; } A[] _all = new A[1]; void M() { _a = new A(); P = new A(); _all[0] = new A(); var x = new[] { new A() }; } }" },
        { "added to a collection", string.Empty, 0, "class C { void M(List<A> all) { all.Add(new A()); } }" },
        { "Interlocked exchange into field", string.Empty, 0, "class C { A _a; void M() { var a = new A(); Interlocked.Exchange(ref _a, a)?.Dispose(); } }" },
        { "out and ref parameters", string.Empty, 0, "class C { void M(out A a, ref A b) { a = new A(); b = new A(); } }" },
        { "argument to a call not followed", string.Empty, 1, "class C { void M(IMaker m) { var a = new A(); m.Use(a); } }" },
        { "tuple returned", string.Empty, 0, "class C { (A, int) M() { var a = new A(); return (a, 1); } }" },
        { "tuple element not disposed", string.Empty, 1, "class C { void M() { var t = (new A(), 1); } }" },
        { "async method returns", string.Empty, 0, "class C { async Task<A> M() { var a = new A(); await Task.Yield(); return a; } }" },
        { "Task.FromResult returned", string.Empty, 0, "class C { Task<A> M() => Task.FromResult(new A()); }" },
        { "transfer type into constructor", string.Empty, 0, "class C { void M() { using var r = new StreamReader(File.OpenRead(\"x\")); } }" },
        { "other type into constructor", string.Empty, 1, "class C { void M() { using var h = new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler()); } }" },
        { "transfer at constructor option", "dispose_ownership_transfer_at_constructor=true", 0, "class C { void M() { using var h = new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler()); } }" },
        { "transfer at method call option", "dispose_ownership_transfer_at_method_call=true", 0, "class C { void M(IMaker m) { var a = new A(); m.Use(a); } }" },
        { "transfer type into static Create", string.Empty, 0, "class C { void M() { using var x = System.Xml.XmlReader.Create(File.OpenRead(\"x\")); } }" },
        { "transfer-type constructor parameter", string.Empty, 0, "class C { readonly int _n; C(Stream s) { _n = 1; } }" },
        { "exception paths, default", string.Empty, 0, "class C { void M(IMaker m) { var a = new A(); m.Work(); a.Dispose(); } }" },
        { "exception paths, all paths", AllPaths, 1, "class C { void M(IMaker m) { var a = new A(); m.Work(); a.Dispose(); } }" },
        { "exception paths, try finally", AllPaths, 0, "class C { void M(IMaker m) { A a = null; try { a = new A(); m.Work(); } finally { a?.Dispose(); } } }" },
        { "exception paths, only not disposed", "dispose_analysis_kind=NonExceptionPathsOnlyNotDisposed", 0, "class C { void M(bool f) { var a = new A(); if (f) { a.Dispose(); } } }" },
        { "thrown and caught", AllPaths, 1, "class C { void M(bool f) { var a = new A(); try { if (f) { throw new InvalidOperationException(); } } catch (InvalidOperationException) { return; } a.Dispose(); } }" },
        { "may be disposed through finally", string.Empty, 1, "class C { void M(bool f, bool g) { A a = null; try { if (f) { a = new A(); } if (g) { a.Dispose(); a = null; } else { a = null; } } finally { } } }" },
        { "dispose pattern with finally", string.Empty, 0, "class C { void M() { A a = null; try { a = new A(); } finally { a?.Dispose(); } } }" },
        { "followed method disposes", string.Empty, 0, "class C { void M() { var a = new A(); Kill(a); } static void Kill(A a) => a.Dispose(); }" },
        { "call chain limit", "max_interprocedural_method_call_chain=1", 1, "class C { void M() { var a = new A(); Kill(a); } static void Kill(A a) => Kill2(a); static void Kill2(A a) => a.Dispose(); }" },
        { "interprocedural off", "interprocedural_analysis_kind=None", 1, "class C { void M() { var a = new A(); Kill(a); } static void Kill(A a) => a.Dispose(); }" },
        { "virtual method not followed", string.Empty, 1, "class C { void M() { var a = new A(); Kill(a); } protected virtual void Kill(A a) => a.Dispose(); }" },
        { "lambda invoked", string.Empty, 0, "class C { void M() { var a = new A(); Action d = () => a.Dispose(); d(); } }" },
        { "local function invoked", string.Empty, 0, "class C { void M() { var a = new A(); Close(); void Close() => a.Dispose(); } }" },
        { "lambda never invoked", string.Empty, 0, "class C { void M() { Func<A> f = () => new A(); } }" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Dn0109_ReportsWhatCa2000Reports(string name, string options, int ca2000Reports, string code)
    {
        (IReadOnlyList<string> ca2000, IReadOnlyList<string> dn0109) = await DisposeOwnedObjectsRunner.CompareAsync(Types + code, options);

        Assert.True(ca2000.Count == ca2000Reports, $"{name}: CA2000 reported {ca2000.Count}, the case expects {ca2000Reports}");
        Assert.Equal(ca2000, dn0109);
    }
}
