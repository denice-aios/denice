// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Xunit;

namespace Denice.Analyzers.Tests;

/// <summary>
/// The one definition of native (<see cref="NativeDefinition"/>): one test per check ("is it this", "does it show this",
/// "does it have this"), and one per case of the owner's answers on the design site's native-definition-differences page.
/// Each library shape (a CEF-style handler, a SharpGen-style callback and COM object, a Skia-style object) is compiled into
/// its own referenced assembly with private fields, so the checks read them from that assembly's metadata, as they must
/// for a real library; the Skia-style one is referenced through a reference assembly that keeps no private fields, with
/// its implementation given beside it.
/// </summary>
public sealed class NativeDefinitionTests
{
    // A CEF-style library: handlers with a static registry of themselves and unmanaged callback delegate fields; a proxy
    // with a raw field, a release and a finalizer; a class released only by its finalizer; one never released; plain
    // settings; a delegate.
    private const string CefStyle = """
        using System;
        using System.Collections.Generic;
        using System.Runtime.InteropServices;

        namespace Lib.Cef
        {
            public abstract class Handler
            {
                private static readonly Dictionary<IntPtr, Handler> _roots = new();
                private int _refct;
                private IntPtr _self;
                private AddRef _ds0;
                protected Handler() { _ds0 = Touch; _self = IntPtr.Zero; _refct = _roots.Count; }
                ~Handler() { _self = IntPtr.Zero; }
                [UnmanagedFunctionPointer(CallingConvention.Winapi)]
                internal delegate void AddRef(IntPtr self);
                private void Touch(IntPtr self) => _refct += _ds0 is null ? 0 : 1;
            }

            public sealed class Browser : IDisposable { private IntPtr _self; public void Dispose() => _self = IntPtr.Zero; ~Browser() => Dispose(); }
            public sealed class ReleasedByLibrary { private IntPtr _self; ~ReleasedByLibrary() => _self = IntPtr.Zero; }
            public sealed class MainArgs { private IntPtr _block; public bool Empty => _block == IntPtr.Zero; }
            public sealed class Settings { public int LogSeverity { get; set; } }
            public delegate void Callback(IntPtr data);
        }
        """;

    // A SharpGen-style library: a COM callback holding a GCHandle; a COM object proxy; an interface whose one implementer
    // is that proxy; an interface with no implementer; an exception with raw fields of its own.
    private const string SharpGenStyle = """
        using System;
        using System.Runtime.InteropServices;

        namespace Lib.Sg
        {
            public abstract class DisposeBase : IDisposable { public void Dispose() => Dispose(true); protected virtual void Dispose(bool disposing) { } ~DisposeBase() => Dispose(false); }
            public abstract class CallbackBase : DisposeBase { private IntPtr _guidPtr; private GCHandle _thisHandle; public bool Live => _thisHandle.IsAllocated && _guidPtr != IntPtr.Zero; }
            public class CppObject : DisposeBase { private IntPtr _nativePointer; public IntPtr NativePointer => _nativePointer; }
            public interface IByteStream : IDisposable { }
            public sealed class ByteStream : CppObject, IByteStream { }
            public interface IOrphan { }
            public interface IMixed { }
            public sealed class NativeMixed : CppObject, IMixed { }
            public sealed class PlainMixed : IMixed { }
            public sealed class LibraryException : Exception { private IntPtr _xptrs; public IntPtr Pointer => _xptrs; }
        }
        """;

    // A Skia-style library, referenced through its reference assembly (no private fields) with its implementation beside it.
    private const string SkiaStyle = """
        using System;

        namespace Lib.Sk
        {
            public abstract class NativeObject : IDisposable { private IntPtr handle; public bool IsNull => handle == IntPtr.Zero; public void Dispose() => handle = IntPtr.Zero; ~NativeObject() => Dispose(); }
            public sealed class Paint : NativeObject { }
        }
        """;

    // An assembly named like a Denice native assembly, holding a class with no native shape.
    private const string NativeNamed = """
        namespace Denice.Sample.Native
        {
            public sealed class Plain { public int Value { get; set; } }
        }
        """;

    // Denice's Handle, and Denice-side types for each case.
    private const string Sample = """
        using System;
        using System.Buffers;
        using System.Collections.Generic;
        using System.Runtime.InteropServices;
        using System.Runtime.InteropServices.Marshalling;

        namespace Denice.Abstractions.Contracts
        {
            public abstract record Handle;
            public abstract record Handle<T>(T Value) : Handle;
        }

        namespace Denice.Sample
        {
            using Denice.Abstractions.Contracts;

            public sealed record Device(nint Value) : Handle<nint>(Value);
            public sealed class WindowState { private nint _window; public bool Open => _window != 0; }
            public sealed record Window(WindowState Value) : Handle<WindowState>(Value);
            public sealed class Text { public string Value { get; set; } = string.Empty; }
            public sealed record Note(Text Value) : Handle<Text>(Value);
            public sealed class Holder { public Loop? Back { get; set; } }
            public sealed record Loop(Holder Value) : Handle<Holder>(Value);
            public sealed record Boxed<T>(T Value) : Handle<T>(Value) where T : notnull;
            public sealed class Client : Lib.Cef.Handler { }
            public sealed class SampleRelease : Lib.Sg.CallbackBase { }
            [GeneratedComClass] public sealed partial class Exposed { }
            [GeneratedComInterface, Guid("00000000-0000-0000-C000-000000000046")] public partial interface IExposed { }
            [ComImport, Guid("00000000-0000-0000-C000-000000000047")] public interface IImported { }
            public sealed class Wrappers : ComWrappers
            {
                protected override unsafe ComInterfaceEntry* ComputeVtables(object obj, CreateComInterfaceFlags flags, out int count) { count = 0; return null; }
                protected override object? CreateObject(nint externalComObject, CreateObjectFlags flags) => null;
                protected override void ReleaseObjects(System.Collections.IEnumerable objects) { }
            }
            public sealed class OwnHandle : SafeHandle { public OwnHandle() : base(0, true) { } public override bool IsInvalid => handle == 0; protected override bool ReleaseHandle() => true; }
            [StructLayout(LayoutKind.Sequential)] public struct Event { public nint Data; }
            [StructLayout(LayoutKind.Explicit)] public struct Overlay { [FieldOffset(0)] public nint Data; }
            public struct Plain { public int Value; }
            public sealed class ArrayMemory : MemoryManager<byte> { private readonly byte[] _bytes = new byte[1]; public override Span<byte> GetSpan() => _bytes; public override MemoryHandle Pin(int index) => default; public override void Unpin() { } protected override void Dispose(bool disposing) { } }
            public sealed class NativeMemory : MemoryManager<byte> { private readonly nint _start; public nint Start => _start; public override Span<byte> GetSpan() => Span<byte>.Empty; public override MemoryHandle Pin(int index) => default; public override void Unpin() { } protected override void Dispose(bool disposing) { } }
            public sealed class NativeRelease { public int Count { get; set; } }
            public unsafe sealed class Pointers { public byte* Bytes; public delegate* unmanaged<int, void> Callback; }
            public sealed class Fields
            {
                public GCHandle Pin;
                public GCHandle<object>? TypedPin;
                public Handle? Plain;
                public Dictionary<nint, string>? ByHandle;
                public nint[]? Handles;
                public nint? Maybe;
                public List<KeyValuePair<string, nuint>>? Deep;
                public Func<nint, nint>? Function;
            }
        }
        """;

    private static readonly string[] FieldHolders = ["Denice.Sample.Fields", "Denice.Sample.Pointers"];

    private readonly Lazy<(NativeDefinition Definition, CSharpCompilation Compilation)> _sample = new(Build);

    private NativeDefinition Definition => _sample.Value.Definition;

    // ---- One test per case: the owner's answers (design/native-definition-differences.html) ----
    /// <summary>Each case of the owner's answers, as (case, type or "field:" a fixture field, disposability, boundary).</summary>
    /// <returns>The cases.</returns>
    public static TheoryData<int, string, string, string> Cases() => new()
    {
        { 1, "System.Runtime.InteropServices.GCHandle", "Yes", "Yes" },
        { 2, "Denice.Abstractions.Contracts.Handle", "ByWhatIsAssigned", "ByWhatIsAssigned" },
        { 3, "Denice.Sample.Device", "Yes", "Yes" },
        { 4, "Denice.Sample.Note", "No", "No" },
        { 5, "field:ByHandle", "Yes", "Yes" },
        { 6, "Denice.Sample.Client", "No", "Yes" },
        { 7, "Denice.Sample.Wrappers", "No", "No" },
        { 8, "Denice.Sample.SampleRelease", "Yes", "Yes" },
        { 9, "Lib.Cef.Settings", "No", "No" },
        { 10, "Lib.Cef.Callback", "No", "No" },
        { 11, "Denice.Sample.Native.Plain", "No", "No" },
        { 12, "Denice.Sample.Event", "No", "No" },
        { 13, "field:Bytes", "No", "Yes" },
        { 14, "Denice.Sample.NativeMemory", "Yes", "Yes" },
        { 15, "Denice.Sample.NativeRelease", "No", "No" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Case_AnswersBothQuestionsAsTheOwnerDecided(int number, string type, string disposability, string boundary)
    {
        Assert.True(number is >= 1 and <= 15);
        ITypeSymbol symbol = Resolve(type ?? throw new ArgumentNullException(nameof(type)));
        Assert.Equal(disposability, Definition.IsNativeForResourceDisposability(symbol).ToString());
        Assert.Equal(boundary, Definition.IsNativeForBoundaryCrossing(symbol).ToString());
    }

    // ---- Is it this ----
    [Fact]
    public void IsRawValue_NintAndNuint_True()
    {
        Assert.True(NativeDefinition.IsRawValue(Special(SpecialType.System_IntPtr)));
        Assert.True(NativeDefinition.IsRawValue(Special(SpecialType.System_UIntPtr)));
        Assert.False(NativeDefinition.IsRawValue(Resolve("field:Bytes")));
    }

    [Fact]
    public void IsPointer_PointerAndFunctionPointer_True()
    {
        Assert.True(NativeDefinition.IsPointer(Resolve("field:Bytes")));
        Assert.True(NativeDefinition.IsPointer(Resolve("field:Callback")));
        Assert.False(NativeDefinition.IsPointer(Special(SpecialType.System_IntPtr)));
    }

    [Fact]
    public void IsDelegate_LibraryDelegate_TrueAndNeverNative()
    {
        Assert.True(NativeDefinition.IsDelegate(Resolve("Lib.Cef.Callback")));
        Assert.Equal(NativeKind.Delegate, Definition.KindOf(Resolve("field:Function")));
        Assert.Equal(NativeAnswer.No, Definition.IsNativeForBoundaryCrossing(Resolve("field:Function")));
    }

    [Fact]
    public void IsException_ExceptionWithItsOwnRawFields_ExceptionNotNative()
    {
        Assert.True(Definition.IsException(Resolve("Lib.Sg.LibraryException")));
        Assert.Equal(NativeKind.Exception, Definition.KindOf(Resolve("Lib.Sg.LibraryException")));
        Assert.Equal(NativeAnswer.No, Definition.IsNativeForBoundaryCrossing(Resolve("Lib.Sg.LibraryException")));
    }

    [Fact]
    public void IsCopyStruct_StructButNotGcHandleOrNint()
    {
        Assert.True(Definition.IsCopyStruct(Resolve("Denice.Sample.Plain")));
        Assert.True(Definition.IsCopyStruct(Resolve("Denice.Sample.Event")));
        Assert.False(Definition.IsCopyStruct(Resolve("System.Runtime.InteropServices.GCHandle")));
        Assert.False(Definition.IsCopyStruct(Special(SpecialType.System_IntPtr)));
    }

    [Fact]
    public void IsSafeHandle_DerivedSafeHandle_True() =>
        Assert.True(Definition.IsSafeHandle(Resolve("Denice.Sample.OwnHandle")));

    [Fact]
    public void IsGcHandle_GCHandleAndGenericGCHandle_True()
    {
        Assert.True(Definition.IsGcHandle(Resolve("field:Pin")));
        Assert.True(Definition.IsGcHandle(((INamedTypeSymbol)Resolve("field:TypedPin")).TypeArguments[0]));
    }

    [Fact]
    public void IsHandle_HandleRecord_True()
    {
        Assert.True(Definition.IsHandle(Resolve("Denice.Sample.Device")));
        Assert.False(Definition.IsHandle(Resolve("Denice.Sample.Text")));
    }

    [Fact]
    public void IsComWrappers_DerivedComWrappers_True() =>
        Assert.True(Definition.IsComWrappers(Resolve("Denice.Sample.Wrappers")));

    [Fact]
    public void IsComInterface_GeneratedAndImported_True()
    {
        Assert.True(NativeDefinition.IsComInterface(Resolve("Denice.Sample.IExposed")));
        Assert.True(NativeDefinition.IsComInterface(Resolve("Denice.Sample.IImported")));
        Assert.Equal(NativeAnswer.Yes, Definition.IsNativeForResourceDisposability(Resolve("Denice.Sample.IImported")));
    }

    // ---- Does it show this ----
    [Fact]
    public void ShowsFixedLayout_SequentialAndExplicit_TrueButNeverNative()
    {
        Assert.True(NativeDefinition.ShowsFixedLayout(Named("Denice.Sample.Event")));
        Assert.True(NativeDefinition.ShowsFixedLayout(Named("Denice.Sample.Overlay")));
        Assert.Equal(NativeKind.CopyStruct, Definition.KindOf(Resolve("Denice.Sample.Overlay")));
        Assert.Equal(NativeAnswer.No, Definition.IsNativeForBoundaryCrossing(Resolve("Denice.Sample.Overlay")));
    }

    [Fact]
    public void ShowsGeneratedComClass_SeenByNativeButNothingToRelease()
    {
        Assert.True(Definition.ShowsGeneratedComClass(Named("Denice.Sample.Exposed")));
        Assert.Equal(NativeKind.ManagedSeenByNative, Definition.KindOf(Resolve("Denice.Sample.Exposed")));
        Assert.Equal(NativeAnswer.No, Definition.IsNativeForResourceDisposability(Resolve("Denice.Sample.Exposed")));
        Assert.Equal(NativeAnswer.Yes, Definition.IsNativeForBoundaryCrossing(Resolve("Denice.Sample.Exposed")));
    }

    [Fact]
    public void ShowsFinalizer_InheritedFromALibraryBase_True()
    {
        Assert.True(Definition.ShowsFinalizer(Named("Denice.Sample.Client")));
        Assert.False(Definition.ShowsFinalizer(Named("Lib.Cef.MainArgs")));
    }

    [Fact]
    public void ShowsPublicRelease_IDisposable_True()
    {
        Assert.True(NativeDefinition.ShowsPublicRelease(Named("Lib.Cef.Browser")));
        Assert.False(NativeDefinition.ShowsPublicRelease(Named("Lib.Cef.Handler")));
    }

    // ---- Does it have this ----
    [Fact]
    public void HasRawField_PrivateFieldInReferencedAssembly_True() =>
        Assert.True(Definition.HasRawField(Named("Lib.Cef.MainArgs")));

    [Fact]
    public void HasRawField_InheritedFromBaseInReferencedAssembly_True() =>
        Assert.True(Definition.HasRawField(Named("Lib.Sg.ByteStream")));

    [Fact]
    public void HasRawField_HiddenByAReferenceAssembly_ReadFromItsImplementation()
    {
        Assert.True(Definition.HasRawField(Named("Lib.Sk.Paint")));
        Assert.Equal(NativeKind.NativeProxy, Definition.KindOf(Resolve("Lib.Sk.Paint")));

        (NativeDefinition withoutImplementation, CSharpCompilation compilation) = Build(withImplementations: false);
        Assert.False(withoutImplementation.HasRawField(compilation.GetTypeByMetadataName("Lib.Sk.Paint")!));
    }

    [Fact]
    public void HasGcHandleField_PrivateInheritedField_True() =>
        Assert.True(Definition.HasGcHandleField(Named("Denice.Sample.SampleRelease")));

    [Fact]
    public void HasSelfRegistry_StaticDictionaryOfItselfInABase_True()
    {
        Assert.True(Definition.HasSelfRegistry(Named("Denice.Sample.Client")));
        Assert.False(Definition.HasSelfRegistry(Named("Lib.Cef.Browser")));
    }

    [Fact]
    public void HasUnmanagedCallbackField_UnmanagedFunctionPointerDelegateField_True()
    {
        Assert.True(Definition.HasUnmanagedCallbackField(Named("Denice.Sample.Client")));
        Assert.False(Definition.HasUnmanagedCallbackField(Named("Lib.Cef.Browser")));
    }

    [Fact]
    public void BoxedType_HandleOfNintAndPlainHandle()
    {
        Assert.Equal(SpecialType.System_IntPtr, Definition.BoxedType(Resolve("Denice.Sample.Device"))!.SpecialType);
        Assert.Null(Definition.BoxedType(Resolve("Denice.Abstractions.Contracts.Handle")));
    }

    [Fact]
    public void HeldTypes_CollectionsArraysAndNullable()
    {
        Assert.Contains(NativeDefinition.HeldTypes(Resolve("field:ByHandle")), held => held.SpecialType == SpecialType.System_IntPtr);
        Assert.Equal(SpecialType.System_IntPtr, Assert.Single(NativeDefinition.HeldTypes(Resolve("field:Handles"))).SpecialType);
        Assert.Equal(SpecialType.System_IntPtr, Assert.Single(NativeDefinition.HeldTypes(Resolve("field:Maybe"))).SpecialType);
        Assert.Empty(NativeDefinition.HeldTypes(Resolve("field:Function")));
    }

    [Fact]
    public void ConcreteShapes_InterfaceWithOneImplementerInItsAssembly_ThatImplementer()
    {
        Assert.Equal("Lib.Sg.ByteStream", Assert.Single(Definition.ConcreteShapes(Named("Lib.Sg.IByteStream"))).ToDisplayString());
        Assert.Empty(Definition.ConcreteShapes(Named("Lib.Sg.IOrphan")));
    }

    // ---- The composed questions, beyond the fifteen cases ----
    [Fact]
    public void KindOf_LibraryClassesByShape()
    {
        Assert.Equal(NativeKind.ManagedSeenByNative, Definition.KindOf(Resolve("Lib.Cef.Handler")));
        Assert.Equal(NativeKind.ManagedSeenByNative, Definition.KindOf(Resolve("Lib.Sg.CallbackBase")));
        Assert.Equal(NativeKind.NativeProxy, Definition.KindOf(Resolve("Lib.Cef.Browser")));
        Assert.Equal(NativeKind.NativeReleasedByLibrary, Definition.KindOf(Resolve("Lib.Cef.ReleasedByLibrary")));
        Assert.Equal(NativeKind.NativeNeverReleased, Definition.KindOf(Resolve("Lib.Cef.MainArgs")));
        Assert.Equal(NativeKind.PlainData, Definition.KindOf(Resolve("Lib.Cef.Settings")));
    }

    [Fact]
    public void Questions_LibraryClassesReleasedByTheLibrary_OnlyCrossTheBoundary()
    {
        Assert.Equal(NativeAnswer.No, Definition.IsNativeForResourceDisposability(Resolve("Lib.Cef.MainArgs")));
        Assert.Equal(NativeAnswer.Yes, Definition.IsNativeForBoundaryCrossing(Resolve("Lib.Cef.MainArgs")));
        Assert.Equal(NativeAnswer.No, Definition.IsNativeForResourceDisposability(Resolve("Lib.Cef.ReleasedByLibrary")));
        Assert.Equal(NativeAnswer.Yes, Definition.IsNativeForResourceDisposability(Resolve("Lib.Cef.Browser")));
    }

    [Fact]
    public void Questions_HandleOfAClassWithARawFieldOrATypeParameter_Yes_AndOfItsOwnHolder_No()
    {
        Assert.Equal(NativeAnswer.Yes, Definition.IsNativeForResourceDisposability(Resolve("Denice.Sample.Window")));
        Assert.Equal(NativeAnswer.Yes, Definition.IsNativeForResourceDisposability(Named("Denice.Sample.Boxed`1")));
        Assert.Equal(NativeAnswer.No, Definition.IsNativeForResourceDisposability(Resolve("Denice.Sample.Loop")));
    }

    [Fact]
    public void Questions_AnyCollectionOfARawValue_Yes()
    {
        Assert.Equal(NativeAnswer.Yes, Definition.IsNativeForResourceDisposability(Resolve("field:Handles")));
        Assert.Equal(NativeAnswer.Yes, Definition.IsNativeForResourceDisposability(Resolve("field:Maybe")));
        Assert.Equal(NativeAnswer.Yes, Definition.IsNativeForResourceDisposability(Resolve("field:Deep")));
    }

    [Fact]
    public void Questions_InterfaceByItsImplementer_OrByWhatIsAssignedWithNone()
    {
        Assert.Equal(NativeAnswer.Yes, Definition.IsNativeForResourceDisposability(Resolve("Lib.Sg.IByteStream")));
        Assert.Equal(NativeAnswer.ByWhatIsAssigned, Definition.IsNativeForResourceDisposability(Resolve("Lib.Sg.IOrphan")));
    }

    [Fact]
    public void Questions_InterfaceWhoseImplementersDisagree_ByWhatIsAssigned() =>
        Assert.Equal(NativeAnswer.ByWhatIsAssigned, Definition.IsNativeForResourceDisposability(Resolve("Lib.Sg.IMixed")));

    [Fact]
    public void Questions_MemoryManagerOverAManagedArray_No() =>
        Assert.Equal(NativeAnswer.No, Definition.IsNativeForResourceDisposability(Resolve("Denice.Sample.ArrayMemory")));

    [Fact]
    public void Explain_ListsEveryCheckAndTheFieldItWasReadFrom()
    {
        NativeReading reading = Definition.Explain(Resolve("Denice.Sample.Client"));

        Assert.Equal(NativeKind.ManagedSeenByNative, reading.Kind);
        Assert.Equal(NativeAnswer.No, reading.Disposability);
        Assert.Equal(NativeAnswer.Yes, reading.Boundary);
        Assert.Contains(reading.Checks, check => string.Equals(check.Name, "HasSelfRegistry", StringComparison.Ordinal) && check.Result && string.Equals(check.Source, "Lib.Cef.Handler._roots", StringComparison.Ordinal));
        Assert.Contains(reading.Checks, check => string.Equals(check.Name, "HasRawField", StringComparison.Ordinal) && check.Result && string.Equals(check.Source, "Lib.Cef.Handler._self", StringComparison.Ordinal));
        Assert.Contains(reading.Checks, check => string.Equals(check.Name, "IsDelegate", StringComparison.Ordinal) && !check.Result);
    }

    // ---- The fixtures ----
    private static (NativeDefinition Definition, CSharpCompilation Compilation) Build() => Build(withImplementations: true);

    private static (NativeDefinition Definition, CSharpCompilation Compilation) Build(bool withImplementations)
    {
        MetadataReference[] platform = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(path => (MetadataReference)MetadataReference.CreateFromFile(path)).ToArray();
        MetadataReference cef = Library("Lib.Cef", CefStyle, platform, referenceOnly: false).Reference;
        MetadataReference sharpGen = Library("Lib.Sg", SharpGenStyle, platform, referenceOnly: false).Reference;
        (MetadataReference skiaReference, MetadataReference skiaImplementation) = Library("Lib.Sk", SkiaStyle, platform, referenceOnly: true);
        MetadataReference nativeNamed = Library("Denice.Sample.Native", NativeNamed, platform, referenceOnly: false).Reference;
        CSharpCompilation compilation = CSharpCompilation.Create(
            "Denice.Sample",
            [CSharpSyntaxTree.ParseText(Sample)],
            platform.Concat([cef, sharpGen, skiaReference, nativeNamed]),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true, nullableContextOptions: NullableContextOptions.Enable));
        Assert.Empty(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        var implementations = new Dictionary<string, MetadataReference>(StringComparer.Ordinal);
        if (withImplementations)
        {
            implementations["Lib.Sk"] = skiaImplementation;
        }

        return (NativeDefinition.Of(compilation, implementations), compilation);
    }

    // Compiles a library: its reference (the implementation, or a reference assembly without private members) and its
    // implementation.
    private static (MetadataReference Reference, MetadataReference Implementation) Library(string name, string source, IEnumerable<MetadataReference> platform, bool referenceOnly)
    {
        CSharpCompilation library = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(source)], platform, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        using var implementation = new MemoryStream();
        EmitResult emitted = library.Emit(implementation);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        MetadataReference image = MetadataReference.CreateFromImage(implementation.ToArray());
        if (!referenceOnly)
        {
            return (image, image);
        }

        using var reference = new MemoryStream();
        Assert.True(library.Emit(reference, options: new EmitOptions(metadataOnly: true, includePrivateMembers: false)).Success);
        return (MetadataReference.CreateFromImage(reference.ToArray()), image);
    }

    // A type by metadata name, or the type of a Denice.Sample.Pointers or Denice.Sample.Fields field ("field:Name").
    private ITypeSymbol Resolve(string name)
    {
        CSharpCompilation compilation = _sample.Value.Compilation;
        if (!name.StartsWith("field:", StringComparison.Ordinal))
        {
            return compilation.GetTypeByMetadataName(name) ?? throw new InvalidOperationException(name);
        }

        string field = name["field:".Length..];
        return FieldHolders
            .SelectMany(holder => compilation.GetTypeByMetadataName(holder)!.GetMembers(field).OfType<IFieldSymbol>())
            .Single().Type;
    }

    private INamedTypeSymbol Named(string name) => (INamedTypeSymbol)Resolve(name);

    private ITypeSymbol Special(SpecialType type) => _sample.Value.Compilation.GetSpecialType(type);
}
