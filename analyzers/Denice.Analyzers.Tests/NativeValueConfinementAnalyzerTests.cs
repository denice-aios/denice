// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0113, native-value confinement: a native value (nint, nuint, a pointer or a function pointer) exists only as a private
/// field of the one class that creates it from a native call and releases it in its Dispose. Each place it may not appear
/// is reported with why; each exception (the owner's field, P/Invoke declarations, [StructLayout] structs, locals, a
/// native owner's process-lifetime handles) and a non-production assembly are shown silent.
/// </summary>
public class NativeValueConfinementAnalyzerTests
{
    // A member that loads a library into an instance field each time it is called.
    private const string LoadsIntoInstanceField = "        private nint _library;\n        public void Load(string path) { _library = NativeLibrary.Load(path); }";

    private const string Production = "Denice.Product";
    private const string OnlyAPrivateField = "only a private field of the one class that creates and releases it may hold a native value";

    // The native library every case calls: P/Invoke declarations, which the rule never reports.
    private const string Natives = """
        using System;
        using System.Collections.Generic;
        using System.Runtime.InteropServices;
        using Denice.Abstractions.Ownership;

        internal static unsafe class Native
        {
            [DllImport("native")]
            [return: Owned]
            internal static extern nint Open();

            [DllImport("native")]
            internal static extern void Close(nint handle);

            [DllImport("native")]
            internal static extern void OpenInto([Owned] out nint handle);

            [DllImport("native")]
            [return: Owned]
            internal static extern byte* Map();

            [DllImport("native")]
            internal static extern void Free(byte* data);
        }

        """;

    [Theory]
    [InlineData("class C { internal nint _h; }", "field 'C._h' carries the native value 'nint': not private (it is internal)")]
    [InlineData("class C { public nuint H; }", "field 'C.H' carries the native value 'nuint': not private (it is public)")]
    [InlineData("class C { private nint _h = Native.Open(); }", "field 'C._h' carries the native value 'nint': not released in Dispose ('C' is not IDisposable)")]
    [InlineData(
        "sealed class C : IDisposable { private nint _h = Native.Open(); public void Stop() { Native.Close(_h); } public void Dispose() { } }",
        "field 'C._h' carries the native value 'nint': not released in Dispose (no close, free or release of it runs in 'C.Dispose')")]
    [InlineData(
        "sealed class C : IDisposable { private nint _h; public void Dispose() { Native.Close(_h); } }",
        "field 'C._h' carries the native value 'nint': not created here (no native call in 'C' writes it)")]
    [InlineData(
        "sealed class C : IDisposable { private nint _h = Environment.ProcessId; public void Dispose() { Native.Close(_h); } }",
        "field 'C._h' carries the native value 'nint': not created here (from member 'Environment.ProcessId')")]
    [InlineData(
        "sealed unsafe class C : IDisposable { private delegate* unmanaged<void> _f; public void Dispose() { } }",
        "field 'C._f' carries the native value 'delegate* unmanaged<void>': not created here (no native call in 'C' writes it); not released in Dispose (no close, free or release of it runs in 'C.Dispose'); a library handle, or an export of one, is kept for the whole process only in a field of its library's owner class in the native owner table (an instance field only in the owner service registered Shared)")]
    [InlineData("struct S { public nint V; }", "field 'S.V' carries the native value 'nint': a struct that is not a [StructLayout] native struct is not the one class that creates and releases it")]
    [InlineData("class C { nint H => 0; }", "property 'C.H' carries the native value 'nint': " + OnlyAPrivateField)]
    [InlineData("class C { List<nint> All { get; } = new(); }", "property 'C.All' carries the native value 'List<nint>': " + OnlyAPrivateField)]
    [InlineData("class C { void Use(nint h) { } }", "parameter 'h' of 'C.Use(nint)' carries the native value 'nint': " + OnlyAPrivateField)]
    [InlineData("class C { nint Get() => 0; }", "return type 'C.Get' carries the native value 'nint': " + OnlyAPrivateField)]
    [InlineData("unsafe class C { byte* Get() => null; }", "return type 'C.Get' carries the native value 'byte*': " + OnlyAPrivateField)]
    [InlineData("class C { (nint, int) Get() => default; }", "return type 'C.Get' carries the native value '(nint, int)': " + OnlyAPrivateField)]
    [InlineData("record R(nint Value);", "record member 'R.Value' carries the native value 'nint': " + OnlyAPrivateField)]
    [InlineData("interface I { nint Get(); }", "interface member 'I.Get' carries the native value 'nint': " + OnlyAPrivateField)]
    [InlineData("class D : List<nint> { }", "base type 'D' carries the native value 'List<nint>': " + OnlyAPrivateField)]
    [InlineData("delegate void Callback(nint h);", "parameter 'Callback' carries the native value 'nint': " + OnlyAPrivateField)]
    public async Task ANativeValueOutsideItsOwnersPrivateField_IsReported(string code, string message) =>
        Assert.Equal(message, Assert.Single(await RunAsync(code)));

    [Fact]
    public async Task AValueTheClassWasHanded_IsReportedAtTheFieldAndTheParameter()
    {
        string[] messages = await RunAsync("sealed class C : IDisposable { private nint _h; public C(nint h) { _h = h; } public void Dispose() { Native.Close(_h); } }");

        Assert.Equal(
            new[]
            {
                "field 'C._h' carries the native value 'nint': not created here (from parameter 'h')",
                "parameter 'h' of 'C.C(nint)' carries the native value 'nint': " + OnlyAPrivateField,
            },
            messages);
    }

    [Fact]
    public async Task AStaticFieldOutsideANativeOwner_IsReportedAsNotTheProcessLifetimeOwner()
    {
        string message = Assert.Single(await RunAsync("static class C { private static nint _library = NativeLibrary.Load(\"native\"); }"));

        Assert.EndsWith("a library handle, or an export of one, is kept for the whole process only in a field of its library's owner class in the native owner table (an instance field only in the owner service registered Shared)", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANativeCallback_IsReportedAsNotAPInvokeDeclaration()
    {
        string message = Assert.Single(await RunAsync("static class C { [UnmanagedCallersOnly] static void OnEvent(nint context) { } }"));

        Assert.Equal("parameter 'context' of 'C.OnEvent(nint)' carries the native value 'nint': a native callback ([UnmanagedCallersOnly]) is not a P/Invoke declaration; " + OnlyAPrivateField, message);
    }

    [Theory]
    [InlineData("sealed class C : IDisposable { private nint _h = Native.Open(); public void Dispose() { Native.Close(_h); } }")]
    [InlineData("sealed class C : IDisposable { private nint _h; public C() { Native.OpenInto(out _h); } public void Dispose() => Release(); private void Release() { Native.Close(_h); _h = 0; } }")]
    [InlineData("class C : IDisposable { private nint _h; public C() { nint opened = Native.Open(); _h = opened; } public void Dispose() { Dispose(true); } protected virtual void Dispose(bool disposing) { Native.Close(_h); } }")]
    [InlineData("sealed unsafe class C : IDisposable { private byte* _data = Native.Map(); public void Dispose() { Native.Free(_data); } }")]
    [InlineData("sealed class C : IDisposable { private nint _buffer = Marshal.AllocHGlobal(8); public void Dispose() { Marshal.FreeHGlobal(_buffer); } }")]
    public async Task TheOwnersPrivateField_CreatedByANativeCallAndReleasedInDispose_IsNotReported(string code) =>
        Assert.Empty(await RunAsync(code));

    [Fact]
    public async Task AFieldReleasedInAPublicClose_IsReleasedInDispose_AsCA2213CountsCloseAsADisposeMethod() =>
        Assert.Empty(await RunAsync("sealed class C : IDisposable { private nint _h = Native.Open(); public void Close() { Native.Close(_h); } public void Dispose() { } }"));

    [Fact]
    public async Task AValueCreatedThroughAHelper_IsTheFieldsOwnButTheHelpersReturnIsReported()
    {
        string message = Assert.Single(await RunAsync("sealed class C : IDisposable { private nint _h = Open(); public void Dispose() { Native.Close(_h); } private static nint Open() => Native.Open(); }"));

        Assert.Equal("return type 'C.Open' carries the native value 'nint': " + OnlyAPrivateField, message);
    }

    [Theory]
    [InlineData("[StructLayout(LayoutKind.Sequential)] struct Header { public nint Handle; public int Size; }")]
    [InlineData("[StructLayout(LayoutKind.Explicit)] struct Overlay { [FieldOffset(0)] public nint Handle; }")]
    [InlineData("class C { void Use() { nint h = Native.Open(); Native.Close(h); } }")]
    [InlineData("class C { void Use() { Close(Native.Open()); static void Close(nint h) => Native.Close(h); } }")]
    [InlineData("class C { void Use() { Action<nint> close = h => Native.Close(h); close(Native.Open()); } }")]
    [InlineData("class C { const int Size = 8; }")]
    public async Task PInvokeDeclarationsNativeStructsAndLocals_AreNotReported(string code) =>
        Assert.Empty(await RunAsync(code));

    [Fact]
    public async Task ANativeOwnersProcessLifetimeHandles_AreNotReported()
    {
        const string members = """
                    private static nint _library = NativeLibrary.Load("libasound.so.2");
                    private delegate* unmanaged<void> _open = (delegate* unmanaged<void>)NativeLibrary.GetExport(_library, "snd_pcm_open");
            """;

        Assert.Empty(await RunInRegistrationAsync(members, shared: true));
    }

    [Fact]
    public async Task ANativeOwnersStaticFieldHoldingAConstantSentinel_IsNotReported()
    {
        const string members = """
                    private static readonly IntPtr NoUser = new(-1);
            """;
        string source = NativeOwnerFixture.Subject(NativeOwnerFixture.AlsaOwner, members);

        Assert.Empty(await RunAsync(source, NativeOwnerFixture.NativeAssembly));
    }

    [Fact]
    public async Task ANativeOwnersStaticFieldHoldingAnythingButALibraryHandleOrExport_IsReported()
    {
        const string members = """
                    private static nint _memory = Marshal.AllocHGlobal(16);
            """;
        string source = NativeOwnerFixture.Subject(NativeOwnerFixture.AlsaOwner, members);

        Assert.Single(await RunAsync(source, NativeOwnerFixture.NativeAssembly));
    }

    [Fact]
    public async Task ALibraryHandleTheOneOwnerServicesInstanceFieldKeeps_IsNotReported() =>
        Assert.Empty(await RunInRegistrationAsync(LoadsIntoInstanceField, shared: true));

    [Fact]
    public async Task ALibraryHandleAPerUseOwnersInstanceFieldKeeps_IsReported() =>
        Assert.Single(await RunInRegistrationAsync(LoadsIntoInstanceField, shared: false));

    [Fact]
    public async Task ALibraryHandleANonOwnersInstanceFieldKeeps_IsReported() =>
        Assert.Single(await RunAsync(NativeOwnerFixture.Subject(string.Empty, LoadsIntoInstanceField), NativeOwnerFixture.NativeAssembly));

    [Fact]
    public async Task AnAllocationTheOneOwnerServicesInstanceFieldKeeps_IsReported() =>
        Assert.Single(await RunInRegistrationAsync("        private nint _memory;\n        public void Take() { _memory = Marshal.AllocHGlobal(16); }", shared: true));

    [Fact]
    public async Task ALibraryHandleAnUnregisteredOwnersInstanceFieldKeeps_IsReported() =>
        Assert.Single(await RunAsync(NativeOwnerFixture.Subject(NativeOwnerFixture.AlsaOwner, LoadsIntoInstanceField), NativeOwnerFixture.NativeAssembly));

    [Theory]
    [InlineData("static ")]
    [InlineData("")]
    public async Task ANativeOwnersFieldCopiedFromAnotherFieldOfTheClass_IsReported(string modifier)
    {
        string members = $$"""
                    private {{modifier}}nint _scratch = Marshal.AllocHGlobal(16);
                    private {{modifier}}nint _kept;
                    public void Keep() { _kept = _scratch; }
            """;

        string[] reported = await RunInRegistrationAsync(members, shared: true);

        Assert.Contains(reported, message => message.StartsWith("field 'Subject._kept'", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("_library = (nint)(-1)")]
    [InlineData("_library = -1")]
    [InlineData("_library = new IntPtr(-1)")]
    [InlineData("_ = System.Threading.Interlocked.Exchange(ref _library, (nint)(-1))")]
    [InlineData("System.Threading.Volatile.Write(ref _library, (nint)(-1))")]
    public async Task ALibraryHandleFieldAlsoResetToAConstantSentinel_IsKeptForTheProcess(string reset)
    {
        string members = $$"""
                    private static nint _library = NativeLibrary.Load("libasound.so.2");
                    public void Forget() { {{reset}}; }
            """;

        Assert.Empty(await RunAsync(NativeOwnerFixture.Subject(NativeOwnerFixture.AlsaOwner, members), NativeOwnerFixture.NativeAssembly));
    }

    [Fact]
    public async Task ANonProductionAssembly_IsNotRead() =>
        Assert.Empty(await RunAsync(Natives + "class C { public nint H; }", "Denice.Product.Tests"));

    private static Task<string[]> RunAsync(string code) => RunAsync(Natives + code, Production);

    private static async Task<string[]> RunAsync(string source, string assemblyName, string path = "")
    {
        string yaml = string.Join(
            "\n",
            "binaries:",
            "  - name: " + assemblyName,
            "    type: " + (assemblyName.EndsWith(".Tests", StringComparison.Ordinal) ? "test" : "production"),
            "    language: dotnet",
            "    references: []",
            "    internalsVisibleTo: []");
        Compilation compilation = await DisposeOwnedObjectsRunner.CompileAsync(source, assemblyName, allowUnsafe: true, path).ConfigureAwait(false);
        ImmutableArray<Diagnostic> diagnostics = await DisposeOwnedObjectsRunner.RunAsync(
            new NativeValueConfinementAnalyzer(NativeOwnerFixture.Table),
            compilation,
            ImmutableArray.Create<AdditionalText>(new InMemoryText("/repo/eng/obj/" + BinaryCategories.FileName, yaml))).ConfigureAwait(false);
        Assert.DoesNotContain(diagnostics, diagnostic => string.Equals(diagnostic.Id, "AD0001", StringComparison.Ordinal));
        Diagnostic[] ours = diagnostics.Where(diagnostic => string.Equals(diagnostic.Id, NativeValueConfinementAnalyzer.DiagnosticId, StringComparison.Ordinal)).ToArray();
        foreach (Diagnostic diagnostic in ours)
        {
            diagnostic.AssertReported(NativeValueConfinementAnalyzer.DiagnosticId, DiagnosticSeverity.Info);
        }

        return ours.Select(diagnostic => diagnostic.Message()).OrderBy(message => message, StringComparer.Ordinal).ToArray();
    }

    private static Task<string[]> RunInRegistrationAsync(string members, bool shared) =>
        RunAsync(
            NativeOwnerFixture.RegisteredSubject(NativeOwnerFixture.AlsaOwner, members, shared),
            NativeOwnerFixture.NativeAssembly,
            "src/" + NativeOwnerFixture.NativeAssembly + "/Registration.cs");
}
