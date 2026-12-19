// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// What the Resource rule (DN0114) and the borrow rule (DN0115) call a native thing, in one compilation: a native handle,
/// pointer or <c>nint</c> (<c>nint</c>, <c>nuint</c>, a pointer, a function pointer), a <c>SafeHandle</c> or
/// <c>CriticalHandle</c>, Denice's own <c>Handle</c> (<c>Denice.Abstractions.Contracts.Handle</c>), a COM object (a COM
/// interface, as DN0108 reads one, or a <c>ComWrappers</c>), or a native library's object (a class from Vortice,
/// SharpGen, SkiaSharp or Xilium.CefGlue, or derived from one). A field holds one when its type is one, or reaches one
/// through an array element or a generic argument (a delegate's signature does not count). A struct other than
/// <c>nint</c> and <c>nuint</c> is a copy, not a native thing.
/// </summary>
internal sealed class NativeThings
{
    /// <summary>The metadata name of Denice's [Owned] mark, which DN0109 reads on parameters and this on P/Invokes.</summary>
    internal const string OwnedAttributeName = "Denice.Abstractions.Ownership.OwnedAttribute";

    private static readonly string[] LibraryNamespaces = { "Vortice", "SharpGen", "SkiaSharp", "Xilium.CefGlue" };

    // .NET's own call that loads a native library and returns its handle: the one value a native owner class may keep for
    // the whole process in a static field.
    private static readonly (string Type, string[] Names) LibraryLoader = ("System.Runtime.InteropServices.NativeLibrary", new[] { "Load", "TryLoad" });

    // .NET's own calls that allocate native memory or load a native library and return its raw address or handle.
    private static readonly (string Type, string[] Names)[] NativeAllocators =
    {
        ("System.Runtime.InteropServices.Marshal", new[] { "AllocHGlobal", "AllocCoTaskMem", "ReAllocHGlobal", "ReAllocCoTaskMem", "StringToHGlobalAnsi", "StringToHGlobalUni", "StringToHGlobalAuto", "StringToCoTaskMemAnsi", "StringToCoTaskMemUni", "StringToCoTaskMemAuto", "StringToCoTaskMemUTF8" }),
        ("System.Runtime.InteropServices.NativeMemory", new[] { "Alloc", "AllocZeroed", "AlignedAlloc", "Realloc", "AlignedRealloc" }),
        (LibraryLoader.Type, LibraryLoader.Names),
    };

    // The words a call that ends a native thing is named with (close, free, release...).
    private static readonly string[] ReleaseWords = { "dispose", "close", "release", "free", "destroy", "delete", "unref", "unload", "disconnect", "terminate", "unregister" };

    private readonly INamedTypeSymbol? _safeHandle;
    private readonly INamedTypeSymbol? _criticalHandle;
    private readonly INamedTypeSymbol? _comWrappers;
    private readonly INamedTypeSymbol? _handle;
    private readonly INamedTypeSymbol? _lazy;
    private readonly ConcurrentDictionary<ITypeSymbol, bool> _boxes = new(SymbolEqualityComparer.Default);

    private NativeThings(Compilation compilation)
    {
        _safeHandle = compilation.GetTypeByMetadataName("System.Runtime.InteropServices.SafeHandle");
        _criticalHandle = compilation.GetTypeByMetadataName("System.Runtime.InteropServices.CriticalHandle");
        _comWrappers = compilation.GetTypeByMetadataName("System.Runtime.InteropServices.ComWrappers");
        _handle = compilation.GetTypeByMetadataName(KnownNamespaces.DeniceAbstractionsContracts + ".Handle");
        _lazy = compilation.GetTypeByMetadataName("System.Lazy`1");
    }

    /// <summary>Resolves the native types of a compilation.</summary>
    /// <param name="compilation">The compilation.</param>
    /// <returns>The reading.</returns>
    public static NativeThings Of(Compilation compilation) => new(compilation);

    /// <summary>Returns whether a type is a raw native value: <c>nint</c>, <c>nuint</c>, a pointer or a function pointer
    /// (or a nullable <c>nint</c> or <c>nuint</c>, or an array of raw native values).</summary>
    /// <param name="type">The type, if known.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public static bool IsRaw(ITypeSymbol? type) => type switch
    {
        IArrayTypeSymbol array => IsRaw(array.ElementType),
        IPointerTypeSymbol or IFunctionPointerTypeSymbol => true,
        INamedTypeSymbol named when named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T => IsRaw(named.TypeArguments[0]),
        INamedTypeSymbol named => named.SpecialType is SpecialType.System_IntPtr or SpecialType.System_UIntPtr,
        _ => false,
    };

    /// <summary>Returns whether a type is or carries a raw native value (<see cref="IsRaw"/>): through an array element, a
    /// pointer target, a generic argument (a tuple's element), or an instance field of a struct. A delegate's signature does
    /// not count. The native-value confinement rule (DN0113) reads every declaration with it.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public static bool CarriesRaw(ITypeSymbol type) => CarriesRaw(type, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));

    /// <summary>
    /// Returns whether a call creates the native value it hands back (its result, or what it writes to one <c>out</c>
    /// parameter) in native code. This is the one place every rule asks it. A P/Invoke (<c>extern</c>, <c>[DllImport]</c>
    /// or <c>[LibraryImport]</c>) counts only through what its declaration marks owned: its result when it is marked
    /// <c>[return: Owned]</c>, an <c>out</c> parameter when that parameter is marked <c>[Owned]</c>. A call through a
    /// function pointer has no declaration to mark, so its result counts only when the method that makes the call is marked
    /// <c>[return: Owned]</c>. .NET's own native allocators (<c>Marshal.AllocHGlobal</c>, <c>NativeMemory.Alloc</c>,
    /// <c>NativeLibrary.Load</c> and their kin) count, as they cannot carry the mark.
    /// </summary>
    /// <param name="call">The call: an invocation or a function pointer invocation.</param>
    /// <param name="output">The <c>out</c> or <c>ref</c> parameter the value comes back through, or null for the result.</param>
    /// <param name="maker">The method (or local function or lambda) the call is made in.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public static bool IsNativeCreation(IOperation call, IParameterSymbol? output, IMethodSymbol maker) => call switch
    {
        IFunctionPointerInvocationOperation => output is null && maker.GetReturnTypeAttributes().Any(IsOwnedMark),
        IInvocationOperation { TargetMethod: var method } when PInvoke.IsPInvoke(method) =>
            (output is null ? method.GetReturnTypeAttributes() : output.OriginalDefinition.GetAttributes()).Any(IsOwnedMark),
        IInvocationOperation { TargetMethod: var method } => NativeAllocators.Any(allocator =>
            string.Equals(method.ContainingType?.ToDisplayString(), allocator.Type, StringComparison.Ordinal)
            && allocator.Names.Contains(method.Name, StringComparer.Ordinal)),
        _ => false,
    };

    /// <summary>
    /// Returns whether a method is .NET's library loader (<c>NativeLibrary.Load</c> or <c>TryLoad</c>): with an export
    /// looked up in a library (<see cref="IsLibraryExport"/>), the only native value a field of a native owner class keeps
    /// for the whole process (<see cref="OwnershipFacts.IsKeptForProcess"/>).
    /// </summary>
    /// <param name="method">The method, if known.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public static bool IsLibraryLoad(IMethodSymbol? method) =>
        method is not null && string.Equals(method.ContainingType?.ToDisplayString(), LibraryLoader.Type, StringComparison.Ordinal)
        && LibraryLoader.Names.Contains(method.Name, StringComparer.Ordinal);

    /// <summary>Returns whether an operation made a library handle: a library loader's result or its <c>out</c> argument.</summary>
    /// <param name="creation">The operation that made the value, if known.</param>
    /// <returns><see langword="true"/> when it did.</returns>
    public static bool IsLibraryLoad(IOperation? creation) =>
        (creation?.Parent is IArgumentOperation { Parent: IInvocationOperation filled } ? filled : creation) is IInvocationOperation { TargetMethod: var method }
        && IsLibraryLoad(method);

    /// <summary>
    /// Returns whether an operation makes a raw native value from a constant number (<c>new IntPtr(-1)</c>,
    /// <c>(nint)(-1)</c>): a sentinel, no native thing to release.
    /// </summary>
    /// <param name="made">The operation that made the value.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public static bool IsConstantRaw(IOperation made) => made switch
    {
        _ when made.ConstantValue.HasValue => true,
        IObjectCreationOperation { Type.SpecialType: SpecialType.System_IntPtr or SpecialType.System_UIntPtr } creation =>
            creation.Arguments.All(argument => argument.Value.ConstantValue.HasValue),
        IConversionOperation conversion => IsRaw(conversion.Type) && conversion.Operand.ConstantValue.HasValue,
        _ => false,
    };

    /// <summary>
    /// Returns whether a method looks up an export of a loaded library (<c>NativeLibrary.GetExport</c> or
    /// <c>TryGetExport</c>): the address it hands back lives exactly as long as the library, so a native owner keeps it for
    /// the process alongside the library's handle.
    /// </summary>
    /// <param name="method">The method, if known.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public static bool IsLibraryExport(IMethodSymbol? method) =>
        method is not null && string.Equals(method.ContainingType?.ToDisplayString(), LibraryLoader.Type, StringComparison.Ordinal)
        && method.Name is "GetExport" or "TryGetExport";

    /// <summary>
    /// Returns whether a call's name says it ends a native thing (close, free, release, destroy, unref...). Recognition by
    /// name is a lower bound: a release named otherwise is not seen.
    /// </summary>
    /// <param name="method">The called method.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public static bool IsRelease(IMethodSymbol method) =>
        ReleaseWords.Any(word => method.Name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);

    /// <summary>Returns whether a type is one raw native value, not a collection of them: <c>nint</c>, <c>nuint</c>, a
    /// pointer or a function pointer, or a nullable <c>nint</c> or <c>nuint</c>.</summary>
    /// <param name="type">The type, if known.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public static bool IsRawValue(ITypeSymbol? type) => type is not IArrayTypeSymbol && IsRaw(type);

    /// <summary>
    /// Returns whether a type is itself the box around one raw native handle: a <c>SafeHandle</c>, a
    /// <c>CriticalHandle</c> or a Denice <c>Handle</c>. Such a type is the native thing, so neither rule reads its own
    /// fields; a <c>SafeHandle</c> or <c>CriticalHandle</c> owns its handle and releases it in <c>ReleaseHandle</c>.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public bool IsHandleBox(INamedTypeSymbol type) =>
        TypeFacts.DerivesFrom(type, _safeHandle, baseTypesOnly: true)
        || TypeFacts.DerivesFrom(type, _criticalHandle, baseTypesOnly: true)
        || TypeFacts.DerivesFrom(type, _handle, baseTypesOnly: true);

    /// <summary>
    /// Returns whether a type is a native value the ownership analysis tracks as it tracks a disposable object: one raw
    /// native value (<see cref="IsRawValue"/>), or a Denice <c>Handle</c> record, the box that carries one. A
    /// <c>SafeHandle</c> is disposable and is tracked as one.
    /// </summary>
    /// <param name="type">The type, if known.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public bool IsNativeValue(ITypeSymbol? type) => IsRawValue(type) || IsValueBox(type);

    /// <summary>Returns whether a type is a Denice <c>Handle</c> record that boxes a native thing, so the box and what it
    /// holds are one native thing: a plain <c>Handle</c>, or a <c>Handle&lt;T&gt;</c> whose <c>T</c> is a native value or a
    /// type parameter, or a type that holds a native value or native object (<see cref="IsNative"/>) in its fields, followed
    /// through the fields of this compilation's own types transitively. A <c>T</c> that leads back to a type already being
    /// followed (a handle to its own holder) holds nothing native along that path.</summary>
    /// <param name="type">The type, if known.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public bool IsValueBox(ITypeSymbol? type) =>
        type is INamedTypeSymbol or ITypeParameterSymbol && type.IsReferenceType && TypeFacts.DerivesFrom(type, _handle, baseTypesOnly: true)
        && _boxes.GetOrAdd(type, box => BoxedTypeOf(box) is not { } boxed || HoldsNative(boxed, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default) { box }));

    /// <summary>
    /// Returns whether a type is a <c>Lazy&lt;T&gt;</c> of a raw native value: a box whose <c>Value</c> is what its factory
    /// makes, so the box and that value are one native thing, as a Denice <c>Handle</c> record and its value are.
    /// </summary>
    /// <param name="type">The type, if known.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public bool IsLazyNative(ITypeSymbol? type) =>
        type is INamedTypeSymbol { IsGenericType: true } named && SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, _lazy)
        && IsRawValue(named.TypeArguments[0]);

    /// <summary>Returns whether a type derives from <c>SafeHandle</c> or <c>CriticalHandle</c>, so it owns the handle it
    /// boxes.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public bool OwnsItsHandle(INamedTypeSymbol type) =>
        TypeFacts.DerivesFrom(type, _safeHandle, baseTypesOnly: true) || TypeFacts.DerivesFrom(type, _criticalHandle, baseTypesOnly: true);

    /// <summary>Returns whether a value of the type is, or carries, a native thing or a type the extra test accepts.</summary>
    /// <param name="type">The type.</param>
    /// <param name="extra">Which other types count (the compilation's Resources), or none.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public bool Carries(ITypeSymbol type, Func<INamedTypeSymbol, bool>? extra = null) =>
        Carries(type, extra, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));

    /// <summary>Returns whether a type is itself a native thing.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public bool IsNative(ITypeSymbol type) => type switch
    {
        IPointerTypeSymbol or IFunctionPointerTypeSymbol => true,
        INamedTypeSymbol named => named.SpecialType is SpecialType.System_IntPtr or SpecialType.System_UIntPtr
            || (named.IsReferenceType && (IsHandleBox(named) || TypeFacts.DerivesFrom(named, _comWrappers, baseTypesOnly: true)
                || NativeTypes.IsComInterface(named) || IsLibraryObject(named))),
        _ => false,
    };

    // The T of the Handle<T> a type derives from, or null when it derives only from the plain Handle.
    private static ITypeSymbol? BoxedTypeOf(ITypeSymbol type)
    {
        IEnumerable<ITypeSymbol> bases = type is ITypeParameterSymbol parameter ? parameter.ConstraintTypes : new[] { type };
        foreach (ITypeSymbol start in bases)
        {
            for (INamedTypeSymbol? current = start as INamedTypeSymbol; current is not null; current = current.BaseType)
            {
                if (current.IsGenericType && current.TypeArguments.Length == 1
                    && string.Equals(current.OriginalDefinition.ToDisplayString(), KnownNamespaces.DeniceAbstractionsContracts + ".Handle<T>", StringComparison.Ordinal))
                {
                    return current.TypeArguments[0];
                }
            }
        }

        return null;
    }

    private static bool IsOwnedMark(AttributeData attribute) =>
        string.Equals(attribute.AttributeClass?.ToDisplayString(), OwnedAttributeName, StringComparison.Ordinal);

    private static bool IsLibraryObject(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            string name = current.ContainingNamespace?.ToDisplayString() ?? string.Empty;
            if (LibraryNamespaces.Any(root => string.Equals(name, root, StringComparison.Ordinal) || name.StartsWith(root + ".", StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool CarriesRaw(ITypeSymbol type, HashSet<ITypeSymbol> visited)
    {
        if (!visited.Add(type))
        {
            return false;
        }

        return IsRaw(type) || type switch
        {
            IArrayTypeSymbol array => CarriesRaw(array.ElementType, visited),
            INamedTypeSymbol { TypeKind: TypeKind.Delegate } => false,
            INamedTypeSymbol named => named.TypeArguments.Any(argument => CarriesRaw(argument, visited))
                || (named.TypeKind == TypeKind.Struct && named.SpecialType == SpecialType.None
                    && named.GetMembers().OfType<IFieldSymbol>().Any(field => !field.IsStatic && CarriesRaw(field.Type, visited))),
            _ => false,
        };
    }

    private bool Carries(ITypeSymbol type, Func<INamedTypeSymbol, bool>? extra, HashSet<ITypeSymbol> visited)
    {
        if (!visited.Add(type))
        {
            return false;
        }

        if (IsNative(type) || (type is INamedTypeSymbol self && extra is not null && extra(self.OriginalDefinition)))
        {
            return true;
        }

        return type switch
        {
            IArrayTypeSymbol array => Carries(array.ElementType, extra, visited),
            INamedTypeSymbol { TypeKind: not TypeKind.Delegate } named => named.TypeArguments.Any(argument => Carries(argument, extra, visited)),
            _ => false,
        };
    }

    // Whether a value of the type is or holds a native thing: a raw value or a type parameter, a Handle that boxes one, a
    // native object, an array or generic argument that holds one, or a field of this compilation's own type that does.
    // A type already on the path holds nothing more along it.
    private bool HoldsNative(ITypeSymbol type, HashSet<ITypeSymbol> path)
    {
        if (IsRaw(type) || type is ITypeParameterSymbol)
        {
            return true;
        }

        if (!path.Add(type))
        {
            return false;
        }

        try
        {
            if (type.IsReferenceType && TypeFacts.DerivesFrom(type, _handle, baseTypesOnly: true))
            {
                return BoxedTypeOf(type) is not { } boxed || HoldsNative(boxed, path);
            }

            if (IsNative(type))
            {
                return true;
            }

            return type switch
            {
                IArrayTypeSymbol array => HoldsNative(array.ElementType, path),
                INamedTypeSymbol { TypeKind: not TypeKind.Delegate } named =>
                    named.TypeArguments.Any(argument => HoldsNative(argument, path))
                    || (named.Locations.Any(location => location.IsInSource)
                        && named.GetMembers().OfType<IFieldSymbol>().Any(field => !field.IsStatic && !field.IsConst && HoldsNative(field.Type, path))),
                _ => false,
            };
        }
        finally
        {
            _ = path.Remove(type);
        }
    }
}
