// Copyright (c) Denice.ai. All rights reserved.

using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// The shared ownership analysis tracks native values (<c>nint</c>, <c>nuint</c>, pointers, Denice <c>Handle</c> records) as
/// it tracks disposable objects, in DN0109 and DN0110 as everywhere. A P/Invoke creates the value it hands back only when
/// its declaration marks it (<c>[return: Owned]</c>, an <c>[Owned]</c> out parameter); a call named close, free, release...
/// releases what it is given. The CA2000 and CA2213 equivalence tests compare disposable types only; these cover the
/// native cases.
/// </summary>
public class NativeOwnershipTests
{
    // A member that loads a library into an instance field each time it is called.
    private const string LoadsIntoInstanceField = "        private nint _library;\n        public void Load(string path) { _library = NativeLibrary.Load(path); }";

    private const string NotReleased = "' (close, free or release it) before all references to it are out of scope";

    private static readonly string[] OpenOnly = { "Open" };

    [Theory]
    [InlineData("class C { void M() { nint h = Native.Open(); } }", "Native.Open()")]
    [InlineData("class C { void M() { Native.OpenInto(out nint h); } }", "out nint h")]
    [InlineData("class C { void M() { nint h = Wrapper.Open(); } }", "Wrapper.Open()")]
    [InlineData("class C { void M() { var d = new Device(Native.Open()); } }", "Native.Open()")]
    public async Task ANativeValueAMethodMakes_AndDoesNotRelease_IsReported(string code, string made) =>
        Assert.Equal("Release the native value made by '" + made + NotReleased, Assert.Single(await Dn0109Async(code)));

    [Theory]
    [InlineData("class C { void M() { nint h = Native.Open(); Native.Close(h); } }")]
    [InlineData("class C { void M() { nint h = Native.Open(); if (h != 0) { Native.Close(h); } } }")]
    [InlineData("class C { void M() { nint h = Native.Open(); if (h == nint.Zero) { return; } Native.Close(h); } }")]
    [InlineData("class C { void M() { var d = new Device(Native.Open()); Native.Close(d.Value); } }")]
    [InlineData("class C { nint _h; void M() { _h = Native.Open(); } }")]
    [InlineData("class C { nint M() { nint h = Native.Open(); return h; } }")]
    [InlineData("class C { void M() { nint h = Native.Find(); } }")]
    [InlineData("class C { readonly Dictionary<nint, int> _open = new(); void M() { nint h = Native.Open(); _open[h] = 1; } }")]
    [InlineData("class C { readonly Dictionary<int, Slot> _slots = new(); void M() { _slots[1] = new Slot(Native.Open(), 8); } } readonly record struct Slot(nint Address, int Bytes);")]
    [InlineData("class C { void M(nint given) { nint h = given; } }")]
    public async Task ANativeValueReleasedStoredReturnedOrNotMade_IsNotReported(string code) =>
        Assert.Empty(await Dn0109Async(code));

    [Fact]
    public async Task ANativeValueReleasedOnSomePathsOnly_IsReportedAsNotReleasedOnEveryPath()
    {
        string message = Assert.Single(await Dn0109Async("class C { void M(bool f) { nint h = Native.Open(); if (f) { Native.Close(h); } } }"));

        Assert.StartsWith("The native value made by 'Native.Open()' is not released on every path", message, System.StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnOwnedNativeParameterNeverReleased_IsReported() =>
        Assert.Equal(
            "Parameter 'h' is marked [Owned], so this method owns what it is given: dispose it, or pass it on, before all references to it are out of scope",
            Assert.Single(await Dn0109Async("class C { void M([Owned] nint h) { } }")));

    [Theory]
    [InlineData("class C : IDisposable { nint _h = Native.Open(); public void Dispose() { } }", "'C' owns native field '_h' of type 'nint' (native call to Open), but its Dispose methods never release it. Close, free or release '_h' in the Dispose method of 'C'.")]
    [InlineData("class C : IDisposable { nint _h; C(IOpener opener) { _h = opener.Open(); } public void Dispose() { } } class Opener : IOpener { public nint Open() => Native.Open(); }", "'C' owns native field '_h' of type 'nint' (native call to Open through IOpener.Open), but its Dispose methods never release it. Close, free or release '_h' in the Dispose method of 'C'.")]
    [InlineData("class C : IDisposable { readonly nint _h; C([Owned] nint h) { _h = h; } public void Dispose() { } }", "'C' owns native field '_h' of type 'nint' ([Owned] parameter 'h'), but its Dispose methods never release it. Close, free or release '_h' in the Dispose method of 'C'.")]
    [InlineData("class C { nint _h = Native.Open(); }", "Type 'C' owns native field '_h' of type 'nint' (native call to Open) but is not disposable. Make 'C' disposable and release '_h' in its Dispose method.")]
    [InlineData("class C { Handle _device; C() { _device = new Device(Native.Open()); } }", "Type 'C' owns native field '_device' of type 'Handle' (native call to Open) but is not disposable. Make 'C' disposable and release '_device' in its Dispose method.")]
    public async Task ANativeFieldAClassOwns_AndDoesNotRelease_IsReported(string code, string message) =>
        Assert.Equal(message, Assert.Single(await Dn0110Async(code)));

    [Theory]
    [InlineData("class C : IDisposable { nint _h = Native.Open(); public void Dispose() { Native.Close(_h); } }")]
    [InlineData("class C : IDisposable { nint _h = Native.Open(); public void Dispose() { if (_h != 0) { Native.Close(_h); _h = 0; } } }")]
    [InlineData("class C : IDisposable { nint _h = Native.Open(); public void Dispose() { Native.Close(System.Threading.Interlocked.Exchange(ref _h, 0)); } }")]
    [InlineData("class C : IDisposable { nint _h = Native.Open(); public void Dispose() => Release(); void Release() { Native.Close(_h); } }")]
    [InlineData("class C : IDisposable { Handle _device = new Device(Native.Open()); public void Dispose() { Native.Close(((Device)_device).Value); } }")]
    [InlineData("class C : IDisposable { Handle? _device = new Device(Native.Open()); public void Dispose() { if (_device is { } device) { Native.Close(((Device)device).Value); _device = null; } } }")]
    [InlineData("class C : IDisposable { Handle? _device = new Device(Native.Open()); public void Dispose() { if (_device is not { } device) { return; } Native.Close(((Device)device).Value); _device = null; } }")]
    [InlineData("class C { Self _self; C() { _self = new Self(this); } } sealed record Self(C Value) : Handle<C>(Value);")]
    [InlineData("class C { readonly nint _h; C(nint h) { _h = h; } }")]
    [InlineData("class C { nint _h = Native.Find(); }")]
    [InlineData("class C : IDisposable { Device D { get; } = new Device(Native.Open()); bool _on; public void Dispose() { if (_on) { Leave(); } } void Leave() { Native.Close(D.Value); } }")]
    [InlineData("class C : IDisposable { Device D { get; } = new Device(Native.Open()); public void Dispose() { Leave(); } void Leave() { Native.Close(D.Value); } }")]
    [InlineData("class C : IDisposable { Device D { get; } = new Device(Native.Open()); public void Dispose() { Native.Close(D.Value); } }")]
    public async Task ANativeFieldReleasedInDisposeOrNotOwned_IsNotReported(string code) =>
        Assert.Empty(await Dn0110Async(code));

    [Fact]
    public async Task AnUnmarkedPInvoke_HandsBackAValueTheClassDoesNotOwn() =>
        Assert.Equal(
            "'C' keeps '_h' of type 'nint', which it does not own (from call to Native.Find, which is not a native creation); use it only inside a method, or mark the field [Borrowed]",
            Assert.Single(await ResourceRuleSources.MessagesAsync(new BorrowedNativeFieldAnalyzer(), "class C { readonly nint _h = Native.Find(); }")));

    [Theory]
    [InlineData("class C { void Done(nint h) { Native.Close(h); } void Use() { Done(Native.Open()); } }")]
    [InlineData("class C : IDisposable { nint _h; C() { _h = Wrapper.Open(); } public void Dispose() { Native.Close(_h); } }")]
    [InlineData("interface IDone { void Done(nint h); } class D : IDone { public void Done(nint h) { Native.Close(h); } } class C { void Use(IDone done) { done.Done(Native.Open()); } }")]
    public async Task AReleaseIsPairedWithTheNativeCallThatMadeWhatItEnds_FollowingAParameterBackToItsCallers(string code) =>
        Assert.Equal(OpenOnly, await ReleasedMakersAsync(code));

    [Fact]
    public async Task AReleaseOfAValueNoMarkedCallMade_IsPairedWithNothing() =>
        Assert.Empty(await ReleasedMakersAsync("class C { void Use() { Native.Close(Native.Find()); } }"));

    [Fact]
    public async Task AFieldWrittenInALambdaFromACapturedVariable_KeepsTheVariablesOrigin() =>
        Assert.Equal(
            "'C' keeps '_h' of type 'nint', which it does not own (from parameter 'given'); use it only inside a method, or mark the field [Borrowed]",
            Assert.Single(await ResourceRuleSources.MessagesAsync(new BorrowedNativeFieldAnalyzer(), "class C { nint _h; void Keep(nint given) { nint kept = given; Action keep = () => _h = kept; keep(); } }")));

    [Fact]
    public async Task AValueReadThroughAGenericPatternMatch_KeepsItsOrigin() =>
        Assert.Equal(
            "'C' keeps '_h' of type 'nint', which it does not own (from call to C.Read, which hands back a value it does not make); use it only inside a method, or mark the field [Borrowed]",
            Assert.Single(await ResourceRuleSources.MessagesAsync(
                new BorrowedNativeFieldAnalyzer(),
                "class C { nint _h; void Keep(Handle device) { _h = Read<Device, nint>(device); } static T Read<TKind, T>(Handle device) where TKind : Handle<T> where T : notnull => device is TKind kind ? kind.Value : throw new ArgumentException(); }")));

    [Fact]
    public async Task AMemberReadOffAStructACallReturned_IsHandedIn() =>
        Assert.Equal(
            "'C' keeps '_held' of type 'Handle', which it does not own (from member 'Frame.Device'); use it only inside a method, or mark the field [Borrowed]",
            Assert.Single(await ResourceRuleSources.MessagesAsync(
                new BorrowedNativeFieldAnalyzer(),
                "class C { Handle _held; readonly Queue<Frame> _frames = new(); void Keep() { Handle device = Peek().Device; Action keep = () => _held = device; keep(); } Frame Peek() => _frames.Peek(); } readonly record struct Frame(long Index, Handle Device);")));

    [Theory]
    [InlineData("unsafe class C { static delegate* unmanaged<nint> open; void M() { nint h = open(); } }")]
    [InlineData("unsafe class C { static delegate* unmanaged<nint> open; void M() { nint h = Open(); } static nint Open() => open(); }")]
    public async Task AFunctionPointerCall_IsNotACreation_UnlessItsMakerIsMarked(string code) =>
        Assert.Empty(await Dn0109Async(code));

    [Fact]
    public async Task AFunctionPointerCallInAMethodMarkedOwned_IsACreation() =>
        Assert.Equal(
            "Release the native value made by 'Open()" + NotReleased,
            Assert.Single(await Dn0109Async("unsafe class C { static delegate* unmanaged<nint> open; void M() { nint h = Open(); } [return: Owned] static nint Open() => open(); }")));

    [Fact]
    public async Task ANativeValueStoredInANativeOwnersStaticField_IsKeptForTheProcess()
    {
        string source = NativeOwnerFixture.Subject(
            NativeOwnerFixture.AlsaOwner,
            "        private static nint library;\n        public void Load() { library = NativeLibrary.Load(\"libasound.so.2\"); }");

        Assert.Empty(await Dn0109OverFixtureAsync(source));
    }

    [Fact]
    public async Task ANativeValueStoredInAnotherClasssStaticField_IsStillReported()
    {
        string source = NativeOwnerFixture.Subject(
            string.Empty,
            "        private static nint library;\n        public void Load() { library = NativeLibrary.Load(\"libasound.so.2\"); }");

        Assert.Single(await Dn0109OverFixtureAsync(source));
    }

    [Theory]
    [InlineData("        private static readonly nint Library = NativeLibrary.Load(\"libasound.so.2\");")]
    [InlineData("        private static readonly System.Lazy<nint> Library = new(() => NativeLibrary.Load(\"libasound.so.2\"));")]
    public async Task ALibraryHandleAnInitializerKeepsInANativeOwnersStaticField_IsKeptForTheProcess(string member) =>
        Assert.Empty(await Dn0109OverFixtureAsync(NativeOwnerFixture.Subject(NativeOwnerFixture.AlsaOwner, member)));

    [Theory]
    [InlineData("        private static readonly nint Library = NativeLibrary.Load(\"libasound.so.2\");")]
    [InlineData("        private static readonly System.Lazy<nint> Library = new(() => NativeLibrary.Load(\"libasound.so.2\"));")]
    [InlineData("        private static readonly bool Found = NativeLibrary.TryGetExport(NativeLibrary.Load(\"libasound.so.2\"), \"snd_pcm_open\", out _);")]
    [InlineData("        private readonly bool _found = NativeLibrary.TryGetExport(NativeLibrary.Load(\"libasound.so.2\"), \"snd_pcm_open\", out _);")]
    public async Task ALibraryHandleAnInitializerDropsOrKeepsOutsideANativeOwner_IsReported(string member) =>
        Assert.Single(await Dn0109OverFixtureAsync(NativeOwnerFixture.Subject(string.Empty, member)));

    [Fact]
    public async Task ALibraryHandleAnInitializerDropsInANativeOwner_IsReported() =>
        Assert.Single(await Dn0109OverFixtureAsync(NativeOwnerFixture.Subject(
            NativeOwnerFixture.AlsaOwner,
            "        private static readonly bool Found = NativeLibrary.TryGetExport(NativeLibrary.Load(\"libasound.so.2\"), \"snd_pcm_open\", out _);")));

    [Theory]
    [InlineData("        private static nint memory;\n        public void Take() { memory = System.Runtime.InteropServices.Marshal.AllocHGlobal(16); }")]
    [InlineData("        private static readonly nint Memory = System.Runtime.InteropServices.Marshal.AllocHGlobal(16);")]
    [InlineData("        private static readonly System.Lazy<nint> Memory = new(() => System.Runtime.InteropServices.Marshal.AllocHGlobal(16));")]
    public async Task ANativeValueOtherThanALibraryHandleInANativeOwnersStaticField_IsStillReported(string member) =>
        Assert.Single(await Dn0109OverFixtureAsync(NativeOwnerFixture.Subject(NativeOwnerFixture.AlsaOwner, member)));

    [Theory]
    [InlineData("sealed class State(nint display) { public nint Display { get; } = display; }", "new State(Native.Open())", true)]
    [InlineData("sealed class State(Inner inner) { public Inner Inner { get; } = inner; } sealed class Inner(nint display) { public nint Display { get; } = display; }", "new State(new Inner(Native.Open()))", true)]
    [InlineData("sealed class State(Handle unit) { public Handle Unit { get; } = unit; }", "new State(new Device(Native.Open()))", true)]
    [InlineData("sealed class State(Device device) { public Device Device { get; } = device; }", "new State(new Device(Native.Open()))", true)]
    [InlineData("sealed class State(string name) { public string Name { get; } = name; }", "new State(\"name\")", false)]
    [InlineData("sealed class State { public Window? Own { get; set; } }", "new State()", false)]
    [InlineData("sealed class State { public Other? Next { get; set; } } sealed class Other { public State? Back { get; set; } }", "new State()", false)]
    [InlineData("sealed class State { public Other? Next { get; set; } } sealed class Other { public State? Back { get; set; } public nint Display { get; set; } }", "new State()", true)]
    public async Task AHandleOfAManagedType_IsNative_ExactlyWhenWhatItWrapsHoldsANativeThing(string state, string value, bool native)
    {
        string code = "class C : IDisposable { Window _w = new Window(" + value + "); public void Dispose() { } } sealed record Window(State Value) : Handle<State>(Value); " + state;
        Compilation compilation = await DisposeOwnedObjectsRunner.CompileAsync(ResourceRuleSources.Natives + code, allowUnsafe: true);
        INamedTypeSymbol window = compilation.GetTypeByMetadataName("Window")!;

        Assert.Equal(native, NativeThings.Of(compilation).IsValueBox(window));
    }

    [Fact]
    public async Task ALibraryHandleANativeOwnersStaticFieldKeeps_IsKeptForTheProcess_WithNoDispose() =>
        Assert.Empty(await Dn0110OverFixtureAsync(NativeOwnerFixture.Subject(
            NativeOwnerFixture.AlsaOwner,
            "        private static nint library;\n        public void Load(string path) { library = NativeLibrary.Load(path); }")));

    [Fact]
    public async Task ALibraryHandleTheOneOwnerServicesInstanceFieldKeeps_IsKeptForTheProcess() =>
        Assert.Empty(await Dn0110InRegistrationAsync(LoadsIntoInstanceField, shared: true));

    [Fact]
    public async Task ALibraryHandleAPerUseOwnersInstanceFieldKeeps_IsReported() =>
        Assert.Single(await Dn0110InRegistrationAsync(LoadsIntoInstanceField, shared: false));

    [Fact]
    public async Task ALibraryHandleAnUnregisteredOwnersInstanceFieldKeeps_IsReported() =>
        Assert.Single(await Dn0110OverFixtureAsync(NativeOwnerFixture.Subject(NativeOwnerFixture.AlsaOwner, LoadsIntoInstanceField)));

    [Fact]
    public async Task ALibraryHandleAnotherClasssFieldKeeps_IsReported() =>
        Assert.Single(await Dn0110OverFixtureAsync(NativeOwnerFixture.Subject(string.Empty, LoadsIntoInstanceField)));

    [Fact]
    public async Task ANativeOwnersFieldHoldingAnythingButALibraryHandle_IsReported() =>
        Assert.Single(await Dn0110InRegistrationAsync(
            "        private nint _memory;\n        public void Take() { _memory = Marshal.AllocHGlobal(16); }",
            shared: true));

    [Fact]
    public async Task AnOwnerServicesInstanceFieldCopiedFromAnotherFieldOfTheClass_DoesNotHideTheAllocation()
    {
        // DN0110 reports the allocation on the field that owns it; the copy owns nothing, and it keeps nothing for the
        // process either, so the allocation is still reported.
        const string members = "        private nint _scratch;\n        private nint _kept;\n"
            + "        public void Take() { _scratch = Marshal.AllocHGlobal(16); _kept = _scratch; }";

        Diagnostic[] reported = await Dn0110InRegistrationAsync(members, shared: true);

        Assert.Contains(reported, diagnostic => diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture).Contains("'_scratch'", System.StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("(nint)(-1)")]
    [InlineData("-1")]
    public async Task AnOwnerServicesLibraryFieldAlsoResetToAConstantSentinel_IsKeptForTheProcess(string sentinel) =>
        Assert.Empty(await Dn0110InRegistrationAsync(LoadsIntoInstanceField + "\n        public void Forget() { _library = " + sentinel + "; }", shared: true));

    private static async Task<Diagnostic[]> Dn0110InRegistrationAsync(string members, bool shared) =>
        (await NativeOwnerFixture.RunInRegistrationFileAsync(
            new DisposeOwnedFieldsAnalyzer(NativeOwnerFixture.Table),
            NativeOwnerFixture.RegisteredSubject(NativeOwnerFixture.AlsaOwner, members, shared)).ConfigureAwait(false))
            .Where(diagnostic => string.Equals(diagnostic.Id, DisposeOwnedFieldsAnalyzer.DiagnosticId, System.StringComparison.Ordinal))
            .ToArray();

    private static async Task<Diagnostic[]> Dn0110OverFixtureAsync(string source) =>
        (await NativeOwnerFixture.RunAsync(new DisposeOwnedFieldsAnalyzer(NativeOwnerFixture.Table), source, NativeOwnerFixture.NativeAssembly).ConfigureAwait(false))
            .Where(diagnostic => string.Equals(diagnostic.Id, DisposeOwnedFieldsAnalyzer.DiagnosticId, System.StringComparison.Ordinal))
            .ToArray();

    private static async Task<Diagnostic[]> Dn0109OverFixtureAsync(string source) =>
        (await NativeOwnerFixture.RunAsync(new DisposeOwnedObjectsAnalyzer(NativeOwnerFixture.Table), source, NativeOwnerFixture.NativeAssembly).ConfigureAwait(false))
            .Where(diagnostic => string.Equals(diagnostic.Id, DisposeOwnedObjectsAnalyzer.DiagnosticId, System.StringComparison.Ordinal))
            .ToArray();

    private static async Task<string[]> ReleasedMakersAsync(string code)
    {
        string[] makers = System.Array.Empty<string>();
        await ResourceRuleSources.MessagesAsync(new ResourceAnalyzer(facts => makers = facts.ReleasedMakers().Select(maker => maker.Name).OrderBy(name => name, System.StringComparer.Ordinal).ToArray()), code).ConfigureAwait(false);
        return makers;
    }

    private static Task<string[]> Dn0109Async(string code) =>
        ResourceRuleSources.MessagesAsync(new DisposeOwnedObjectsAnalyzer(), code, DiagnosticSeverity.Warning);

    private static Task<string[]> Dn0110Async(string code) =>
        ResourceRuleSources.MessagesAsync(new DisposeOwnedFieldsAnalyzer(), code, DiagnosticSeverity.Warning);
}
