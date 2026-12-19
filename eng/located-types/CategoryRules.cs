// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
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

    /// <summary>
    /// The Enum rule, as written: "It is declared with enum. Checked first, so an enum that copies native constants is
    /// still Enum.".
    /// </summary>
    /// <param name="kind">The type's kind (<see cref="TypeTrace.Kind"/>).</param>
    /// <returns><see langword="true"/> for an enum.</returns>
    internal static bool IsEnum(string kind) => string.Equals(kind, "enum", StringComparison.Ordinal);

    /// <summary>
    /// Rule (1) of Resource, as written: "(1) It derives from SafeHandle, CriticalHandle, MemoryManager&lt;T&gt; or
    /// NativeRelease." Read with the analyzers' one definition of native (<c>NativeDefinition</c>), as the owner decided
    /// (2026-12-19): a type that derives from <c>SafeHandle</c> or <c>CriticalHandle</c> (<c>IsSafeHandle</c>). A
    /// <c>MemoryManager&lt;T&gt;</c> is a Resource only when it holds native memory, which rule (2) reads from its fields;
    /// <c>NativeRelease</c> is removed.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <param name="definition">The compilation's one definition of native.</param>
    /// <returns>The base that makes it one, or <see langword="null"/>.</returns>
    internal static string? HandleBase(INamedTypeSymbol type, NativeDefinition definition) =>
        Bases(type).LastOrDefault(definition.IsSafeHandle) is { } handleBase ? FieldKinds.NameOf(handleBase) : null;

    /// <summary>
    /// Rule (2) of Resource, the part a field's type alone decides, as written: "(2) It holds, in any field (including the
    /// hidden fields behind auto-properties, records and primary constructors), a native thing that must be released: one
    /// of the rule 1 types, a COM, Vortice, Skia or CefGlue object, or another Resource." With Tim's addition (2026-12-17),
    /// as he gave it: "The Resource rule includes bare nint handles: a field holding a bare nint/IntPtr/nuint native handle
    /// counts as a native thing that must be released". "A native thing that must be released" is the one definition of
    /// native's <c>IsNativeForResourceDisposability</c>; whether the field holds another Resource is decided once every
    /// type is known (<see cref="TypeTable"/>).
    /// </summary>
    /// <param name="fieldType">The field's type.</param>
    /// <param name="definition">The compilation's one definition of native.</param>
    /// <returns>The native thing as <c>name(kind)</c>: the field's type, or for a collection or array the first type it
    /// holds that must be released; empty when nothing must be released.</returns>
    internal static string Releasable(ITypeSymbol fieldType, NativeDefinition definition)
    {
        if (definition.IsNativeForResourceDisposability(fieldType) != NativeAnswer.Yes)
        {
            return string.Empty;
        }

        ITypeSymbol thing = FieldKinds.Parts(fieldType).FirstOrDefault(part => NativeDefinition.HeldTypes(part).Count == 0 && definition.IsNativeForResourceDisposability(part) == NativeAnswer.Yes) ?? fieldType;
        return $"{FieldKinds.NameOf(thing)}({definition.KindOf(thing)})";
    }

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
}
