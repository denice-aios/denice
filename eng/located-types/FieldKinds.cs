// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Denice.Analyzers;
using Microsoft.CodeAnalysis;

namespace Denice.LocatedTypes;

/// <summary>
/// What a field holds, read from its type tree (the type, its generic arguments, its array element and its pointer target):
/// the worst part wins, in the order of <see cref="Order"/>. A located type is a <see cref="Service"/>; that is decided
/// after every project has been read (<see cref="ServiceTable"/>), so <see cref="Of"/> judges the rest. So is whether a
/// struct of another project's <c>*.Native</c> assembly is a record (data) or not (native): the compiler reads other
/// projects through their reference assemblies, which drop the members that mark a record struct, so <see cref="Of"/>
/// names such a struct (<see cref="NativeUnlessRecord"/>) and the join decides from that project's own facts.
/// </summary>
internal static class FieldKinds
{
    /// <summary>A located type.</summary>
    internal const string Service = "service";

    /// <summary>A native handle: a native-object type as the analyzers define it (<see cref="NativeObjectType"/>: a pointer,
    /// <c>nint</c>, a <c>GCHandle</c>, a COM type, a safe or critical handle, a Skia, Vortice/SharpGen or CEF object), or a
    /// class or struct of a Denice <c>*.Native</c> assembly.</summary>
    internal const string Native = "native";

    /// <summary>A stream, reader, writer, file watcher, process, or a type of <c>System.Net</c>.</summary>
    internal const string Io = "io";

    /// <summary>A delegate that is not located.</summary>
    internal const string Delegate = "delegate";

    /// <summary>A Denice class, not a record, that is not located.</summary>
    internal const string DeniceObject = "object";

    /// <summary>A Denice interface that is not located.</summary>
    internal const string DeniceContract = "contract";

    /// <summary>A type of <c>System.Threading</c>, or <c>object</c>.</summary>
    internal const string Sync = "sync";

    /// <summary>Any other class of the base library or of a library.</summary>
    internal const string Other = "other";

    /// <summary>Primitives, strings, enums, records, structs and collections of data.</summary>
    internal const string Data = "data";

    /// <summary>Every kind, worst first.</summary>
    internal static readonly ImmutableArray<string> Order = [Service, Native, Io, Delegate, DeniceObject, DeniceContract, Sync, Other, Data];

    private static readonly ImmutableArray<string> IoTypes =
        ["System.IO.Stream", "System.IO.FileSystemWatcher", "System.Diagnostics.Process", "System.IO.TextReader", "System.IO.TextWriter", "System.IO.BinaryReader", "System.IO.BinaryWriter"];

    /// <summary>
    /// Gets what a field of type <paramref name="type"/> holds, the located list left out: the worst kind of any part of
    /// its tree.
    /// </summary>
    /// <param name="type">The field's type.</param>
    /// <returns>One of the kinds of <see cref="Order"/> other than <see cref="Service"/>.</returns>
    internal static string Of(ITypeSymbol type) => Worst(Parts(type).Select(One));

    /// <summary>
    /// Gets the structs of another project's <c>*.Native</c> assembly in <paramref name="type"/>'s tree: each is native
    /// unless it is a record, which only its own project's source can say; <see cref="Of"/> counts them as data.
    /// </summary>
    /// <param name="type">The field's type.</param>
    /// <returns>Their metadata names.</returns>
    internal static IEnumerable<string> NativeUnlessRecord(ITypeSymbol type) => Parts(type).Where(IsForeignNativeStruct).Select(NameOf).Distinct(StringComparer.Ordinal);

    /// <summary>Gets the worst of <paramref name="kinds"/>, in the order of <see cref="Order"/>.</summary>
    /// <param name="kinds">The kinds.</param>
    /// <returns>The worst.</returns>
    internal static string Worst(IEnumerable<string> kinds) => kinds.MinBy(kind => Order.IndexOf(kind))!;

    /// <summary>
    /// Gets every part of <paramref name="type"/>'s tree: the type itself, then its generic arguments, array element and
    /// pointer target, each with its own parts.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <returns>The parts, the type first.</returns>
    internal static IEnumerable<ITypeSymbol> Parts(ITypeSymbol type)
    {
        yield return type;
        IEnumerable<ITypeSymbol> inner = type switch
        {
            INamedTypeSymbol named => named.TypeArguments,
            IArrayTypeSymbol array => [array.ElementType],
            IPointerTypeSymbol pointer => [pointer.PointedAtType],
            _ => [],
        };

        foreach (ITypeSymbol part in inner.SelectMany(Parts))
        {
            yield return part;
        }
    }

    /// <summary>
    /// Gets the name a type is written under: its metadata name, or its display text when it has none (a pointer, an
    /// array, a type parameter).
    /// </summary>
    /// <param name="type">The type.</param>
    /// <returns>The name.</returns>
    internal static string NameOf(ITypeSymbol type) => LocatedRegistrations.NameOf(type, out _) ?? type.ToDisplayString();

    /// <summary>
    /// Gets a value indicating whether <paramref name="type"/> is declared in <paramref name="ns"/> or a namespace inside it.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <param name="ns">The namespace.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    internal static bool IsIn(ITypeSymbol type, string ns)
    {
        string declared = type.ContainingNamespace?.ToDisplayString() ?? string.Empty;
        return string.Equals(declared, ns, StringComparison.Ordinal) || declared.StartsWith(ns + ".", StringComparison.Ordinal);
    }

    private static bool DerivesFrom(ITypeSymbol type, string name)
    {
        for (ITypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (string.Equals(NameOf(current), name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsNativeAssemblyType(ITypeSymbol type) =>
        ServiceType.IsDeniceClassOrStruct(type) && type.ContainingAssembly.Name.Contains(".Native", StringComparison.Ordinal);

    // A struct of a *.Native assembly read from metadata, where a record struct cannot be told from a plain one.
    private static bool IsForeignNativeStruct(ITypeSymbol type) =>
        IsNativeAssemblyType(type) && type.TypeKind == TypeKind.Struct && type.DeclaringSyntaxReferences.IsEmpty;

    private static string One(ITypeSymbol type)
    {
        if (NativeObjectType.Is(type))
        {
            return Native;
        }

        if (type is IArrayTypeSymbol or ITypeParameterSymbol)
        {
            return Data;
        }

        if (IsNativeAssemblyType(type) && !type.IsRecord && !IsForeignNativeStruct(type))
        {
            return Native;
        }

        if (type.TypeKind == TypeKind.Delegate)
        {
            return Delegate;
        }

        if (IoTypes.Any(name => DerivesFrom(type, name)) || IsIn(type, "System.Net"))
        {
            return Io;
        }

        if (type.SpecialType == SpecialType.System_Object || IsIn(type, "System.Threading"))
        {
            return Sync;
        }

        if (ServiceType.IsDenice(type.ContainingAssembly))
        {
            return type.TypeKind switch
            {
                TypeKind.Interface => DeniceContract,
                TypeKind.Class when !type.IsRecord => DeniceObject,
                _ => Data,
            };
        }

        return type.IsValueType || type.SpecialType == SpecialType.System_String || IsIn(type, "System.Collections") ? Data : Other;
    }
}
