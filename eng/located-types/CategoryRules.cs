// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;

namespace Denice.LocatedTypes;

/// <summary>
/// The type categories the build computes from a category's written rule, the first built-in rules. Each rule is quoted
/// here as written (design/type-categories.json, each category's <c>rules.belongs</c>); a category with no written rule is
/// not computed, and its types take their category from the temporary decisions file (<see cref="TypeDecisions"/>).
/// The rules are checked in the order the texts give: Enum first, then Resource.
/// </summary>
internal static class CategoryRules
{
    /// <summary>The Enum category.</summary>
    internal const string Enum = "Enum";

    /// <summary>The Resource category.</summary>
    internal const string Resource = "Resource";

    // The simple name of the release class rule (1) also names; no Denice type has it yet.
    private const string NativeRelease = "NativeRelease";

    // Rule (1) of Resource: the base classes that make a type a Resource, and so make a field of that type hold one.
    private static readonly ImmutableArray<string> ReleaseBases =
        ["System.Runtime.InteropServices.SafeHandle", "System.Runtime.InteropServices.CriticalHandle", "System.Buffers.MemoryManager`1"];

    // Rule (2) of Resource: the native libraries whose objects must be released.
    private static readonly ImmutableArray<(string Namespace, string Why)> NativeLibraries =
        [("Vortice", "vortice"), ("SkiaSharp", "skia"), (NativeOwners.CefGlueNamespace, "cefglue")];

    /// <summary>
    /// The Enum rule, as written: "It is declared with enum. Checked first, so an enum that copies native constants is
    /// still Enum.".
    /// </summary>
    /// <param name="kind">The type's kind (<see cref="TypeTrace.Kind"/>).</param>
    /// <returns><see langword="true"/> for an enum.</returns>
    internal static bool IsEnum(string kind) => string.Equals(kind, "enum", StringComparison.Ordinal);

    /// <summary>
    /// Rule (1) of Resource, as written: "(1) It derives from SafeHandle, CriticalHandle, MemoryManager&lt;T&gt; or
    /// NativeRelease." Asked of a type's base classes (<see cref="TypeTrace.Derives"/>).
    /// </summary>
    /// <param name="bases">The metadata names of the type's base classes.</param>
    /// <returns>The first base that makes it a Resource, or <see langword="null"/>.</returns>
    internal static string? ReleaseBase(IEnumerable<string> bases) => bases.FirstOrDefault(IsReleaseBase);

    /// <summary>
    /// Rule (2) of Resource, the part a field's type alone decides, as written: "(2) It holds, in any field (including the
    /// hidden fields behind auto-properties, records and primary constructors), a native thing that must be released: one
    /// of the rule 1 types, a COM, Vortice, Skia or CefGlue object, or another Resource." This says whether a type in a
    /// field's type tree is one of the rule 1 types, a COM object or a Vortice, Skia or CefGlue object; whether it is
    /// another Resource is decided once every type is known (<see cref="TypeTable"/>). Tim's addition of bare nint handles
    /// is asked of the field's own type (<see cref="BareHandleWhy"/>).
    /// </summary>
    /// <param name="type">A type in the field's type tree.</param>
    /// <returns>Why it must be released (<c>rule1</c>, <c>com</c>, <c>vortice</c>, <c>skia</c> or <c>cefglue</c>), or
    /// <see langword="null"/>.</returns>
    internal static string? ReleasableWhy(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named)
        {
            return null;
        }

        if (Bases(named).Prepend(named).Any(candidate => IsReleaseBase(FieldKinds.NameOf(candidate))))
        {
            return "rule1";
        }

        if (NativeObjectType.IsComType(named))
        {
            return "com";
        }

        return named.IsValueType ? null : NativeLibraries.FirstOrDefault(library => FieldKinds.IsIn(named, library.Namespace)).Why;
    }

    /// <summary>
    /// Tim's addition to rule (2) of Resource (2026-12-17), as he gave it: "The Resource rule includes bare nint handles: a
    /// field holding a bare nint/IntPtr/nuint native handle counts as a native thing that must be released" ("nint is the
    /// worst thing we need to protect"). Asked of the field's own type, so a nint inside an array or a generic type does
    /// not count.
    /// </summary>
    /// <param name="fieldType">The field's type.</param>
    /// <returns><c>nint</c> when the field's type is <c>nint</c> (IntPtr) or <c>nuint</c> (UIntPtr), else
    /// <see langword="null"/>.</returns>
    internal static string? BareHandleWhy(ITypeSymbol fieldType) =>
        fieldType.SpecialType is SpecialType.System_IntPtr or SpecialType.System_UIntPtr ? "nint" : null;

    /// <summary>Gets a type's base classes, nearest first, as <see cref="TypeTrace.Derives"/> lists them.</summary>
    /// <param name="type">The type.</param>
    /// <returns>The base classes.</returns>
    internal static IEnumerable<INamedTypeSymbol> Bases(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (current.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType or SpecialType.System_Enum or SpecialType.System_MulticastDelegate or SpecialType.System_Delegate))
            {
                yield return current;
            }
        }
    }

    private static bool IsReleaseBase(string name) =>
        ReleaseBases.Contains(name, StringComparer.Ordinal)
        || string.Equals(name[(name.LastIndexOfAny(['.', '+']) + 1)..], NativeRelease, StringComparison.Ordinal);
}
