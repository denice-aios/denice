// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Threading.Tasks;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;
using Xunit;
using static Denice.Analyzers.Tests.NativeOwnerFixture;

namespace Denice.Analyzers.Tests;

/// <summary>
/// The native owner table's six native-use shapes, enforced by DN0101 in every assembly: each shape is legal only inside its library's owner class, in that owner's assembly. Run against the
/// fixture table, since the production table holds only the shared POSIX libc row until the per-OS owners land.
/// </summary>
public class NativeOwnerRuleTests
{
    private const string AlsaImport = """
                [DllImport("libasound.so.2", EntryPoint = "snd_pcm_close")]
                private static extern int Close(IntPtr pcm);
                public int Run() => Close(IntPtr.Zero);
        """;

    private const string MarshalUse = """
                public int Size() => Marshal.SizeOf<int>();
        """;

    private const string ExportLookup = """
                public IntPtr Export(IntPtr handle) => NativeLibrary.GetExport(handle, "snd_pcm_open");
        """;

    private const string FunctionPointerCall = """
                public int Call(delegate* unmanaged<int> target) => target();
        """;

    private const string CallbackAddress = """
                [UnmanagedCallersOnly]
                private static int Callback() => 0;
                public nint Address() => (nint)(delegate* unmanaged<int>)&Callback;
        """;

    private const string WrappersCreation = """
                public object Make() => new Fixture.Wrappers();
        """;

    private const string StrategyWrappersCreation = """
                public object Make() => new System.Runtime.InteropServices.Marshalling.StrategyBasedComWrappers();
        """;

    // A ComWrappers subclass declared beside the subject; declaring it is not a native use, creating it is.
    private const string WrappersDeclaration = """

        namespace Fixture
        {
            using System;
            using System.Collections;
            using System.Runtime.InteropServices;

            public sealed unsafe class Wrappers : ComWrappers
            {
                protected override ComInterfaceEntry* ComputeVtables(object obj, CreateComInterfaceFlags flags, out int count)
                {
                    count = 0;
                    return null;
                }

                protected override object CreateObject(IntPtr externalComObject, CreateObjectFlags flags) => null;

                protected override void ReleaseObjects(IEnumerable objects)
                {
                }
            }
        }
        """;

    /// <summary>Gets every shape that is legal inside any native owner class: Marshal, a NativeLibrary member other than a load, a function-pointer call, a callback address, and a ComWrappers creation.</summary>
    public static TheoryData<string> AnyOwnerShapes { get; } = new()
    {
        MarshalUse,
        ExportLookup,
        FunctionPointerCall,
        CallbackAddress,
        WrappersCreation,
        StrategyWrappersCreation,
    };

    [Theory]
    [MemberData(nameof(AnyOwnerShapes))]
    public async Task AnyOwnerShape_InsideANativeOwnerClassInItsAssembly_IsAllowed(string members)
    {
        Assert.Empty(await RunDn0101Async(Subject(AlsaOwner, members) + WrappersDeclaration, NativeAssembly));
        Assert.Empty(await RunDn0101Async(Subject(GstOwner, members) + WrappersDeclaration, NativeAssembly));
    }

    [Theory]
    [MemberData(nameof(AnyOwnerShapes))]
    public async Task AnyOwnerShape_InASiblingClass_IsReported(string members) =>
        AssertSingleNativeOwnerDiagnostic(await RunDn0101Async(Subject(string.Empty, members) + WrappersDeclaration, NativeAssembly));

    [Theory]
    [MemberData(nameof(AnyOwnerShapes))]
    public async Task AnyOwnerShape_InTheOwnerClassCompiledIntoAnotherAssembly_IsReported(string members)
    {
        AssertSingleNativeOwnerDiagnostic(await RunDn0101Async(Subject(AlsaOwner, members) + WrappersDeclaration, OtherNativeAssembly));
        AssertSingleNativeOwnerDiagnostic(await RunDn0101Async(Subject(AlsaOwner, members) + WrappersDeclaration, CleanAssembly));
    }

    [Fact]
    public async Task PInvoke_InItsLibrarysOwnerClass_IsAllowed() =>
        Assert.Empty(await RunDn0101Async(Subject(AlsaOwner, AlsaImport), NativeAssembly));

    [Theory]
    [InlineData("", NativeAssembly)]
    [InlineData(PatcherOwner, NativeAssembly)]
    [InlineData(GstOwner, NativeAssembly)]
    [InlineData(AlsaOwner, OtherNativeAssembly)]
    [InlineData(AlsaOwner, CleanAssembly)]
    public async Task PInvoke_OutsideItsLibrarysOwnerClassOrAssembly_ReportsTheDeclarationAndTheCall(string owner, string assembly)
    {
        string source = Subject(owner, AlsaImport);
        ImmutableArray<Diagnostic> diagnostics = await RunDn0101Async(source, assembly);

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal(OsDivergentFilesystemOnlyInCrossPlatformAnalyzer.DiagnosticId, diagnostic.Id));
        Assert.Contains(diagnostics, diagnostic => AnalyzerRunner.SpanText(source, diagnostic).StartsWith("DllImport", StringComparison.Ordinal));
        Assert.Contains(diagnostics, diagnostic => string.Equals(AnalyzerRunner.SpanText(source, diagnostic), "Close(IntPtr.Zero)", StringComparison.Ordinal));
        Assert.All(diagnostics, diagnostic => Assert.Contains(AlsaOwner, diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("mprotect", false)]
    [InlineData("getpagesize", false)]
    [InlineData("unlink", true)]
    public async Task UmbrellaLibrary_OnlyTheOwnedSymbolFamilyIsLegalInItsOwner(string entryPoint, bool reported)
    {
        string members = $$"""
                    [DllImport("libc.so.6", EntryPoint = "{{entryPoint}}")]
                    private static extern int Native();
                    public int Run() => Native();
            """;

        ImmutableArray<Diagnostic> diagnostics = await RunDn0101Async(Subject(PatcherOwner, members), NativeAssembly);

        Assert.Equal(reported ? 2 : 0, diagnostics.Length);
    }

    [Fact]
    public async Task PInvoke_OfALibraryWithNoRow_IsReportedEvenInAnOwnerClass()
    {
        string members = """
                    [DllImport("libunowned.so.1")]
                    private static extern int Native();
                    public int Run() => Native();
            """;

        ImmutableArray<Diagnostic> diagnostics = await RunDn0101Async(Subject(AlsaOwner, members), NativeAssembly);

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Contains("no owner", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(AlsaOwner, "NativeLibrary.Load(\"libasound.so.2\")", false)]
    [InlineData(AlsaOwner, "NativeLibrary.TryLoad(\"libasound.so.2\", out _) ? IntPtr.Zero : IntPtr.Zero", false)]
    [InlineData(PatcherOwner, "NativeLibrary.Load(\"libc.so.6\")", false)]
    [InlineData(AlsaOwner, "NativeLibrary.Load(\"libgstreamer-1.0.so.0\")", true)]
    [InlineData(AlsaOwner, "NativeLibrary.Load(\"libunowned.so.1\")", true)]
    [InlineData(AlsaOwner, "NativeLibrary.Load(path)", true)]
    [InlineData(GstOwner, "NativeLibrary.Load(path)", false)]
    [InlineData(GstOwner, "NativeLibrary.Load(\"libgstreamer-1.0.so.0\")", false)]
    [InlineData(GstOwner, "NativeLibrary.Load(\"libasound.so.2\")", true)]
    [InlineData("", "NativeLibrary.Load(\"libasound.so.2\")", true)]
    [InlineData("", "NativeLibrary.Load(path)", true)]
    public async Task LibraryLoad_NamesTheOwnersOwnLibraryAsAConstant_UnlessItsRowLoadsAPackagedLibrary(string owner, string load, bool reported)
    {
        string members = "            public IntPtr Load(string path) => " + load + ";";

        ImmutableArray<Diagnostic> diagnostics = await RunDn0101Async(Subject(owner, members), NativeAssembly);

        Assert.Equal(reported ? 1 : 0, diagnostics.Length);
    }

    [Fact]
    public async Task ProductionTable_InACleanAssembly_ReportsEveryNativeShape()
    {
        // The production table has no rows yet, so in an enforced assembly with no native code every shape is reported —
        // including a P/Invoke declaration, NativeLibrary, function pointers, callback addresses and ComWrappers.
        string source = Subject(string.Empty, MarshalUse + ExportLookup + FunctionPointerCall + CallbackAddress + WrappersCreation + AlsaImport) + WrappersDeclaration;

        ImmutableArray<Diagnostic> diagnostics = await AnalyzerRunner.RunAsync(
            new OsDivergentFilesystemOnlyInCrossPlatformAnalyzer(), source, CleanAssembly, allowUnsafe: true);

        Assert.Equal(7, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Equal(OsDivergentFilesystemOnlyInCrossPlatformAnalyzer.DiagnosticId, diagnostic.Id));
    }

    [Fact]
    public async Task GeneratedCode_IsNotAnalyzed()
    {
        string source = "// <auto-generated/>" + Environment.NewLine + Subject(string.Empty, MarshalUse + FunctionPointerCall);

        Assert.Empty(await RunDn0101Async(source, CleanAssembly));
    }

    [Theory]
    [InlineData("Denice.Engine")]
    [InlineData("Denice.CrossPlatform")]
    [InlineData("Denice.Tests")]
    [InlineData("Denice.CrossPlatform.Posix")]
    [InlineData("Denice.CrossPlatform.MacOS")]
    [InlineData("Denice.CrossPlatform.Windows")]
    [InlineData("Denice.CrossPlatform.Linux")]
    [InlineData("Denice.CrossPlatform.Tests")]
    [InlineData("Denice.CrossPlatform.MacOS.Hardware")]
    [InlineData("Denice.CrossPlatform.MacOS.Native")]
    [InlineData("Denice.CrossPlatform.Windows.Native")]
    [InlineData("Denice.CrossPlatform.Linux.Native")]
    [InlineData("Denice.CrossPlatform.Windows.Hardware")]
    [InlineData("Denice.CrossPlatform.Linux.Hardware")]
    public async Task EveryAssembly_BothRulesReportAFunctionPointerCallAndALoadOutsideAnOwner(string assemblyName)
    {
        // There is no per-assembly switch: the native owner table (DN0101) and DN0105 apply in every assembly.
        const string shapes = """
                    public int Call(delegate* unmanaged<int> target) => target();
                    public System.IntPtr Load() => NativeLibrary.Load("libanything.so");
            """;
        string source = Subject(string.Empty, shapes);

        ImmutableArray<Diagnostic> nativeUses = await AnalyzerRunner.RunAsync(new OsDivergentFilesystemOnlyInCrossPlatformAnalyzer(), source, assemblyName, allowUnsafe: true);
        ImmutableArray<Diagnostic> unsafeCode = await AnalyzerRunner.RunAsync(new UnsafeOnlyInNativeOwnerAnalyzer(), source, assemblyName, allowUnsafe: true);

        Assert.Equal(2, nativeUses.Length);
        Assert.All(nativeUses, diagnostic => Assert.Equal(OsDivergentFilesystemOnlyInCrossPlatformAnalyzer.DiagnosticId, diagnostic.Id));
        Assert.Equal(2, unsafeCode.Length);
        Assert.All(unsafeCode, diagnostic => Assert.Equal(UnsafeOnlyInNativeOwnerAnalyzer.DiagnosticId, diagnostic.Id));
    }

    private static Task<ImmutableArray<Diagnostic>> RunDn0101Async(string source, string assemblyName) =>
        NativeOwnerFixture.RunAsync(new OsDivergentFilesystemOnlyInCrossPlatformAnalyzer(Table), source, assemblyName);

    private static void AssertSingleNativeOwnerDiagnostic(ImmutableArray<Diagnostic> diagnostics)
    {
        Diagnostic diagnostic = Assert.Single(diagnostics);
        Assert.Equal(OsDivergentFilesystemOnlyInCrossPlatformAnalyzer.DiagnosticId, diagnostic.Id);
        Assert.Contains("native owner class", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }
}
