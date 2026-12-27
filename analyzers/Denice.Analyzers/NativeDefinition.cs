// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Denice.Analyzers;

/// <summary>
/// Denice's one definition of "native", built from small checks read from a type's own shape and composed into named
/// questions:
/// <list type="bullet">
/// <item><b>Is it this</b>: what the type is (<see cref="IsRawValue"/>, <see cref="IsPointer"/>, <see cref="IsDelegate"/>,
/// <see cref="IsException"/>, <see cref="IsCopyStruct"/>, <see cref="IsSafeHandle"/>, <see cref="IsGcHandle"/>,
/// <see cref="IsHandle"/>, <see cref="IsComWrappers"/>, <see cref="IsComInterface"/>).</item>
/// <item><b>Does it show this</b>: what it declares (<see cref="ShowsFixedLayout"/>, <see cref="ShowsGeneratedComClass"/>,
/// <see cref="ShowsFinalizer"/>, <see cref="ShowsPublicRelease"/>).</item>
/// <item><b>Does it have this</b>: what its fields hold, private and inherited included (<see cref="HasRawField"/>,
/// <see cref="HasGcHandleField"/>, <see cref="HasSelfRegistry"/>, <see cref="HasUnmanagedCallbackField"/>), and what it
/// boxes or holds (<see cref="BoxedType"/>, <see cref="HeldTypes"/>, <see cref="ConcreteShapes"/>).</item>
/// <item><b>The questions</b>: <see cref="KindOf"/>, asked first; <see cref="IsNativeForResourceDisposability"/> (must whoever
/// holds a value of the type release it); <see cref="IsNativeForBoundaryCrossing"/> (does native code see or call it, so it
/// must stay alive and reachable while native code has it); and <see cref="Explain"/>, every check with its source.</item>
/// </list>
/// No check reads a type's name, namespace or assembly; the runtime's own types (<c>SafeHandle</c>, <c>GCHandle</c>,
/// <c>ComWrappers</c>, <c>System.Exception</c>, <c>[UnmanagedFunctionPointer]</c>, <c>[GeneratedComClass]</c>) and
/// Denice's <c>Handle</c> are matched as resolved symbols. A compilation sees only the public and protected members of the
/// assemblies it references, and a package's reference assembly keeps no private fields at all, so a referenced type's
/// fields are read from a second view of the same references with every member imported, the implementation assemblies
/// the caller gives standing in for their reference assemblies.
/// </summary>
internal sealed class NativeDefinition
{
    private const string InteropServices = "System.Runtime.InteropServices";

    private readonly IAssemblySymbol _source;
    private readonly CSharpCompilation _fullView;
    private readonly INamedTypeSymbol?[] _safeHandles;
    private readonly INamedTypeSymbol?[] _gcHandles;
    private readonly INamedTypeSymbol? _exception;
    private readonly INamedTypeSymbol? _comWrappers;
    private readonly INamedTypeSymbol? _handle;
    private readonly INamedTypeSymbol? _handleOfT;
    private readonly INamedTypeSymbol? _unmanagedFunctionPointer;
    private readonly INamedTypeSymbol? _generatedComClass;
    private readonly ConcurrentDictionary<INamedTypeSymbol, INamedTypeSymbol> _full = new(SymbolEqualityComparer.Default);
    private readonly ConcurrentDictionary<IAssemblySymbol, INamedTypeSymbol[]> _assemblyTypes = new(SymbolEqualityComparer.Default);
    private readonly ConcurrentDictionary<ITypeSymbol, NativeKind> _kinds = new(SymbolEqualityComparer.Default);

    private NativeDefinition(Compilation compilation, IReadOnlyDictionary<string, MetadataReference> implementations)
    {
        _source = compilation.Assembly;
        _fullView = CSharpCompilation.Create(
            "Denice.NativeDefinition.FullView",
            references: compilation.References.Select(reference => ImplementationOf(compilation, reference, implementations)),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary).WithMetadataImportOptions(MetadataImportOptions.All));
        _safeHandles = new[] { compilation.GetTypeByMetadataName(InteropServices + ".SafeHandle"), compilation.GetTypeByMetadataName(InteropServices + ".CriticalHandle") };
        _gcHandles = new[] { compilation.GetTypeByMetadataName(InteropServices + ".GCHandle"), compilation.GetTypeByMetadataName(InteropServices + ".GCHandle`1") };
        _exception = compilation.GetTypeByMetadataName("System.Exception");
        _comWrappers = compilation.GetTypeByMetadataName(InteropServices + ".ComWrappers");
        _handle = compilation.GetTypeByMetadataName(KnownNamespaces.DeniceAbstractionsContracts + ".Handle");
        _handleOfT = compilation.GetTypeByMetadataName(KnownNamespaces.DeniceAbstractionsContracts + ".Handle`1");
        _unmanagedFunctionPointer = compilation.GetTypeByMetadataName(InteropServices + ".UnmanagedFunctionPointerAttribute");
        _generatedComClass = compilation.GetTypeByMetadataName(InteropServices + ".Marshalling.GeneratedComClassAttribute");
    }

    /// <summary>The two questions <see cref="Answer"/> composes.</summary>
    private enum Question
    {
        Disposability,
        Boundary,
    }

    /// <summary>Resolves the runtime's well-known types and the view of the compilation's references with every member.</summary>
    /// <param name="compilation">The compilation the questions are asked in.</param>
    /// <param name="implementations">The implementation assembly of each referenced assembly whose reference is a
    /// reference assembly (no private fields), by assembly name; none to read the references as they are.</param>
    /// <returns>The definition.</returns>
    public static NativeDefinition Of(Compilation compilation, IReadOnlyDictionary<string, MetadataReference>? implementations = null) =>
        new(compilation, implementations ?? new Dictionary<string, MetadataReference>(System.StringComparer.Ordinal));

    // ---- Is it this: what the type is ----

    /// <summary>Gets a value indicating whether the type is <c>nint</c> or <c>nuint</c>.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public static bool IsRawValue(ITypeSymbol type) => type.SpecialType is SpecialType.System_IntPtr or SpecialType.System_UIntPtr;

    /// <summary>Gets a value indicating whether the type is a pointer or a function pointer.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public static bool IsPointer(ITypeSymbol type) => type is IPointerTypeSymbol or IFunctionPointerTypeSymbol;

    /// <summary>Gets a value indicating whether the type is a delegate.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public static bool IsDelegate(ITypeSymbol type) => type.TypeKind == TypeKind.Delegate;

    /// <summary>Gets a value indicating whether the type is an interface declared <c>[ComImport]</c> or
    /// <c>[GeneratedComInterface]</c> (<see cref="NativeTypes.IsComInterface"/>).</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public static bool IsComInterface(ITypeSymbol type) => type is INamedTypeSymbol named && NativeTypes.IsComInterface(named);

    /// <summary>Gets a value indicating whether the type declares <c>[StructLayout(Sequential or Explicit)]</c>. Reported
    /// only: a layout is formatting for a copy and never makes a type native.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public static bool ShowsFixedLayout(INamedTypeSymbol type) => NativeTypes.HasNativeLayout(type);

    /// <summary>Gets a value indicating whether the type implements <c>IDisposable</c>: a release its holder can call.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public static bool ShowsPublicRelease(INamedTypeSymbol type) =>
        type.SpecialType == SpecialType.System_IDisposable || type.AllInterfaces.Any(contract => contract.SpecialType == SpecialType.System_IDisposable);

    /// <summary>Gets the types a value of the type holds: an array's element type, a generic type's type arguments
    /// (<c>Nullable&lt;T&gt;</c> included); none for a delegate or any other type.</summary>
    /// <param name="type">The type.</param>
    /// <returns>The held types.</returns>
    public static IReadOnlyList<ITypeSymbol> HeldTypes(ITypeSymbol type) => type switch
    {
        IArrayTypeSymbol array => new[] { array.ElementType },
        INamedTypeSymbol { TypeKind: not TypeKind.Delegate, IsGenericType: true } named => named.TypeArguments,
        _ => System.Array.Empty<ITypeSymbol>(),
    };

    /// <summary>Gets a value indicating whether the type derives from <c>System.Exception</c>.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public bool IsException(ITypeSymbol type) => DerivesFrom(type, _exception);

    /// <summary>Gets a value indicating whether the type is a struct other than <c>nint</c>, <c>nuint</c> and
    /// <c>GCHandle</c>: a copy.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public bool IsCopyStruct(ITypeSymbol type) => type.TypeKind == TypeKind.Struct && !IsRawValue(type) && !IsGcHandle(type);

    /// <summary>Gets a value indicating whether the type derives from <c>SafeHandle</c> or <c>CriticalHandle</c>.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public bool IsSafeHandle(ITypeSymbol type) => _safeHandles.Any(handle => DerivesFrom(type, handle));

    /// <summary>Gets a value indicating whether the type is <c>GCHandle</c> or <c>GCHandle&lt;T&gt;</c>.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public bool IsGcHandle(ITypeSymbol type) => _gcHandles.Any(handle => Same(type, handle));

    /// <summary>Gets a value indicating whether the type is, or derives from, Denice's <c>Handle</c>.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public bool IsHandle(ITypeSymbol type) => DerivesFrom(type, _handle);

    /// <summary>Gets a value indicating whether the type derives from <c>ComWrappers</c>.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public bool IsComWrappers(ITypeSymbol type) => DerivesFrom(type, _comWrappers);

    // ---- Does it show this: what it declares ----

    /// <summary>Gets a value indicating whether the class is declared <c>[GeneratedComClass]</c>.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public bool ShowsGeneratedComClass(INamedTypeSymbol type) => type.GetAttributes().Any(attribute => Same(attribute.AttributeClass, _generatedComClass));

    /// <summary>Gets a value indicating whether the type declares or inherits a finalizer (other than <c>object</c>'s).</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public bool ShowsFinalizer(INamedTypeSymbol type) => FinalizerOf(type) is not null;

    // ---- Does it have this: what its fields hold, private and inherited included ----

    /// <summary>Gets a value indicating whether the type has an instance field, its own or inherited, that is <c>nint</c>,
    /// <c>nuint</c>, a pointer or a function pointer.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public bool HasRawField(INamedTypeSymbol type) => RawFieldOf(type) is not null;

    /// <summary>Gets a value indicating whether the type has an instance field, its own or inherited, that is a
    /// <c>GCHandle</c>.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public bool HasGcHandleField(INamedTypeSymbol type) => GcHandleFieldOf(type) is not null;

    /// <summary>Gets a value indicating whether the type, or a base it inherits, has a static field whose type has that
    /// type as a type argument: a registry of its own instances.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public bool HasSelfRegistry(INamedTypeSymbol type) => SelfRegistryOf(type) is not null;

    /// <summary>Gets a value indicating whether the type has an instance field, its own or inherited, of a delegate type
    /// declared <c>[UnmanagedFunctionPointer]</c>.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public bool HasUnmanagedCallbackField(INamedTypeSymbol type) => UnmanagedCallbackFieldOf(type) is not null;

    /// <summary>Gets the <c>T</c> of the <c>Handle&lt;T&gt;</c> the type derives from; <see langword="null"/> for the plain
    /// <c>Handle</c> and for a type that is not a <c>Handle</c>.</summary>
    /// <param name="type">The type.</param>
    /// <returns>The boxed type, or <see langword="null"/>.</returns>
    public ITypeSymbol? BoxedType(ITypeSymbol type)
    {
        for (INamedTypeSymbol? current = type as INamedTypeSymbol; current is not null; current = current.BaseType)
        {
            if (Same(current, _handleOfT))
            {
                return current.TypeArguments[0];
            }
        }

        return null;
    }

    /// <summary>Gets the type itself; for an interface or abstract class, its concrete implementers in its own assembly
    /// (none when it has none there).</summary>
    /// <param name="type">The type.</param>
    /// <returns>The shapes to judge it by.</returns>
    public IReadOnlyList<INamedTypeSymbol> ConcreteShapes(INamedTypeSymbol type)
    {
        INamedTypeSymbol definition = Full(type);
        if (definition.TypeKind != TypeKind.Interface && !definition.IsAbstract)
        {
            return new[] { type };
        }

        return TypesOf(definition.ContainingAssembly)
            .Where(candidate => candidate.TypeKind == TypeKind.Class && !candidate.IsAbstract && !candidate.IsStatic && Reaches(candidate, definition))
            .ToArray();
    }

    // ---- The questions ----

    /// <summary>Gets what kind of type it is: the first of the checks that matches, in a fixed order (delegate, exception,
    /// raw value, pointer, GCHandle, SafeHandle, Handle, ComWrappers, COM interface, copy struct, managed object native code
    /// holds, raw native field by how it is released, interface or abstract class, plain data). Asked before either
    /// question, so an exception's runtime fields and a struct's layout never make it native.</summary>
    /// <param name="type">The type.</param>
    /// <returns>The kind.</returns>
    public NativeKind KindOf(ITypeSymbol type) => _kinds.GetOrAdd(type, ReadKind);

    /// <summary>Gets whether whoever holds a value of the type must release it (the Resource and borrow rules).</summary>
    /// <param name="type">The type.</param>
    /// <returns>The answer.</returns>
    public NativeAnswer IsNativeForResourceDisposability(ITypeSymbol type) => Answer(type, Question.Disposability, NewVisited());

    /// <summary>Gets whether native code sees or calls a value of the type, so it must stay alive and reachable while
    /// native code has it.</summary>
    /// <param name="type">The type.</param>
    /// <returns>The answer.</returns>
    public NativeAnswer IsNativeForBoundaryCrossing(ITypeSymbol type) => Answer(type, Question.Boundary, NewVisited());

    /// <summary>Gets every check asked for the type, its result and what it was read from, with the kind and both answers.</summary>
    /// <param name="type">The type.</param>
    /// <returns>The reading.</returns>
    public NativeReading Explain(ITypeSymbol type)
    {
        var checks = new List<NativeCheck>
        {
            Check(nameof(IsDelegate), IsDelegate(type)),
            Check(nameof(IsException), IsException(type)),
            Check(nameof(IsRawValue), IsRawValue(type)),
            Check(nameof(IsPointer), IsPointer(type)),
            Check(nameof(IsGcHandle), IsGcHandle(type)),
            Check(nameof(IsSafeHandle), IsSafeHandle(type)),
            Check(nameof(IsHandle), IsHandle(type), BoxedType(type)?.ToDisplayString() ?? string.Empty),
            Check(nameof(IsComWrappers), IsComWrappers(type)),
            Check(nameof(IsComInterface), IsComInterface(type)),
            Check(nameof(IsCopyStruct), IsCopyStruct(type)),
            Check(nameof(HeldTypes), HeldTypes(type).Count > 0, string.Join(", ", HeldTypes(type).Select(held => held.ToDisplayString()))),
        };
        if (type is INamedTypeSymbol named)
        {
            checks.Add(Check(nameof(ShowsFixedLayout), ShowsFixedLayout(named)));
            checks.Add(Check(nameof(ShowsGeneratedComClass), ShowsGeneratedComClass(named)));
            checks.Add(Field(nameof(HasGcHandleField), GcHandleFieldOf(named)));
            checks.Add(Field(nameof(HasSelfRegistry), SelfRegistryOf(named)));
            checks.Add(Field(nameof(HasUnmanagedCallbackField), UnmanagedCallbackFieldOf(named)));
            checks.Add(Field(nameof(HasRawField), RawFieldOf(named)));
            checks.Add(Check(nameof(ShowsPublicRelease), ShowsPublicRelease(named)));
            checks.Add(Check(nameof(ShowsFinalizer), ShowsFinalizer(named), FinalizerOf(named)?.ContainingType.ToDisplayString() ?? string.Empty));
            if (named.TypeKind == TypeKind.Interface || named.IsAbstract)
            {
                checks.Add(Check(nameof(ConcreteShapes), ConcreteShapes(named).Count > 0, string.Join(", ", ConcreteShapes(named).Select(shape => shape.ToDisplayString()))));
            }
        }

        return new NativeReading(KindOf(type), IsNativeForResourceDisposability(type), IsNativeForBoundaryCrossing(type), checks);
    }

    private static NativeCheck Check(string name, bool result, string source = "") => new(name, result, source);

    private static NativeCheck Field(string name, IFieldSymbol? field) =>
        new(name, field is not null, field is null ? string.Empty : field.ContainingType.ToDisplayString() + "." + field.Name);

    private static HashSet<ITypeSymbol> NewVisited() => new(SymbolEqualityComparer.Default);

    // The implementation assembly for a reference that has one, else the reference itself.
    private static MetadataReference ImplementationOf(Compilation compilation, MetadataReference reference, IReadOnlyDictionary<string, MetadataReference> implementations) =>
        compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol assembly && implementations.TryGetValue(assembly.Identity.Name, out MetadataReference? implementation)
            ? implementation
            : reference;

    // The same type, across this compilation and the full view: the same definition in the same assembly.
    private static bool Same(ITypeSymbol? type, INamedTypeSymbol? wellKnown) =>
        type is INamedTypeSymbol named && wellKnown is not null
        && string.Equals(named.OriginalDefinition.MetadataName, wellKnown.MetadataName, System.StringComparison.Ordinal)
        && string.Equals(named.OriginalDefinition.ToDisplayString(), wellKnown.ToDisplayString(), System.StringComparison.Ordinal)
        && string.Equals(named.ContainingAssembly?.Identity.Name, wellKnown.ContainingAssembly?.Identity.Name, System.StringComparison.Ordinal);

    private static bool DerivesFrom(ITypeSymbol type, INamedTypeSymbol? wellKnown)
    {
        for (ITypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (Same(current, wellKnown))
            {
                return true;
            }
        }

        return false;
    }

    private static NativeAnswer Any(IEnumerable<NativeAnswer> answers)
    {
        NativeAnswer[] all = answers.ToArray();
        if (all.Contains(NativeAnswer.Yes))
        {
            return NativeAnswer.Yes;
        }

        return all.Contains(NativeAnswer.ByWhatIsAssigned) ? NativeAnswer.ByWhatIsAssigned : NativeAnswer.No;
    }

    private static NativeAnswer YesWhen(bool value) => value ? NativeAnswer.Yes : NativeAnswer.No;

    private static string MetadataNameOf(INamedTypeSymbol type)
    {
        if (type.ContainingType is { } outer)
        {
            return MetadataNameOf(outer) + "+" + type.MetadataName;
        }

        string prefix = type.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() + "." : string.Empty;
        return prefix + type.MetadataName;
    }

    // Whether a candidate implements the interface, or derives from the abstract class.
    private static bool Reaches(INamedTypeSymbol candidate, INamedTypeSymbol definition) =>
        definition.TypeKind == TypeKind.Interface
            ? candidate.AllInterfaces.Any(contract => SymbolEqualityComparer.Default.Equals(contract.OriginalDefinition, definition))
            : DerivesFrom(candidate.BaseType!, definition);

    private static IEnumerable<INamedTypeSymbol> AllTypes(INamespaceOrTypeSymbol container) =>
        container.GetMembers().SelectMany(member => member switch
        {
            INamespaceSymbol ns => AllTypes(ns),
            INamedTypeSymbol type => AllTypes(type).Prepend(type),
            _ => Enumerable.Empty<INamedTypeSymbol>(),
        });

    private NativeKind ReadKind(ITypeSymbol type)
    {
        NativeKind? kind = KindOfWhatItIs(type);
        if (kind is not null)
        {
            return kind.Value;
        }

        if (type is not INamedTypeSymbol named)
        {
            return NativeKind.PlainData;
        }

        if (ShowsGeneratedComClass(named) || HasGcHandleField(named) || (HasSelfRegistry(named) && HasUnmanagedCallbackField(named)))
        {
            return NativeKind.ManagedSeenByNative;
        }

        if (HasRawField(named))
        {
            return ShowsPublicRelease(named) ? NativeKind.NativeProxy : ReleasedOrNot(named);
        }

        return named.TypeKind == TypeKind.Interface || named.IsAbstract ? NativeKind.Abstract : NativeKind.PlainData;
    }

    // A raw native field with no release its holder can call: released by the library's finalizer, or never.
    private NativeKind ReleasedOrNot(INamedTypeSymbol type) => ShowsFinalizer(type) ? NativeKind.NativeReleasedByLibrary : NativeKind.NativeNeverReleased;

    // The "is it this" checks, in their order; null when none matches.
    private NativeKind? KindOfWhatItIs(ITypeSymbol type)
    {
        (System.Func<ITypeSymbol, bool> Is, NativeKind Kind)[] order =
        {
            (IsDelegate, NativeKind.Delegate),
            (IsException, NativeKind.Exception),
            (IsRawValue, NativeKind.RawValue),
            (IsPointer, NativeKind.Pointer),
            (IsGcHandle, NativeKind.GCHandle),
            (IsSafeHandle, NativeKind.SafeHandle),
            (IsHandle, NativeKind.HandleBox),
            (IsComWrappers, NativeKind.ComWrappers),
            (IsComInterface, NativeKind.ComInterface),
            (IsCopyStruct, NativeKind.CopyStruct),
            (candidate => candidate.TypeKind is TypeKind.Enum or TypeKind.TypeParameter, NativeKind.PlainData),
        };
        foreach ((System.Func<ITypeSymbol, bool> @is, NativeKind kind) in order)
        {
            if (@is(type))
            {
                return kind;
            }
        }

        return null;
    }

    // One question for one type: a delegate never; an array or generic type by what it holds (any held type that is native
    // makes it native); otherwise by its kind.
    private NativeAnswer Answer(ITypeSymbol type, Question question, HashSet<ITypeSymbol> visited)
    {
        if (IsDelegate(type) || !visited.Add(type))
        {
            return NativeAnswer.No;
        }

        try
        {
            NativeAnswer held = Any(HeldTypes(type).Select(part => Answer(part, question, visited)));
            NativeAnswer own = AnswerOfKind(type, question, visited);
            return held == NativeAnswer.Yes || own == NativeAnswer.Yes ? NativeAnswer.Yes : Any(new[] { held, own });
        }
        finally
        {
            visited.Remove(type);
        }
    }

    private NativeAnswer AnswerOfKind(ITypeSymbol type, Question question, HashSet<ITypeSymbol> visited) => KindOf(type) switch
    {
        NativeKind.RawValue or NativeKind.GCHandle or NativeKind.SafeHandle or NativeKind.ComInterface or NativeKind.NativeProxy => NativeAnswer.Yes,
        NativeKind.Pointer or NativeKind.NativeReleasedByLibrary or NativeKind.NativeNeverReleased => YesWhen(question == Question.Boundary),
        NativeKind.ManagedSeenByNative => YesWhen(question == Question.Boundary || ShowsPublicRelease((INamedTypeSymbol)type)),
        NativeKind.HandleBox => AnswerOfHandle(type, question, visited),
        NativeKind.Abstract => AnswerOfShapes((INamedTypeSymbol)type, question, visited),
        _ => NativeAnswer.No,
    };

    // A Handle is native when what it boxes holds a native value: the boxed type is native, has a raw field, or has a field
    // that holds one. A type parameter is native (the Handle is made around a native value); the plain Handle cannot say.
    private NativeAnswer AnswerOfHandle(ITypeSymbol type, Question question, HashSet<ITypeSymbol> visited) =>
        BoxedType(type) switch
        {
            null => NativeAnswer.ByWhatIsAssigned,
            ITypeParameterSymbol => NativeAnswer.Yes,
            ITypeSymbol boxed => HoldsNative(boxed, question, visited),
        };

    private NativeAnswer HoldsNative(ITypeSymbol type, Question question, HashSet<ITypeSymbol> visited)
    {
        NativeAnswer itself = Answer(type, question, visited);
        if (itself == NativeAnswer.Yes || type is not INamedTypeSymbol named || IsCopyStruct(named) || IsDelegate(named))
        {
            return itself;
        }

        if (HasRawField(named))
        {
            return NativeAnswer.Yes;
        }

        if (!visited.Add(named))
        {
            return NativeAnswer.No;
        }

        try
        {
            return Any(InstanceFields(named).Select(field => HoldsNative(field.Type, question, visited)).Append(itself));
        }
        finally
        {
            visited.Remove(named);
        }
    }

    // An interface or abstract class answers as its concrete implementers do when they all agree; when they disagree, or
    // there are none in its own assembly, the type alone cannot say.
    private NativeAnswer AnswerOfShapes(INamedTypeSymbol type, Question question, HashSet<ITypeSymbol> visited)
    {
        NativeAnswer[] answers = ConcreteShapes(type).Select(shape => Answer(shape, question, visited)).Distinct().ToArray();
        return answers.Length == 1 ? answers[0] : NativeAnswer.ByWhatIsAssigned;
    }

    // The type as the full view sees it, private fields included; a type of this compilation's own source is read as it is.
    private INamedTypeSymbol Full(INamedTypeSymbol type)
    {
        INamedTypeSymbol definition = type.OriginalDefinition;
        return SymbolEqualityComparer.Default.Equals(definition.ContainingAssembly, _source) ? definition : _full.GetOrAdd(definition, FindInFullView);
    }

    private INamedTypeSymbol FindInFullView(INamedTypeSymbol definition) =>
        _fullView.References
            .Select(reference => _fullView.GetAssemblyOrModuleSymbol(reference))
            .OfType<IAssemblySymbol>()
            .Where(assembly => string.Equals(assembly.Identity.Name, definition.ContainingAssembly?.Identity.Name, System.StringComparison.Ordinal))
            .Select(assembly => assembly.GetTypeByMetadataName(MetadataNameOf(definition)))
            .FirstOrDefault(found => found is not null) ?? definition;

    // The type and each base it inherits, as the full view sees them.
    private IEnumerable<INamedTypeSymbol> Chain(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = Full(type); current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType is { } next ? Full(next) : null)
        {
            yield return current;
        }
    }

    private IEnumerable<IFieldSymbol> InstanceFields(INamedTypeSymbol type) =>
        Chain(type).SelectMany(current => current.GetMembers().OfType<IFieldSymbol>()).Where(field => !field.IsStatic && !field.IsConst);

    private IFieldSymbol? RawFieldOf(INamedTypeSymbol type) => InstanceFields(type).FirstOrDefault(field => IsRawValue(field.Type) || IsPointer(field.Type));

    private IFieldSymbol? GcHandleFieldOf(INamedTypeSymbol type) => InstanceFields(type).FirstOrDefault(field => IsGcHandle(field.Type));

    private IFieldSymbol? UnmanagedCallbackFieldOf(INamedTypeSymbol type) =>
        InstanceFields(type).FirstOrDefault(field => IsDelegate(field.Type) && field.Type.GetAttributes().Any(attribute => Same(attribute.AttributeClass, _unmanagedFunctionPointer)));

    private IFieldSymbol? SelfRegistryOf(INamedTypeSymbol type) =>
        Chain(type).SelectMany(current => current.GetMembers().OfType<IFieldSymbol>()
                .Where(field => field.IsStatic && field.Type is INamedTypeSymbol registry
                    && registry.TypeArguments.Any(argument => SymbolEqualityComparer.Default.Equals(argument.OriginalDefinition, current.OriginalDefinition))))
            .FirstOrDefault();

    private IMethodSymbol? FinalizerOf(INamedTypeSymbol type) =>
        Chain(type).SelectMany(current => current.GetMembers().OfType<IMethodSymbol>()).FirstOrDefault(method => method.MethodKind == MethodKind.Destructor);

    private INamedTypeSymbol[] TypesOf(IAssemblySymbol assembly) => _assemblyTypes.GetOrAdd(assembly, found => AllTypes(found.GlobalNamespace).ToArray());
}
