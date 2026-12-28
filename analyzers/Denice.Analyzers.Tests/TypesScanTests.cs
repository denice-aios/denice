// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// The types scan and join (eng/types.targets) run end to end on a small project written to a scratch folder: the
/// located-types tool the build already built (eng/obj/located-types/tool) scans it as a project's compile would, and
/// joins its facts files with a decisions file as a solution build would.
/// </summary>
public sealed class TypesScanTests : IDisposable
{
    private const string Assembly = "Denice.Sample";

    private const string Registration = """
        namespace Denice.Sample;

        using Denice.Composition;

        public static class Registration
        {
            public static void Register(Registrar r)
            {
                r.Shared<IFoo>(_ => new Foo());
                r.Shared<Bar>(_ => new Bar());
                r.Shared<IBar>(l => l.Get<Bar>());
                r.Shared<MakeBaz>(_ => x => new Baz(x));
            }
        }
        """;

    private const string Types = """
        namespace Denice.Sample;

        using Denice.Composition;

        public interface IFoo { }
        public interface IBar { }
        public delegate Baz MakeBaz(int x);
        public sealed class Foo : IFoo { }
        public sealed class Bar : IBar { }
        public sealed class Baz { private readonly int x; public Baz(int x) => this.x = x; public int X => x; }
        public sealed class Qux { public IFoo Foo() => ServiceLookup.Get<IFoo>(); }
        public static class Starts { public static Qux Make() => new Qux(); }
        """;

    private const string Resources = """
        namespace Denice.Sample;

        using System.Runtime.InteropServices;

        public enum Mode { Off, On }
        public sealed class Handle : SafeHandle { public Handle() : base(0, true) { } public override bool IsInvalid => false; protected override bool ReleaseHandle() => true; }
        public sealed class Holder : System.IDisposable { private readonly Handle handle = new(); public void Dispose() => handle.Dispose(); }
        public sealed class Keeper(Holder holder) { public int Mode() => holder.GetHashCode(); }
        public sealed class Widget { }
        public sealed class RawHandle : System.IDisposable { private nint handle; public void Dispose() => handle = 0; }
        """;

    private const string Decisions = """
        # The sample's temporary decisions.
        decisions:
          - type: Denice.Sample.Foo
            category: Locator
            commit: 1b577196
            reason: "Found by its contract."
          - type: Denice.Sample.Mode
            category: Interop
            commit: 1b577196
            reason: "Copies native constants."
          - type: Denice.Sample.Old.Widget
            category: Factory
            commit: 1b577196
          - type: Denice.Sample.Gone
            category: Callback
            commit: 0000000
            debt: "Split it."
        """;

    private const string Composition = """
        namespace Denice.Composition;

        public sealed class Resolver { public T Get<T>() => default!; }
        public sealed class Registrar
        {
            public void Shared<T>(System.Func<Resolver, T> factory) { }
            public void Add<T>(T item) { }
        }
        public static class ServiceLookup { public static T Get<T>() => default!; }
        """;

    // Native USE as the analyzers define it (NativeInteropUse): a Marshal call and a Skia GPU type (GR*) are native; a call
    // on a Skia drawing type (SK*), a CEF object or a SharpGen COM callback is not. HOLDING a native thing
    // (NativeObjectType): a field of an SKObject, a CEF object or a SharpGen COM callback is a native handle; a field of a
    // Skia or CEF struct is data.
    private const string Drawing = """
        namespace Denice.Sample;

        using SharpGen.Runtime;
        using SkiaSharp;
        using Xilium.CefGlue;

        public static class Drawing { public static void Draw(SKCanvas canvas) => canvas.DrawColor(SKColor.Empty); }
        public static class GpuDrawing { public static void Flush(GRContext context) => context.Flush(); }
        public static class Browsing { public static int Width(CefRect rect) => rect.Width; public static void Close(CefBrowserHost host) => host.CloseBrowser(); }
        public static class Marshalling { public static int Size() => System.Runtime.InteropServices.Marshal.SizeOf<int>(); }
        public sealed class Painter { private readonly SKPaint paint = new(); public SKPaint Paint => paint; }
        public sealed class GpuHolder { private readonly GRContext context = new(); public GRContext Context => context; }
        public static class Callbacks { public static void Release(CallbackBase callback) => callback.Dispose(); public static int Code(SharpGenException failure) => failure.Code; }
        public sealed class Holders(CefBrowserHost host, CallbackBase callback, CefSettings settings, CefRect rect, SKColor color)
        {
            public object[] All() => [host, callback, settings, rect, color];
        }
        """;

    // Stand-ins for the native libraries' managed surfaces, in their real namespaces and with their real shapes: Skia's
    // object base keeps its native handle in a private field and releases it (IDisposable, finalizer); CEF's browser host
    // does the same; SharpGen's COM callback keeps a GCHandle; CEF's settings and the value structs keep nothing native.
    private const string Libraries = """
        namespace SkiaSharp
        {
            public abstract class SKNativeObject : System.IDisposable { private System.IntPtr handle; public bool IsNull => handle == System.IntPtr.Zero; public void Dispose() => handle = System.IntPtr.Zero; ~SKNativeObject() => Dispose(); }
            public class SKObject : SKNativeObject { }
            public struct SKColor { public static readonly SKColor Empty; }
            public sealed class SKCanvas : SKObject { public void DrawColor(SKColor color) { } }
            public sealed class SKPaint : SKObject { }
            public sealed class GRContext : SKObject { public void Flush() { } }
        }

        namespace Xilium.CefGlue
        {
            public struct CefRect { public int Width; }
            public sealed class CefBrowserHost : System.IDisposable { private System.IntPtr _self; public void CloseBrowser() { } public void Dispose() => _self = System.IntPtr.Zero; ~CefBrowserHost() => Dispose(); }
            public sealed class CefSettings { public int LogSeverity { get; set; } }
        }

        namespace SharpGen.Runtime
        {
            public interface ICallbackable { }
            public abstract class CallbackBase : ICallbackable { private System.Runtime.InteropServices.GCHandle _thisHandle; public void Dispose() { if (_thisHandle.IsAllocated) { _thisHandle.Free(); } } }
            public sealed class SharpGenException : System.Exception { public int Code => 0; }
        }
        """;

    private static readonly string[] SampleFiles = ["Registration.cs", "Types.cs", "Resources.cs", "Drawing.cs"];

    // Under the test output folder, whose path has no symbolic link, so the tool's working folder is the same path.
    private readonly string root = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "types-scan", Guid.NewGuid().ToString("N"))).FullName;

    [Fact]
    public void Join_OfEveryExpectedOs_MarksEachClassByHowItIsMade()
    {
        Scan("osx-arm64", "production");

        string types = Join("osx-arm64");

        Assert.StartsWith("complete: true\n", types, StringComparison.Ordinal);
        Assert.Contains("{type: Denice.Sample.Bar, assembly: Denice.Sample, namespace: Denice.Sample, kind: sealed, at: src/Denice.Sample/Types.cs:9, implements: [Denice.Sample.IBar], mark: registered-by-class, made: [Shared new src/Denice.Sample/Registration.cs:10], under: [Denice.Sample.Bar, Denice.Sample.IBar]}", types, StringComparison.Ordinal);
        Assert.Contains("{type: Denice.Sample.Baz, assembly: Denice.Sample, namespace: Denice.Sample, kind: sealed, at: src/Denice.Sample/Types.cs:10, mark: made-by-maker, made: [Shared maker src/Denice.Sample/Registration.cs:12], under: [Denice.Sample.MakeBaz], fields: {data: 1}}", types, StringComparison.Ordinal);
        Assert.Contains("{type: Denice.Sample.Qux, assembly: Denice.Sample, namespace: Denice.Sample, kind: sealed, at: src/Denice.Sample/Types.cs:11, mark: unregistered-service-work, lookups: 1, newAt: [src/Denice.Sample/Types.cs:12]}", types, StringComparison.Ordinal);
    }

    [Fact]
    public void Join_OfEveryType_ListsTheOnesNoServiceWorkTouchesToo()
    {
        Scan("osx-arm64", "production");

        string types = Join("osx-arm64");

        Assert.Contains("{type: Denice.Sample.IFoo, assembly: Denice.Sample, namespace: Denice.Sample, kind: interface, at: src/Denice.Sample/Types.cs:5}", types, StringComparison.Ordinal);
        Assert.Contains("{type: Denice.Sample.MakeBaz, assembly: Denice.Sample, namespace: Denice.Sample, kind: delegate, at: src/Denice.Sample/Types.cs:7,", types, StringComparison.Ordinal);
        Assert.Contains("{type: Denice.Sample.Widget, assembly: Denice.Sample, namespace: Denice.Sample, kind: sealed, at: src/Denice.Sample/Resources.cs:9}", types, StringComparison.Ordinal);
        Assert.Contains("report:\n  types: 23\n  byRule: 8\n  byDecision: 1\n  uncategorized: 14\n  decisions: 4\n  decisionsARuleMakes: 0\n", types, StringComparison.Ordinal);
    }

    [Fact]
    public void EnumRule_TakesAnEnumBeforeAnyDecision()
    {
        Scan("osx-arm64", "production");

        string types = Join("osx-arm64");

        Assert.Contains("{type: Denice.Sample.Mode, assembly: Denice.Sample, namespace: Denice.Sample, kind: enum, at: src/Denice.Sample/Resources.cs:5, category: Enum, by: rule, decision: Interop, why: \"declared with enum\",", types, StringComparison.Ordinal);
    }

    [Fact]
    public void ResourceRule_TakesWhatDerivesFromAHandleAndWhatHoldsOneABareNintOrAnotherResource()
    {
        Scan("osx-arm64", "production");

        string types = Join("osx-arm64");

        Assert.Contains("{type: Denice.Sample.Handle, assembly: Denice.Sample, namespace: Denice.Sample, kind: sealed, at: src/Denice.Sample/Resources.cs:6, category: Resource, by: rule, why: \"rule 1: derives from System.Runtime.InteropServices.SafeHandle\", derives: [System.Runtime.ConstrainedExecution.CriticalFinalizerObject, System.Runtime.InteropServices.SafeHandle], implements: [System.IDisposable]}", types, StringComparison.Ordinal);
        Assert.Contains("{type: Denice.Sample.Holder, assembly: Denice.Sample, namespace: Denice.Sample, kind: sealed, at: src/Denice.Sample/Resources.cs:7, category: Resource, by: rule, why: \"rule 2: handle holds Denice.Sample.Handle(SafeHandle)\", implements: [System.IDisposable], native: [handle Denice.Sample.Handle], mark: unregistered-service-work, fields: {native: 1}}", types, StringComparison.Ordinal);
        Assert.Contains("{type: Denice.Sample.RawHandle, assembly: Denice.Sample, namespace: Denice.Sample, kind: sealed, at: src/Denice.Sample/Resources.cs:10, category: Resource, by: rule, why: \"rule 2: handle holds System.IntPtr(RawValue)\",", types, StringComparison.Ordinal);
        Assert.Contains("{type: Denice.Sample.Keeper, assembly: Denice.Sample, namespace: Denice.Sample, kind: sealed, at: src/Denice.Sample/Resources.cs:8, category: Resource, by: rule, why: \"rule 2: holder holds another Resource, Denice.Sample.Holder\", debt: \"A Resource that is not IDisposable is also Debt.\"}", types, StringComparison.Ordinal);
    }

    [Fact]
    public void NativeUse_IsWhatTheAnalyzersCallNative_NotACallOnASkiaDrawingTypeACefObjectOrACallback()
    {
        Scan("osx-arm64", "production");

        string types = Join("osx-arm64");

        Assert.Contains("{type: Denice.Sample.Drawing, assembly: Denice.Sample, namespace: Denice.Sample, kind: static, at: src/Denice.Sample/Drawing.cs:7}", types, StringComparison.Ordinal);
        Assert.Contains("{type: Denice.Sample.GpuDrawing, assembly: Denice.Sample, namespace: Denice.Sample, kind: static, at: src/Denice.Sample/Drawing.cs:8, mark: unregistered-service-work, io: {native: 1}}", types, StringComparison.Ordinal);
        Assert.Contains("{type: Denice.Sample.Browsing, assembly: Denice.Sample, namespace: Denice.Sample, kind: static, at: src/Denice.Sample/Drawing.cs:9}", types, StringComparison.Ordinal);
        Assert.Contains("{type: Denice.Sample.Marshalling, assembly: Denice.Sample, namespace: Denice.Sample, kind: static, at: src/Denice.Sample/Drawing.cs:10, mark: unregistered-service-work, io: {native: 1}}", types, StringComparison.Ordinal);
        Assert.Contains("{type: Denice.Sample.Callbacks, assembly: Denice.Sample, namespace: Denice.Sample, kind: static, at: src/Denice.Sample/Drawing.cs:13}", types, StringComparison.Ordinal);
    }

    [Fact]
    public void NativeFields_AreWhatHoldsANativeObject_ASkiaObjectACefObjectOrACallbackButNotTheirValues()
    {
        Scan("osx-arm64", "production");

        string types = Join("osx-arm64");

        Assert.Contains("{type: Denice.Sample.Painter, assembly: Denice.Sample, namespace: Denice.Sample, kind: sealed, at: src/Denice.Sample/Drawing.cs:11, category: Resource, by: rule, why: \"rule 2: paint holds SkiaSharp.SKPaint(NativeProxy)\", debt: \"A Resource that is not IDisposable is also Debt.\", native: [paint SkiaSharp.SKPaint], mark: unregistered-service-work, fields: {native: 1}}", types, StringComparison.Ordinal);
        Assert.Contains("{type: Denice.Sample.GpuHolder, assembly: Denice.Sample, namespace: Denice.Sample, kind: sealed, at: src/Denice.Sample/Drawing.cs:12, category: Resource, by: rule, why: \"rule 2: context holds SkiaSharp.GRContext(NativeProxy)\", debt: \"A Resource that is not IDisposable is also Debt.\", native: [context SkiaSharp.GRContext], mark: unregistered-service-work, fields: {native: 1}, io: {native: 1}}", types, StringComparison.Ordinal);
        Assert.Contains("{type: Denice.Sample.Holders, assembly: Denice.Sample, namespace: Denice.Sample, kind: sealed, at: src/Denice.Sample/Drawing.cs:14, category: Resource, by: rule, why: \"rule 2: host holds Xilium.CefGlue.CefBrowserHost(NativeProxy)\", debt: \"A Resource that is not IDisposable is also Debt.\", native: [callback SharpGen.Runtime.CallbackBase, host Xilium.CefGlue.CefBrowserHost], mark: unregistered-service-work, fields: {native: 2, other: 1, data: 2}}", types, StringComparison.Ordinal);
    }

    [Fact]
    public void LibraryTypes_ListEveryPackageTypeAFieldHolds_AsTheOneDefinitionReadsItsShape()
    {
        Scan("osx-arm64", "production");

        string types = Join("osx-arm64");

        Assert.Contains("  - {type: SharpGen.Runtime.CallbackBase, package: NativeLibraries, kind: ManagedSeenByNative, disposability: No, boundary: Yes, fields: 1, at: src/Denice.Sample/Drawing.cs:14, read: \"HasGcHandleField: yes (SharpGen.Runtime.CallbackBase._thisHandle)\"}\n", types, StringComparison.Ordinal);
        Assert.Contains("  - {type: SkiaSharp.SKPaint, package: NativeLibraries, kind: NativeProxy, disposability: Yes, boundary: Yes, fields: 1, at: src/Denice.Sample/Drawing.cs:11, read: \"HasRawField: yes (SkiaSharp.SKNativeObject.handle); ShowsPublicRelease: yes; ShowsFinalizer: yes (SkiaSharp.SKNativeObject)\"}\n", types, StringComparison.Ordinal);
        Assert.Contains("  - {type: Xilium.CefGlue.CefSettings, package: NativeLibraries, kind: PlainData, disposability: No, boundary: No, fields: 1, at: src/Denice.Sample/Drawing.cs:14}\n", types, StringComparison.Ordinal);
        Assert.Contains("  - {type: Xilium.CefGlue.CefRect, package: NativeLibraries, kind: CopyStruct, disposability: No, boundary: No, fields: 1, at: src/Denice.Sample/Drawing.cs:14, read: \"IsCopyStruct: yes\"}\n", types, StringComparison.Ordinal);
    }

    [Fact]
    public void Decisions_CategorizeWhatNoRuleDoes()
    {
        Scan("osx-arm64", "production");

        string types = Join("osx-arm64");

        Assert.Contains("{type: Denice.Sample.Foo, assembly: Denice.Sample, namespace: Denice.Sample, kind: sealed, at: src/Denice.Sample/Types.cs:8, category: Locator, by: decision, why: \"Found by its contract.\", implements: [Denice.Sample.IFoo], mark: registered-by-contract,", types, StringComparison.Ordinal);
    }

    [Fact]
    public void Decisions_WhoseTypeIsGone_AreReportedWithTheLikelyNewType()
    {
        Scan("osx-arm64", "production");

        string types = Join("osx-arm64");

        Assert.Contains(
            "  orphans:\n    - {type: Denice.Sample.Gone, category: Callback, commit: 0000000, note: \"commit 0000000 is not in this clone\"}\n    - {type: Denice.Sample.Old.Widget, category: Factory, commit: 1b577196, likely: [Denice.Sample.Widget]}\n",
            types,
            StringComparison.Ordinal);
        Assert.DoesNotContain("{type: Denice.Sample.Widget, assembly: Denice.Sample, namespace: Denice.Sample, kind: sealed, at: src/Denice.Sample/Resources.cs:9, category", types, StringComparison.Ordinal);
    }

    [Fact]
    public void Decisions_ARuleDisagreesWith_AreReported()
    {
        Scan("osx-arm64", "production");

        string types = Join("osx-arm64");

        Assert.EndsWith(
            "  disagreements:\n    - {type: Denice.Sample.Mode, rule: Enum, decision: Interop, ruleWhy: \"declared with enum\", decisionWhy: \"Copies native constants.\"}\n",
            types,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Join_WithOneOsStaleAndOneNeverBuilt_WritesTheNewestFactsAndMarksBoth()
    {
        Scan("osx-arm64", "production");
        File.AppendAllText(Path.Combine(root, "src", Assembly, "Types.cs"), "\n");
        Scan("win-x64", "production");

        string types = Join("osx-arm64", "win-x64", "linux-x64");

        Assert.StartsWith(
            "complete: false\nassemblies:\n  - name: Denice.Sample\n    outOfDate: [linux never built, osx stale (src/Denice.Sample/Types.cs changed since its compile for osx-arm64)]\ntypes:\n",
            types,
            StringComparison.Ordinal);
        Assert.Contains("{type: Denice.Sample.Foo, assembly: Denice.Sample,", types, StringComparison.Ordinal);
    }

    [Fact]
    public void Join_RequiringComplete_FailsNamingEachOutOfDateAssemblyAndOs_AndStillWritesTheFile()
    {
        Scan("osx-arm64", "production");

        (int exit, string error) = JoinRequiringComplete("osx-arm64", "linux-x64");

        Assert.Equal(3, exit);
        Assert.Contains("says complete: false; 1 production assembly and OS pair(s) are out of date.", error, StringComparison.Ordinal);
        Assert.Contains("LocatedTypes: Denice.Sample: linux never built", error, StringComparison.Ordinal);
        Assert.StartsWith("complete: false\n", File.ReadAllText(Path.Combine(root, "types.yaml")), StringComparison.Ordinal);
    }

    [Fact]
    public void Join_RequiringComplete_OfACompleteFile_Succeeds()
    {
        Scan("osx-arm64", "production");

        (int exit, string error) = JoinRequiringComplete("osx-arm64");

        Assert.Equal(0, exit);
        Assert.Empty(error);
        Assert.StartsWith("complete: true\n", File.ReadAllText(Path.Combine(root, "types.yaml")), StringComparison.Ordinal);
    }

    [Fact]
    public void Join_OfAnAssemblyWithNoFactsAtAll_SaysSo()
    {
        Scan("osx-arm64", "production");

        string types = Join(("osx-arm64", Assembly), ("osx-arm64", "Denice.Other"), ("win-x64", "Denice.Other"));

        Assert.Contains("  - name: Denice.Other\n    facts: none\n    outOfDate: [osx never built, win never built]\n  - name: Denice.Sample\ntypes:\n", types, StringComparison.Ordinal);
        Assert.StartsWith("complete: false\n", types, StringComparison.Ordinal);
    }

    [Fact]
    public void Scan_OfAnAssemblyThatIsNotProduction_ReadsNothing()
    {
        string facts = File.ReadAllText(Scan("osx-arm64", "test"));

        Assert.Contains("#status\tnot-production\n", facts, StringComparison.Ordinal);
        Assert.DoesNotContain("\ntype\t", facts, StringComparison.Ordinal);
    }

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(root, recursive: true);

    // Writes the sample project (once) and scans it as its compile for the RID would; returns the facts file.
    private string Scan(string rid, string category)
    {
        string project = Path.Combine(root, "src", Assembly);
        if (!Directory.Exists(project))
        {
            Directory.CreateDirectory(project);
            File.WriteAllText(Path.Combine(project, "Registration.cs"), Registration);
            File.WriteAllText(Path.Combine(project, "Types.cs"), Types);
            File.WriteAllText(Path.Combine(project, "Resources.cs"), Resources);
            File.WriteAllText(Path.Combine(project, "Drawing.cs"), Drawing);
        }

        File.WriteAllText(Path.Combine(root, "categories.yaml"), $"binaries:\n  - name: {Assembly}\n    type: {category}\n");

        // The .NET runtime's own assemblies only: the test host also loads this project's references (Denice.TestHelpers
        // brings the product and its real Skia and CEF libraries), and the sample compiles against the stubs below instead.
        string runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        string[] platform = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(path => string.Equals(Path.GetDirectoryName(path), runtime, StringComparison.Ordinal))
            .ToArray();
        string composition = Stub(platform, "Denice.Composition", Composition);
        string libraries = Stub(platform, "NativeLibraries", Libraries);

        string list = Path.Combine(root, "list.txt");
        File.WriteAllLines(list, new[] { $"assembly={Assembly}", $"rid={rid}", $"categories={Path.Combine(root, "categories.yaml")}", "langversion=latest", "nullable=enable" }
            .Concat(SampleFiles.Select(file => "source=" + Path.Combine(project, file)))
            .Concat(platform.Append(composition).Select(path => "reference=" + path + "|"))
            .Append($"reference={libraries}||NativeLibraries"));
        string facts = Path.Combine(project, "obj", $"{Assembly}.types.{rid}.tsv");
        (int exit, string error) = Run("scan", list, facts);
        Assert.True(exit == 0, error);
        return facts;
    }

    // Compiles a stub assembly the sample references into the scratch folder; returns its path.
    private string Stub(string[] platform, string name, string source)
    {
        string path = Path.Combine(root, name + ".dll");
        CSharpCompilation stub = CSharpCompilation.Create(
            name,
            [CSharpSyntaxTree.ParseText(source)],
            platform.Select(reference => MetadataReference.CreateFromFile(reference)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        Assert.True(stub.Emit(path).Success, $"the {name} stub compiles");
        return path;
    }

    // Joins the sample's facts files against the expected RIDs of the sample; returns the types file.
    private string Join(params string[] rids) => Join(rids.Select(rid => (rid, Assembly)).ToArray());

    // Joins the sample's facts files and decisions against the expected RID and assembly pairs; returns the types file.
    private string Join(params (string Rid, string Assembly)[] pairs)
    {
        (int exit, string error) = Run(JoinArguments(pairs));
        Assert.True(exit == 0, error);
        return File.ReadAllText(Path.Combine(root, "types.yaml"));
    }

    // Joins as the CI types job does, failing unless the file is complete; returns the exit code and the error output.
    private (int Exit, string Error) JoinRequiringComplete(params string[] rids) =>
        Run([.. JoinArguments(rids.Select(rid => (rid, Assembly)).ToArray()), "--require-complete"]);

    // Writes the join's inputs for the expected RID and assembly pairs; returns the join's arguments.
    private string[] JoinArguments((string Rid, string Assembly)[] pairs)
    {
        string expected = Path.Combine(root, "expected.txt"), projects = Path.Combine(root, "projects.txt");
        string decisions = Path.Combine(root, "type-decisions.yaml"), types = Path.Combine(root, "types.yaml");
        File.WriteAllLines(expected, pairs.Select(pair => $"{pair.Rid}\t{pair.Assembly}"));
        File.WriteAllLines(projects, [Path.Combine(root, "src", Assembly, Assembly + ".csproj")]);
        File.WriteAllText(decisions, Decisions);
        return ["join", expected, projects, decisions, types];
    }

    // Runs the located-types tool the build built, from the scratch folder (the files it names are relative to it); returns
    // its exit code and error output.
    private (int Exit, string Error) Run(params string[] arguments)
    {
        string tool = Path.Combine(RepositoryFiles.FindRepositoryRoot(), "eng", "obj", "located-types", "tool", "LocatedTypes.dll");
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet") { WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in new List<string> { tool }.Concat(arguments))
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        string error = process.StandardError.ReadToEnd();
        _ = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, error);
    }
}
