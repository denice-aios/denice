// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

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
    private static readonly string[] LibraryNamespaces = { "Vortice", "SharpGen", "SkiaSharp", "Xilium.CefGlue" };

    // .NET's own calls that allocate native memory or load a native library and return its raw address or handle.
    private static readonly (string Type, string[] Names)[] NativeAllocators =
    {
        ("System.Runtime.InteropServices.Marshal", new[] { "AllocHGlobal", "AllocCoTaskMem", "ReAllocHGlobal", "ReAllocCoTaskMem", "StringToHGlobalAnsi", "StringToHGlobalUni", "StringToHGlobalAuto", "StringToCoTaskMemAnsi", "StringToCoTaskMemUni", "StringToCoTaskMemAuto", "StringToCoTaskMemUTF8" }),
        ("System.Runtime.InteropServices.NativeMemory", new[] { "Alloc", "AllocZeroed", "AlignedAlloc", "Realloc", "AlignedRealloc" }),
        ("System.Runtime.InteropServices.NativeLibrary", new[] { "Load", "TryLoad" }),
    };

    // The words a native declaration that makes a native name is named with (glGenTextures, glCreateProgram, cuMemAlloc).
    private static readonly string[] NameCreationWords = { "gen", "create", "alloc", "new" };

    // The words a call that ends a native thing is named with (close, free, release...).
    private static readonly string[] ReleaseWords = { "dispose", "close", "release", "free", "destroy", "delete", "unref", "unload", "disconnect", "terminate", "unregister" };

    private readonly INamedTypeSymbol? _safeHandle;
    private readonly INamedTypeSymbol? _criticalHandle;
    private readonly INamedTypeSymbol? _comWrappers;
    private readonly INamedTypeSymbol? _handle;

    private NativeThings(Compilation compilation)
    {
        _safeHandle = compilation.GetTypeByMetadataName("System.Runtime.InteropServices.SafeHandle");
        _criticalHandle = compilation.GetTypeByMetadataName("System.Runtime.InteropServices.CriticalHandle");
        _comWrappers = compilation.GetTypeByMetadataName("System.Runtime.InteropServices.ComWrappers");
        _handle = compilation.GetTypeByMetadataName(KnownNamespaces.DeniceAbstractionsContracts + ".Handle");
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

    /// <summary>Returns whether a type is or carries a raw native value (<see cref="IsRaw"/>), or is a Denice <c>Handle</c>
    /// (<see cref="IsHandleValue"/>: Tim's ruling, a wrapper holding a raw native value is a raw native value): through an
    /// array element, a pointer target, a generic argument (a tuple's element), or an instance field of a struct. A
    /// delegate's signature does not count. The native-value confinement rule (DN0113) reads every declaration with it.</summary>
    /// <param name="type">The type.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public static bool CarriesRaw(ITypeSymbol type) => CarriesRaw(type, new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default));

    /// <summary>Returns whether a type is an integer (or a nullable one), the type a native name has
    /// (<see cref="IsNameCreation"/>).</summary>
    /// <param name="type">The type, if known.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public static bool IsInteger(ITypeSymbol? type) => type switch
    {
        null => false,
        INamedTypeSymbol named when named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T => IsInteger(named.TypeArguments[0]),
        _ => type.SpecialType is SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Int32
            or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64,
    };

    /// <summary>
    /// Returns whether a call makes a native name: a native resource a library names with an integer, not a native value
    /// (a GL texture from <c>glGenTextures</c>, a GL program from <c>glCreateProgram</c>, a CUDA device pointer from
    /// <c>cuMemAlloc</c>). The call is a native declaration (a P/Invoke, read by its entry point, or the Invoke of a
    /// delegate marked <c>[UnmanagedFunctionPointer]</c>, read by the delegate's name) whose name says it makes something
    /// (gen, create, alloc, new); its integer out arguments are the names it made, and so is its integer return when it has no out,
    /// ref or pointer argument (otherwise the return is a status: cuMemAlloc, AudioConverterNew).
    /// </summary>
    /// <param name="method">The called method.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public static bool IsNameCreation(IMethodSymbol method)
    {
        string? name = NativeNameOf(method);
        return name is not null && NameCreationWords.Any(word => name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);
    }

    /// <summary>Returns whether a method is the Invoke of a delegate marked <c>[UnmanagedFunctionPointer]</c>: a call into
    /// native code, as a P/Invoke is.</summary>
    /// <param name="method">The method.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public static bool IsNativeDelegateInvoke(IMethodSymbol method) =>
        method.MethodKind == MethodKind.DelegateInvoke
        && method.ContainingType.GetAttributes().Any(attribute => WellKnownType.Is(attribute.AttributeClass, KnownNamespaces.SystemRuntimeInteropServices, "UnmanagedFunctionPointerAttribute"));

    /// <summary>Returns whether a method is a call into native code: a P/Invoke (<see cref="PInvoke.IsPInvoke"/>) or the
    /// Invoke of a native delegate (<see cref="IsNativeDelegateInvoke"/>).</summary>
    /// <param name="method">The method.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public static bool IsNativeCall(IMethodSymbol method) => PInvoke.IsPInvoke(method) || IsNativeDelegateInvoke(method);

    /// <summary>Returns whether a type is Denice's own <c>Handle</c> (<c>Denice.Abstractions.Contracts.Handle</c>) or a
    /// record derived from it (every <c>Handle&lt;T&gt;</c>, whatever its <c>T</c>). It is read by name
    /// (<see cref="HandlesOf"/>), so a compilation that only references the contracts sees it too.</summary>
    /// <param name="type">The type, if known.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    public static bool IsHandleValue(ITypeSymbol? type) => HandlesOf(type).Any(handle => handle.Arity == 0);

    /// <summary>Returns the <c>T</c> of the Denice <c>Handle&lt;T&gt;</c> a type derives from (read by name, as
    /// <see cref="IsHandleValue"/> reads it), or null when it derives from none. The generic record itself derives from no
    /// <c>Handle&lt;T&gt;</c>.</summary>
    /// <param name="type">The type.</param>
    /// <returns>The boxed type, or null.</returns>
    public static ITypeSymbol? BoxedTypeOf(INamedTypeSymbol type) =>
        HandlesOf(type.BaseType).FirstOrDefault(handle => handle.Arity == 1)?.TypeArguments[0];

    /// <summary>
    /// Returns whether a call creates a native thing in native code: a P/Invoke (<c>extern</c>, <c>[DllImport]</c> or
    /// <c>[LibraryImport]</c>), or one of .NET's own native allocators (<c>Marshal.AllocHGlobal</c>,
    /// <c>NativeMemory.Alloc</c>, <c>NativeLibrary.Load</c> and their kin).
    /// </summary>
    /// <param name="method">The called method.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public static bool IsNativeCreation(IMethodSymbol method) =>
        method.IsExtern
        || method.GetAttributes().Any(attribute => WellKnownType.Is(attribute.AttributeClass, KnownNamespaces.SystemRuntimeInteropServices, "DllImportAttribute")
            || WellKnownType.Is(attribute.AttributeClass, KnownNamespaces.SystemRuntimeInteropServices, "LibraryImportAttribute"))
        || NativeAllocators.Any(allocator => string.Equals(method.ContainingType?.ToDisplayString(), allocator.Type, StringComparison.Ordinal)
            && allocator.Names.Contains(method.Name, StringComparer.Ordinal));

    /// <summary>Returns whether a call's name says it ends a native thing (close, free, release, destroy, unref...).</summary>
    /// <param name="method">The called method.</param>
    /// <returns><see langword="true"/> when it does.</returns>
    public static bool IsRelease(IMethodSymbol method) =>
        ReleaseWords.Any(word => method.Name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);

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

    // The name a native declaration is read by: a native delegate's type name, a P/Invoke's entry point; null for any other
    // method.
    private static string? NativeNameOf(IMethodSymbol method)
    {
        if (method.MethodKind == MethodKind.DelegateInvoke)
        {
            return IsNativeDelegateInvoke(method) ? method.ContainingType.Name : null;
        }

        return PInvoke.IsPInvoke(method) ? EntryPointOf(method) : null;
    }

    // A P/Invoke's native entry point: [DllImport]'s or [LibraryImport]'s EntryPoint when given, else the method's name.
    private static string EntryPointOf(IMethodSymbol method) =>
        method.GetAttributes()
            .Where(attribute => WellKnownType.Is(attribute.AttributeClass, KnownNamespaces.SystemRuntimeInteropServices, "DllImportAttribute")
                || WellKnownType.Is(attribute.AttributeClass, KnownNamespaces.SystemRuntimeInteropServices, "LibraryImportAttribute"))
            .SelectMany(attribute => attribute.NamedArguments)
            .Where(argument => string.Equals(argument.Key, "EntryPoint", StringComparison.Ordinal))
            .Select(argument => argument.Value.Value as string)
            .FirstOrDefault(entry => entry is not null) ?? method.Name;

    // A type and its base types that are Denice's own Handle or Handle<T>, matched by namespace and name: the one way a
    // Handle is identified.
    private static IEnumerable<INamedTypeSymbol> HandlesOf(ITypeSymbol? type)
    {
        for (INamedTypeSymbol? current = type as INamedTypeSymbol; current is not null && current.IsReferenceType; current = current.BaseType)
        {
            if (WellKnownType.Is(current, KnownNamespaces.DeniceAbstractionsContracts, "Handle"))
            {
                yield return current;
            }
        }
    }

    private static bool CarriesRaw(ITypeSymbol type, HashSet<ITypeSymbol> visited)
    {
        if (!visited.Add(type))
        {
            return false;
        }

        return IsRaw(type) || IsHandleValue(type) || type switch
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
}
