// Copyright (c) Denice.ai. All rights reserved.

using System.Threading.Tasks;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0115, the borrow rule: a native thing or Resource a class does not own is used only inside a method. Keeping one it
/// was handed in a field, auto-property, positional record property or captured primary-constructor parameter is reported
/// unless that field is marked <c>[Borrowed]</c> (today only a parameter can carry the mark: a captured or positional
/// one). What the class makes, or gets through an <c>[Owned]</c> parameter, it owns; a struct is a copy.
/// </summary>
public class BorrowedNativeFieldAnalyzerTests
{
    private const string Advice = "; use it only inside a method, or mark the field [Borrowed]";

    [Theory]
    [InlineData("class C { readonly nint _h; C(nint h) { _h = h; } }", "'C' keeps '_h' of type 'nint', which it does not own (from parameter 'h')")]
    [InlineData("class C { readonly nint _h; C(nint h) { var kept = h; _h = kept; } }", "'C' keeps '_h' of type 'nint', which it does not own (from parameter 'h')")]
    [InlineData("class C { readonly nint _h; C([Borrowed] nint h) { _h = h; } }", "'C' keeps '_h' of type 'nint', which it does not own (from [Borrowed] parameter 'h')")]
    [InlineData("class C { nint H { get; } C(nint h) { H = h; } }", "'C' keeps 'H' of type 'nint', which it does not own (from parameter 'h')")]
    [InlineData("class C(nint h) { nint Read() => h; }", "'C' keeps 'h' of type 'nint', which it does not own (from parameter 'h')")]
    [InlineData("record R(nint Value);", "'R' keeps 'Value' of type 'nint', which it does not own (from parameter 'Value')")]
    [InlineData("class C { readonly List<nint> _all = new(); void Keep(nint h) { _all.Add(h); } }", "'C' keeps '_all' of type 'List<nint>', which it does not own (from parameter 'h')")]
    [InlineData("class C { readonly Queue<(nint, int)> _pending = new(); void Keep(nint h) { _pending.Enqueue((h, 1)); } }", "'C' keeps '_pending' of type 'Queue<(nint, int)>', which it does not own (from parameter 'h')")]
    [InlineData("class C { readonly Dictionary<nint, int> _open = new(); void Keep(nint h) { _open[h] = 1; } }", "'C' keeps '_open' of type 'Dictionary<nint, int>', which it does not own (from parameter 'h')")]
    [InlineData("class C { readonly nint _h; C(nint p) { _h = System.Runtime.InteropServices.Marshal.ReadIntPtr(p); } }", "'C' keeps '_h' of type 'nint', which it does not own (from call to Marshal.ReadIntPtr, which is not a native creation)")]
    [InlineData("class C { readonly nint _h; C(nint h) { _h = Pass(h); } static nint Pass(nint value) => value; }", "'C' keeps '_h' of type 'nint', which it does not own (from call to C.Pass, which hands back a value it does not make)")]
    [InlineData("class C { readonly nint _h; C(Holder holder) { _h = holder.Handle; } } class Holder { public nint Handle; }", "'C' keeps '_h' of type 'nint', which it does not own (from member 'Holder.Handle')")]
    [InlineData("class C { public nint H; } class Maker { C Make() => new C { H = Native.Open() }; }", "'C' keeps 'H' of type 'nint', which it does not own (from a write in Maker)")]
    [InlineData("class C { readonly NativeHandle _h; C(NativeHandle h) { _h = h; } }", "'C' keeps '_h' of type 'NativeHandle', which it does not own (from parameter 'h')")]
    public async Task AHandedNativeThingKeptInAField_IsReported(string code, string message) =>
        Assert.Equal(message + Advice, Assert.Single(await RunAsync(code)));

    [Theory]
    [InlineData("class C { readonly nint _h = Native.Open(); }")]
    [InlineData("class C { readonly nint _h; C() { Native.OpenInto(out var opened); _h = opened; } }")]
    [InlineData("class C { readonly nint _h; C(IOpener opener) { _h = opener.Open(); } }")]
    [InlineData("class C { readonly nint _h; C([Owned] nint h) { _h = h; } }")]
    [InlineData("class C { readonly NativeHandle _h = Native.OpenHandle(); }")]
    [InlineData("class C { readonly nint _h; C() { _h = nint.Zero; } }")]
    [InlineData("class C { void Use(nint h) { nint local = h; Native.Close(local); } }")]
    [InlineData("class C([Borrowed] nint h) { nint Read() => h; }")]
    [InlineData("record R([Borrowed] nint Value);")]
    [InlineData("sealed record Pcm(nint Value) : Handle<nint>(Value);")]
    public async Task ANativeThingTheClassOwnsOrOnlyUses_IsNotReported(string code) =>
        Assert.Empty(await RunAsync(code));

    [Theory]
    [InlineData("struct S { readonly nint _h; S(nint h) { _h = h; } }")]
    [InlineData("record struct S(nint Value);")]
    [InlineData("struct S { public nint Value; } class C { readonly S _copy; C(S copy) { _copy = copy; } }")]
    public async Task AStructCopy_IsNotReported(string code) =>
        Assert.Empty(await RunAsync(code));

    [Fact]
    public async Task AResourceTheClassWasHanded_IsReported()
    {
        const string code = "class Camera : IDisposable { readonly nint _h = Native.Open(); public void Dispose() { Native.Close(_h); } } "
            + "class C { readonly Camera _device; C(Camera device) { _device = device; } }";

        Assert.Equal("'C' keeps '_device' of type 'Camera', which it does not own (from parameter 'device')" + Advice, Assert.Single(await RunAsync(code)));
    }

    [Fact]
    public async Task AResourceTheClassMakes_IsNotReported()
    {
        const string code = "class Camera : IDisposable { readonly nint _h = Native.Open(); public void Dispose() { Native.Close(_h); } } "
            + "class C : IDisposable { readonly Camera _device = new Camera(); public void Dispose() { _device.Dispose(); } }";

        Assert.Empty(await RunAsync(code));
    }

    [Fact]
    public async Task AClassThatIsNotAResource_IsNotABorrowedThing() =>
        Assert.Empty(await RunAsync("class Plain { } class C { readonly Plain _plain; C(Plain plain) { _plain = plain; } }"));

    private static Task<string[]> RunAsync(string code) => ResourceRuleSources.MessagesAsync(new BorrowedNativeFieldAnalyzer(), code);
}
