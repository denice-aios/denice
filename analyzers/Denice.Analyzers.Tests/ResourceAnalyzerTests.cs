// Copyright (c) Denice.ai. All rights reserved.

using System.Threading.Tasks;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0114, the Resource rule: a class that owns a native thing (made it, or got it through an <c>[Owned]</c> parameter)
/// is a Resource, named with the release found for each thing it owns, and a Resource that is not disposable is reported
/// too. A raw native value (<c>nint</c>, <c>nuint</c>, a pointer) is owned only from a native creation, followed through
/// calls; a call the rule cannot follow is reported as undecidable. A class that is only handed a native thing, a struct (a
/// copy), a static field, and Denice's own Handle records are not Resources; a SafeHandle owns its handle. A disposable
/// native thing's ownership in a disposable class is DN0110's decision.
/// </summary>
public class ResourceAnalyzerTests
{
    private const string Released = "; released by Close in Dispose)";

    [Theory]
    [InlineData("_h = Native.Open();", "native call to Open")]
    [InlineData("var opened = Native.Open(); _h = opened;", "native call to Open")]
    [InlineData("Native.OpenInto(out _h);", "out argument of native call to OpenInto")]
    [InlineData("Native.OpenInto(out var opened); _h = opened;", "out argument of native call to OpenInto")]
    [InlineData("_h = Wrapper.Open();", "native call to Open through Wrapper.Open")]
    [InlineData("Wrapper.OpenInto(out _h);", "out argument of native call to OpenInto through Wrapper.OpenInto")]
    [InlineData("_h = System.Runtime.InteropServices.Marshal.AllocHGlobal(8);", "native call to AllocHGlobal")]
    public async Task AClassThatMakesANativeHandle_IsAResource_NamingTheRelease(string make, string reason)
    {
        string code = "class C : IDisposable { nint _h; C() { " + make + " } public void Dispose() { Native.Close(_h); } }";

        Assert.Equal("'C' is a Resource: it owns '_h' of type 'nint' (" + reason + Released, Assert.Single(await RunAsync(code)));
    }

    [Theory]
    [InlineData("Native.Close(_h);")]
    [InlineData("var h = _h; Native.Close(h);")]
    [InlineData("Native.Close(System.Threading.Interlocked.Exchange(ref _h, 0));")]
    public async Task TheReleaseIsFound_ThroughALocalOrAnExchange(string release)
    {
        string code = "class C : IDisposable { nint _h = Native.Open(); public void Dispose() { " + release + " } }";

        Assert.Equal("'C' is a Resource: it owns '_h' of type 'nint' (native call to Open" + Released, Assert.Single(await RunAsync(code)));
    }

    [Fact]
    public async Task AFieldSetWithACoalescingAssignment_IsRead()
    {
        const string code = "class C { Handle _device; void Start() { Devices.Open(out var made); _device ??= made; } }";

        Assert.Contains("'C' is a Resource: it owns '_device' of type 'Handle' (native call to Open through Devices.Open; no release found)", await RunAsync(code));
    }

    [Fact]
    public async Task AReleaseOfAnElement_ReleasesTheCollectionField()
    {
        const string code = "class C : IDisposable { readonly List<NativeHandle> _all = new(); void Add() { _all.Add(Native.OpenHandle()); } "
            + "public void Dispose() { for (int i = 0; i < _all.Count; i++) { _all[i].Dispose(); } } }";

        Assert.Equal("'C' is a Resource: it owns '_all' of type 'List<NativeHandle>' (call to OpenHandle; released by Dispose in Dispose)", Assert.Single(await RunAsync(code)));
    }

    [Fact]
    public async Task AReleaseGivenSeveralHandles_ReleasesTheOneItNames()
    {
        const string code = "class C : IDisposable { nint _display = Native.Open(); nint _context = Native.Open(); "
            + "public void Dispose() { DestroyContext(_display, _context); Native.Close(_display); } "
            + "static void DestroyContext(nint display, nint context) { } }";

        Assert.Equal(
            "'C' is a Resource: it owns '_context' of type 'nint' (native call to Open; released by DestroyContext in Dispose), '_display' of type 'nint' (native call to Open; released by Close in Dispose)",
            Assert.Single(await RunAsync(code)));
    }

    [Theory]
    [InlineData("static nint[] Open() => [Native.Open()];")]
    [InlineData("static nint[] Open() { var all = new nint[1]; all[0] = Native.Open(); return all; }")]
    public async Task AnArrayOfHandlesFromANativeCall_IsFollowed(string open)
    {
        string code = "class C { nint _first; C() { nint[] all = Open(); _first = all[0]; } " + open + " }";

        Assert.Contains("'C' is a Resource: it owns '_first' of type 'nint' (native call to Open through C.Open; no release found)", await RunAsync(code));
    }

    [Fact]
    public async Task AResourceThatIsNotDisposable_AndReleasesNothing_IsReportedTwice()
    {
        const string code = "class C { nint _h = Native.Open(); }";

        Assert.Collection(
            await RunAsync(code),
            message => Assert.Equal("'C' is a Resource: it owns '_h' of type 'nint' (native call to Open; no release found)", message),
            message => Assert.Equal("Resource 'C' is not IDisposable: make it IDisposable and release '_h' of type 'nint' (native call to Open; no release found)", message));
    }

    [Fact]
    public async Task AClassGivenANativeHandleThroughAnOwnedParameter_IsAResource()
    {
        const string code = "class C : IDisposable { readonly nint _h; C([Owned] nint h) { _h = h; } public void Dispose() { Native.Close(_h); } }";

        Assert.Equal("'C' is a Resource: it owns '_h' of type 'nint' ([Owned] parameter 'h'" + Released, Assert.Single(await RunAsync(code)));
    }

    [Theory]
    [InlineData("class C { readonly nint _h; C(nint h) { _h = h; } }")]
    [InlineData("class C { readonly nint _h; C([Borrowed] nint h) { _h = h; } }")]
    [InlineData("class C { readonly nint _h; C(nint p) { _h = System.Runtime.InteropServices.Marshal.ReadIntPtr(p); } }")]
    [InlineData("class C(nint h) { nint Read() => h; }")]
    [InlineData("class C { void Use() { nint h = Native.Open(); Native.Close(h); } }")]
    [InlineData("class C { static readonly nint Library = Native.Open(); }")]
    [InlineData("struct S { nint _h; S(int unused) { _h = Native.Open(); } }")]
    [InlineData("record struct S(nint Value);")]
    [InlineData("sealed record Pcm(nint Value) : Handle<nint>(Value);")]
    public async Task AClassThatOnlyBorrowsOrCopies_IsNotAResource(string code) =>
        Assert.Empty(await RunAsync(code));

    [Fact]
    public async Task ANativeHandleFromACallItCannotFollow_IsUndecidable()
    {
        const string code = "class C { readonly nint _h; C(IOpener opener) { _h = opener.Open(); } }";

        Assert.Equal(
            "'C' keeps '_h' of type 'nint', and whether it owns it cannot be decided: call to IOpener.Open, whose implementation is not in this assembly",
            Assert.Single(await RunAsync(code)));
    }

    [Fact]
    public async Task ANativeHandleFromAnImplementationInTheAssembly_IsFollowed()
    {
        const string code = "class Opener : IOpener { public nint Open() => Native.Open(); } "
            + "class C { readonly nint _h; C(IOpener opener) { _h = opener.Open(); } }";

        Assert.Collection(
            await RunAsync(code),
            message => Assert.Equal("'C' is a Resource: it owns '_h' of type 'nint' (native call to Open through IOpener.Open; no release found)", message),
            message => Assert.Equal("Resource 'C' is not IDisposable: make it IDisposable and release '_h' of type 'nint' (native call to Open through IOpener.Open; no release found)", message));
    }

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
            message => Assert.Equal("'C' is a Resource: it owns '_device' of type 'Handle' (native call to Open through Devices.Open; no release found)", message),
            message => Assert.Equal("Resource 'C' is not IDisposable: make it IDisposable and release '_device' of type 'Handle' (native call to Open through Devices.Open; no release found)", message));
    }

    [Theory]
    [InlineData("class C : IDisposable { NativeHandle _h = Native.OpenHandle(); public void Dispose() { _h.Dispose(); } }", "created")]
    [InlineData("class C : IDisposable { readonly NativeHandle _h; C([Owned] NativeHandle h) { _h = h; } public void Dispose() { _h.Dispose(); } }", "[Owned] parameter 'h'")]
    public async Task ADisposableNativeThing_IsOwnedAsDn0110Decides(string code, string reason) =>
        Assert.Equal("'C' is a Resource: it owns '_h' of type 'NativeHandle' (" + reason + "; released by Dispose in Dispose)", Assert.Single(await RunAsync(code)));

    [Fact]
    public async Task ADisposableNativeThingAClassThatIsNotDisposableMakes_IsOwned()
    {
        // DN0110 reads a class that is not disposable as CA1001 does (only a `new` is owned); the rule also counts a call.
        const string code = "class C { NativeHandle _h; void Start() { _h = Native.OpenHandle(); } }";

        Assert.Collection(
            await RunAsync(code),
            message => Assert.Equal("'C' is a Resource: it owns '_h' of type 'NativeHandle' (call to OpenHandle; no release found)", message),
            message => Assert.Equal("Resource 'C' is not IDisposable: make it IDisposable and release '_h' of type 'NativeHandle' (call to OpenHandle; no release found)", message));
    }

    [Fact]
    public async Task ADisposableNativeThingFromAnUnmarkedParameter_IsNotOwned() =>
        Assert.Empty(await RunAsync("class C : IDisposable { readonly NativeHandle _h; C(NativeHandle h) { _h = h; } public void Dispose() { } }"));

    [Fact]
    public async Task ACollectionOfHandlesTheClassMakes_IsOwned()
    {
        const string code = "class C : IDisposable { readonly List<nint> _all = new(); void Add() { _all.Add(Native.Open()); } public void Dispose() { } }";

        Assert.Equal("'C' is a Resource: it owns '_all' of type 'List<nint>' (native call to Open; no release found)", Assert.Single(await RunAsync(code)));
    }

    // The shared fixture's own SafeHandle is a Resource in every run; ASafeHandle_OwnsItsHandle proves it once.
    private static async Task<string[]> RunAsync(string code) =>
        System.Array.FindAll(
            await ResourceRuleSources.MessagesAsync(new ResourceAnalyzer(), code).ConfigureAwait(false),
            message => !message.StartsWith("'NativeHandle'", System.StringComparison.Ordinal));
}
