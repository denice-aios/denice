// Copyright (c) Denice.ai. All rights reserved.

using System.Linq;
using System.Threading.Tasks;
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
    private const string Production = "Denice.Product";
    private const string OnlyAPrivateField = "only a private field of the one class that creates and releases it may hold a native value";

    // The native library every case calls: P/Invoke declarations, which the rule never reports.
    private const string Natives = """
        using System;
        using System.Collections.Generic;
        using System.Runtime.InteropServices;

        internal static unsafe class Native
        {
            [DllImport("native")]
            internal static extern nint Open();

            [DllImport("native")]
            internal static extern void Close(nint handle);

            [DllImport("native")]
            internal static extern void OpenInto(out nint handle);

            [DllImport("native")]
            internal static extern byte* Map();

            [DllImport("native")]
            internal static extern void Free(byte* data);
        }

        """;

    private const string HandleUsing = "using Denice.Abstractions.Contracts;\n";

    // Denice's own Handle records, as Denice.Abstractions declares them.
    private const string HandleContracts = """
        namespace Denice.Abstractions.Contracts
        {
            public abstract record Handle;

            public abstract record Handle<T>(T Value) : Handle
                where T : notnull;
        }

        """;

    [Theory]
    [InlineData("class C { internal nint _h; }", "field 'C._h' carries the native value 'nint': not private (it is internal)")]
    [InlineData("class C { public nuint H; }", "field 'C.H' carries the native value 'nuint': not private (it is public)")]
    [InlineData("class C { private nint _h = Native.Open(); }", "field 'C._h' carries the native value 'nint': not released in Dispose ('C' is not IDisposable)")]
    [InlineData(
        "sealed class C : IDisposable { private nint _h = Native.Open(); public void Close() { Native.Close(_h); } public void Dispose() { } }",
        "field 'C._h' carries the native value 'nint': not released in Dispose (no close, free or release of it runs in 'C.Dispose')")]
    [InlineData(
        "sealed class C : IDisposable { private nint _h; public void Dispose() { Native.Close(_h); } }",
        "field 'C._h' carries the native value 'nint': not created here (no native call in 'C' writes it)")]
    [InlineData(
        "sealed class C : IDisposable { private nint _h = Environment.ProcessId; public void Dispose() { Native.Close(_h); } }",
        "field 'C._h' carries the native value 'nint': not created here (from member 'Environment.ProcessId')")]
    [InlineData(
        "sealed unsafe class C : IDisposable { private delegate* unmanaged<void> _f; public void Dispose() { } }",
        "field 'C._f' carries the native value 'delegate* unmanaged<void>': not created here (no native call in 'C' writes it); not released in Dispose (no close, free or release of it runs in 'C.Dispose'); a static or function pointer is kept for the whole process only by its library's owner class in the native owner table")]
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

        Assert.EndsWith("a static or function pointer is kept for the whole process only by its library's owner class in the native owner table", message, StringComparison.Ordinal);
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
        string source = NativeOwnerFixture.Subject(NativeOwnerFixture.AlsaOwner, members);

        Assert.Empty(await RunAsync(source, NativeOwnerFixture.NativeAssembly));
    }

    [Theory]
    [InlineData("class C { void Use(Handle h) { } }", "parameter 'h' of 'C.Use(Handle)' carries the native value 'Handle': " + OnlyAPrivateField)]
    [InlineData("class C { Handle? Get() => null; }", "return type 'C.Get' carries the native value 'Handle?': " + OnlyAPrivateField)]
    [InlineData("class C { Handle H => null!; }", "property 'C.H' carries the native value 'Handle': " + OnlyAPrivateField)]
    [InlineData("class C { Dictionary<Handle, int> Map { get; } = new(); }", "property 'C.Map' carries the native value 'Dictionary<Handle, int>': " + OnlyAPrivateField)]
    [InlineData("interface I { void Use(Handle h); }", "interface member 'h' of 'I.Use(Handle)' carries the native value 'Handle': " + OnlyAPrivateField)]
    [InlineData("sealed class State { } sealed record StateBox(State Value) : Handle<State>(Value);", "record member 'StateBox' carries the native value 'Handle<State>': " + OnlyAPrivateField)]
    [InlineData("sealed class C { private Handle? _h; }", "field 'C._h' carries the native value 'Handle?': not created here (no native call in 'C' writes it); not released in Dispose ('C' is not IDisposable)")]
    public async Task ADeniceHandle_IsANativeValue(string code, string message) =>
        Assert.Equal(message, Assert.Single(await RunWithHandlesAsync(code)));

    [Fact]
    public async Task AHandleRecordOfANativeValue_IsReportedOnceThroughItsBase() =>
        Assert.Equal(
            "record member 'Box' carries the native value 'Handle<nint>': " + OnlyAPrivateField,
            Assert.Single(await RunWithHandlesAsync("sealed record Box(nint Value) : Handle<nint>(Value);")));

    [Fact]
    public async Task TheGenericHandleRecordItself_IsReportedThroughItsBase() =>
        Assert.Contains(
            "record member 'Handle<T>' carries the native value 'Handle': " + OnlyAPrivateField,
            await RunAsync(HandleUsing + Natives + HandleContracts, Production));

    [Fact]
    public async Task ANonProductionAssembly_IsNotRead() =>
        Assert.Empty(await RunAsync(Natives + "class C { public nint H; }", "Denice.Product.Tests"));

    private static Task<string[]> RunAsync(string code) => RunAsync(Natives + code, Production);

    private static Task<string[]> RunAsync(string source, string assemblyName) =>
        ReportRuleRunner.RunAsync(new NativeValueConfinementAnalyzer(NativeOwnerFixture.Table), NativeValueConfinementAnalyzer.DiagnosticId, source, assemblyName);

    // Every Handle case reads the contracts' own declarations too; their findings (the generic record's base) are shown by
    // TheGenericHandleRecordItself_IsReportedThroughItsBase and left out here.
    private static async Task<string[]> RunWithHandlesAsync(string code) =>
        (await RunAsync(HandleUsing + Natives + HandleContracts + code, Production).ConfigureAwait(false))
            .Where(message => !message.StartsWith("record member 'Handle<T>'", StringComparison.Ordinal))
            .ToArray();
}
