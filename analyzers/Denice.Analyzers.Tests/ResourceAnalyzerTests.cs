// Copyright (c) Denice.ai. All rights reserved.

using System.Threading.Tasks;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0111, the Resource rule: a class that owns a native thing (made it, or got it through an <c>[Owned]</c> parameter)
/// is a Resource, and a Resource that is not disposable is reported too. A class that is only handed a native thing, a
/// struct (a copy), a static field, and Denice's own Handle records are not Resources; a SafeHandle owns its handle. A
/// disposable native thing's ownership is DN0110's decision.
/// </summary>
public class ResourceAnalyzerTests
{
    [Theory]
    [InlineData("_h = Native.Open();", "call to Open")]
    [InlineData("var opened = Native.Open(); _h = opened;", "call to Open")]
    [InlineData("Native.OpenInto(out _h);", "out argument of call to OpenInto")]
    [InlineData("Native.OpenInto(out var opened); _h = opened;", "out argument of call to OpenInto")]
    public async Task AClassThatMakesANativeHandle_IsAResource(string make, string reason)
    {
        string code = "class C : IDisposable { nint _h; C() { " + make + " } public void Dispose() { Native.Close(_h); } }";

        Assert.Equal("'C' is a Resource: it owns '_h' (" + reason + ")", Assert.Single(await RunAsync(code)));
    }

    [Fact]
    public async Task AResourceThatIsNotDisposable_IsReportedTwice()
    {
        const string code = "class C { nint _h = Native.Open(); }";

        Assert.Collection(
            await RunAsync(code),
            message => Assert.Equal("'C' is a Resource: it owns '_h' (call to Open)", message),
            message => Assert.Equal("Resource 'C' is not IDisposable: make it IDisposable and release '_h' (call to Open)", message));
    }

    [Fact]
    public async Task AClassGivenANativeHandleThroughAnOwnedParameter_IsAResource()
    {
        const string code = "class C : IDisposable { readonly nint _h; C([Owned] nint h) { _h = h; } public void Dispose() { Native.Close(_h); } }";

        Assert.Equal("'C' is a Resource: it owns '_h' ([Owned] parameter 'h')", Assert.Single(await RunAsync(code)));
    }

    [Theory]
    [InlineData("class C { readonly nint _h; C(nint h) { _h = h; } }")]
    [InlineData("class C { readonly nint _h; C([Borrowed] nint h) { _h = h; } }")]
    [InlineData("class C(nint h) { nint Read() => h; }")]
    [InlineData("class C { void Use() { nint h = Native.Open(); Native.Close(h); } }")]
    [InlineData("class C { static readonly nint Library = Native.Open(); }")]
    [InlineData("struct S { nint _h; S(int unused) { _h = Native.Open(); } }")]
    [InlineData("record struct S(nint Value);")]
    [InlineData("sealed record Pcm(nint Value) : Handle<nint>(Value);")]
    public async Task AClassThatOnlyBorrowsOrCopies_IsNotAResource(string code) =>
        Assert.Empty(await RunAsync(code));

    [Fact]
    public async Task ASafeHandle_OwnsItsHandle()
    {
        string[] messages = await ResourceRuleSources.MessagesAsync(new ResourceAnalyzer(), string.Empty);

        Assert.Equal("'NativeHandle' is a Resource: it owns the handle it boxes (a SafeHandle or CriticalHandle)", Assert.Single(messages));
    }

    [Fact]
    public async Task AClassThatOpensADeniceHandle_IsAResource()
    {
        const string code = "class C { Handle _device; C() { Devices.Open(out _device); } }";

        Assert.Collection(
            await RunAsync(code),
            message => Assert.Equal("'C' is a Resource: it owns '_device' (out argument of call to Open)", message),
            message => Assert.Equal("Resource 'C' is not IDisposable: make it IDisposable and release '_device' (out argument of call to Open)", message));
    }

    [Theory]
    [InlineData("class C : IDisposable { NativeHandle _h = Native.OpenHandle(); public void Dispose() { _h.Dispose(); } }", "created")]
    [InlineData("class C : IDisposable { readonly NativeHandle _h; C([Owned] NativeHandle h) { _h = h; } public void Dispose() { _h.Dispose(); } }", "[Owned] parameter 'h'")]
    public async Task ADisposableNativeThing_IsOwnedAsDn0110Decides(string code, string reason) =>
        Assert.Equal("'C' is a Resource: it owns '_h' (" + reason + ")", Assert.Single(await RunAsync(code)));

    [Fact]
    public async Task ADisposableNativeThingAClassThatIsNotDisposableMakes_IsOwned()
    {
        // DN0110 reads a class that is not disposable as CA1001 does (only a `new` is owned); the rule also counts a call.
        const string code = "class C { NativeHandle _h; void Start() { _h = Native.OpenHandle(); } }";

        Assert.Collection(
            await RunAsync(code),
            message => Assert.Equal("'C' is a Resource: it owns '_h' (call to OpenHandle)", message),
            message => Assert.Equal("Resource 'C' is not IDisposable: make it IDisposable and release '_h' (call to OpenHandle)", message));
    }

    [Fact]
    public async Task ADisposableNativeThingFromAnUnmarkedParameter_IsNotOwned() =>
        Assert.Empty(await RunAsync("class C : IDisposable { readonly NativeHandle _h; C(NativeHandle h) { _h = h; } public void Dispose() { } }"));

    [Fact]
    public async Task ACollectionOfHandlesTheClassMakes_IsOwned()
    {
        const string code = "class C : IDisposable { readonly List<nint> _all = new(); void Add() { _all.Add(Native.Open()); } public void Dispose() { } }";

        Assert.Equal("'C' is a Resource: it owns '_all' (call to Open)", Assert.Single(await RunAsync(code)));
    }

    // The shared fixture's own SafeHandle is a Resource in every run; ASafeHandle_OwnsItsHandle proves it once.
    private static async Task<string[]> RunAsync(string code) =>
        System.Array.FindAll(
            await ResourceRuleSources.MessagesAsync(new ResourceAnalyzer(), code).ConfigureAwait(false),
            message => !message.StartsWith("'NativeHandle'", System.StringComparison.Ordinal));
}
