// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// DN0117, callback hand-off: every native parameter and native return of a native callback (an [UnmanagedCallersOnly]
/// method, or a delegate passed to native code as a function pointer) is reported with what the callback does with it:
/// (a) stays at the boundary, (b) converted to a managed value, (c) kept inside the owner class, not converted, or (d) leaks
/// to managed code, naming the receivers. A method that is not a callback and a non-production assembly are shown silent.
/// </summary>
public class CallbackHandoffAnalyzerTests
{
    private const string Production = "Denice.Product";

    // The native library, the managed receivers and the callbacks' owner class the cases are written into.
    private const string Source = """
        using System;
        using System.Collections.Generic;
        using System.Runtime.InteropServices;
        using System.Threading;

        internal static unsafe partial class Native
        {
            [DllImport("native")]
            internal static extern void Use(nint handle);

            [DllImport("native")]
            internal static extern nint Open();

            [DllImport("native")]
            internal static extern void Register(Callback callback);
        }

        internal delegate void Callback(nint context);

        internal interface ITarget
        {
            bool OnError(nint display, byte code);
        }

        internal sealed class Other
        {
            internal static void Take(nint handle) { }

            internal static nint Give() => 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct Event
        {
            public nint Window;
            public int Code;
        }

        internal static unsafe class Owner
        {
            private static ITarget target;
            private static nint slot;
            private static Action<nint> action;
            private static Dictionary<nint, int> known = new();

            private static void Keep(nint handle) { }

            private static nint Kept() => slot;

        """;

    [Theory]
    [InlineData("[UnmanagedCallersOnly] static void On(nint context) => Native.Use(context);", "'context' (nint)", "passed to native call 'Native.Use'")]
    [InlineData("[UnmanagedCallersOnly] static void On(nint context) { }", "'context' (nint)", "not used")]
    [InlineData("[UnmanagedCallersOnly] static void On(nint context) { if (context == 0) { return; } Native.Use(context); }", "'context' (nint)", "compared ; passed to native call 'Native.Use'")]
    [InlineData("[UnmanagedCallersOnly] static void On(byte* data) { *data = 1; }", "'data' (byte*)", "written to native memory")]
    [InlineData("[UnmanagedCallersOnly] static void On(nint context) { nint copy = context; Native.Use(copy); }", "'context' (nint)", "passed to native call 'Native.Use'")]
    [InlineData("[UnmanagedCallersOnly] static void On(delegate* unmanaged<void> next) => next();", "'next' (delegate* unmanaged<void>)", "called as a native function pointer")]
    public async Task AValueUsedOnlyInNativeCalls_StaysAtTheBoundary(string callback, string parameter, string uses) =>
        Assert.Equal(
            "parameter " + parameter + " of callback 'Owner.On': (a) stays at the boundary | receivers: none | uses: " + uses,
            Assert.Single(await RunAsync(callback)));

    [Theory]
    [InlineData("[UnmanagedCallersOnly] static void On(nint context) { if (GCHandle.FromIntPtr(context).Target is ITarget t) { t.OnError(0, 1); } }", "'context' (nint)", "converted by 'GCHandle.FromIntPtr'")]
    [InlineData("[UnmanagedCallersOnly] static void On(byte* error) { target.OnError(0, error[32]); }", "'error' (byte*)", "read through the pointer as 'byte'")]
    [InlineData("[UnmanagedCallersOnly] static void On(nint text) { Console.WriteLine(Marshal.PtrToStringUTF8(text)); }", "'text' (nint)", "converted by 'Marshal.PtrToStringUTF8'")]
    [InlineData("[UnmanagedCallersOnly] static void On(nuint bytes) { Console.WriteLine((int)bytes); }", "'bytes' (nuint)", "cast to 'int'")]
    [InlineData("[UnmanagedCallersOnly] static void On(Event* e) { Console.WriteLine(e->Code); }", "'e' (Event*)", "member 'Event.Code' read as 'int'")]
    [InlineData("[UnmanagedCallersOnly] static void On(byte* info) { Console.WriteLine(Marshal.PtrToStringUTF8(*(nint*)(info + 8))); }", "'info' (byte*)", "converted by 'Marshal.PtrToStringUTF8'")]
    public async Task AValueConvertedBeforeAnyHandOff_IsConverted(string callback, string parameter, string uses) =>
        Assert.Equal(
            "parameter " + parameter + " of callback 'Owner.On': (b) converted to a managed value | receivers: none | uses: " + uses,
            Assert.Single(await RunAsync(callback)));

    [Fact]
    public async Task AValuePassedRawToAnotherMethodOfTheOwner_IsKeptInsideTheOwner() =>
        Assert.Equal(
            "parameter 'context' (nint) of callback 'Owner.On': (c) kept inside owner, not converted | receivers: Owner.Keep (c) | uses: passed raw to 'Owner.Keep' ; passed to native call 'Native.Use'",
            Assert.Single(await RunAsync("[UnmanagedCallersOnly] static void On(nint context) { Keep(context); Native.Use(context); }")));

    [Theory]
    [InlineData("[UnmanagedCallersOnly] static void On(nint display, byte* error) { _ = target.OnError(display, error[32]); }", "ITarget.OnError", "passed raw to 'ITarget.OnError'")]
    [InlineData("[UnmanagedCallersOnly] static void On(nint display, byte* error) { Other.Take(display); }", "Other.Take", "passed raw to 'Other.Take'")]
    [InlineData("[UnmanagedCallersOnly] static void On(nint display, byte* error) { action(display); }", "Action<nint>", "passed raw to delegate 'Action<nint>'")]
    [InlineData("[UnmanagedCallersOnly] static void On(nint display, byte* error) { slot = display; }", "Owner.slot", "stored in static slot 'Owner.slot'")]
    [InlineData("[UnmanagedCallersOnly] static void On(nint display, byte* error) { Volatile.Write(ref slot, display); }", "Owner.slot", "stored in static slot 'Owner.slot'")]
    [InlineData("[UnmanagedCallersOnly] static void On(nint display, byte* error) { known.Add(display, 1); }", "Dictionary<nint, int>.Add", "passed raw to 'Dictionary<nint, int>.Add'")]
    [InlineData("[UnmanagedCallersOnly] static void On(nint display, byte* error) { Action run = () => Native.Use(display); run(); }", "a lambda in Owner.On", "captured by 'a lambda in Owner.On'")]
    public async Task AValuePassedRawOutsideTheOwner_LeaksToManagedCode(string callback, string receiver, string use)
    {
        string display = (await RunAsync(callback)).Single(message => message.StartsWith("parameter 'display'", StringComparison.Ordinal));

        Assert.Equal("parameter 'display' (nint) of callback 'Owner.On': (d) leaks to managed code | receivers: " + receiver + " (d) | uses: " + use, display);
    }

    [Fact]
    public async Task AValueKeptInsideTheOwnerAndLeaked_TakesTheWorstAndNamesEveryReceiver() =>
        Assert.Equal(
            "parameter 'context' (nint) of callback 'Owner.On': (d) leaks to managed code | receivers: Other.Take (d) ; Owner.Keep (c) | uses: passed raw to 'Owner.Keep' ; passed raw to 'Other.Take'",
            Assert.Single(await RunAsync("[UnmanagedCallersOnly] static void On(nint context) { Keep(context); Other.Take(context); }")));

    [Fact]
    public async Task AUseTheCheckCannotClassify_IsReportedWithWhy() =>
        Assert.Equal(
            "parameter 'context' (nint) of callback 'Owner.On': (?) not classified | receivers: none | uses: used in a Tuple operation",
            Assert.Single(await RunAsync("[UnmanagedCallersOnly] static void On(nint context) { var pair = (context, 1); }")));

    [Theory]
    [InlineData("[UnmanagedCallersOnly] static nint On() => Native.Open();", "(a) stays at the boundary | receivers: none | uses: native call 'Native.Open'")]
    [InlineData("[UnmanagedCallersOnly] static nint On(nint self) => self;", "(a) stays at the boundary | receivers: none | uses: the native parameter 'self'")]
    [InlineData("[UnmanagedCallersOnly] static nint On() => 0;", "(b) converted to a managed value | receivers: none | uses: a constant")]
    [InlineData("[UnmanagedCallersOnly] static nint On() => GCHandle.ToIntPtr(GCHandle.Alloc(new object()));", "(b) converted to a managed value | receivers: none | uses: made by 'GCHandle.ToIntPtr'")]
    [InlineData("[UnmanagedCallersOnly] static nint On() => Kept();", "(c) kept inside owner, not converted | receivers: Owner.Kept (c) | uses: taken raw from 'Owner.Kept'")]
    [InlineData("[UnmanagedCallersOnly] static nint On() => Other.Give();", "(d) leaks to managed code | receivers: Other.Give (d) | uses: taken raw from 'Other.Give'")]
    [InlineData("[UnmanagedCallersOnly] static nint On() => slot;", "(d) leaks to managed code | receivers: Owner.slot (d) | uses: taken raw from static slot 'Owner.slot'")]
    public async Task ANativeReturn_IsClassifiedByWhereItsValueComesFrom(string callback, string classification)
    {
        string returned = (await RunAsync(callback)).Single(message => message.StartsWith("return", StringComparison.Ordinal));

        Assert.Equal("return 'return' (nint) of callback 'Owner.On': " + classification, returned);
    }

    [Fact]
    public async Task AMethodHandedToNativeAsADelegate_IsACallback() =>
        Assert.Equal(
            "parameter 'context' (nint) of callback 'Owner.On': (d) leaks to managed code | receivers: Other.Take (d) | uses: passed raw to 'Other.Take'",
            Assert.Single(await RunAsync("static void On(nint context) => Other.Take(context); static void Start() => Native.Register(On);")));

    [Fact]
    public async Task ALambdaHandedToNative_IsACallback() =>
        Assert.Equal(
            "parameter 'context' (nint) of callback 'Owner.lambda in Start': (a) stays at the boundary | receivers: none | uses: passed to native call 'Native.Use'",
            Assert.Single(await RunAsync("static void Start() => Native.Register(context => Native.Use(context));")));

    [Fact]
    public async Task AMethodThatIsNotACallback_IsNotReported() =>
        Assert.Empty(await RunAsync("static void On(nint context) => Other.Take(context);"));

    [Fact]
    public async Task ANonProductionAssembly_IsNotRead() =>
        Assert.Empty(await RunAsync(Source + "[UnmanagedCallersOnly] static void On(nint context) => Other.Take(context); }", "Denice.Product.Tests"));

    private static Task<string[]> RunAsync(string callback) => RunAsync(Source + callback + "\n}\n", Production);

    private static Task<string[]> RunAsync(string source, string assemblyName) =>
        ReportRuleRunner.RunAsync(new CallbackHandoffAnalyzer(), CallbackHandoffAnalyzer.DiagnosticId, source, assemblyName);
}
