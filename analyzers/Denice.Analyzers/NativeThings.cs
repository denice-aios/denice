// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// What the Resource rule (DN0111) and the borrow rule (DN0112) call a native thing, in one compilation: a native handle,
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
