// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// The records the native owners report (DN0119) writes, one method per kind. Each reads one symbol, syntax node or
/// operation with the repo's own definitions (<see cref="NativeThings"/>, <see cref="DisposalTypes"/>,
/// <see cref="ServiceType"/>, the native owner table) and returns its <c>|</c>-separated record and location, or none.
/// </summary>
internal sealed class NativeOwnerFacts
{
    private const string None = "-";

    private readonly Compilation _compilation;
    private readonly ServiceType _services;
    private readonly DisposalTypes? _disposal;
    private readonly NativeThings _natives;
    private readonly INamedTypeSymbol? _genericHandle;

    /// <summary>Initializes a new instance of the <see cref="NativeOwnerFacts"/> class for one compilation.</summary>
    /// <param name="compilation">The compilation.</param>
    /// <param name="services">What a service is in it.</param>
    internal NativeOwnerFacts(Compilation compilation, ServiceType services)
    {
        _compilation = compilation;
        _services = services;
        _disposal = DisposalTypes.Of(compilation);
        _natives = NativeThings.Of(compilation);
        _genericHandle = compilation.GetTypeByMetadataName(KnownNamespaces.DeniceAbstractionsContracts + ".Handle`1");
    }

    /// <summary>The member record, for a member whose signature carries a native value:
    /// <c>member|type|name|kind|access|static|pinvoke</c>.</summary>
    /// <param name="member">A method, property or field.</param>
    /// <returns>The record and the member's location, or null.</returns>
    internal static (string Text, Location Where)? OfMember(ISymbol member)
    {
        if (member.ContainingType is null || (member.IsImplicitlyDeclared && member is not IPropertySymbol)
            || member.Locations.FirstOrDefault(location => location.IsInSource) is not { } where
            || !SignatureOf(member).Any(NativeThings.CarriesRaw))
        {
            return null;
        }

        string text = string.Join(
            "|",
            "member",
            member.ContainingType.ToDisplayString(),
            member.Name,
            member.Kind.ToString(),
            member.DeclaredAccessibility.ToString(),
            Flag(member.IsStatic),
            member is IMethodSymbol method && PInvoke.IsPInvoke(method) ? "pinvoke" : None);
        return (text, where);
    }

    /// <summary>The reference key of an identifier: <c>from|to</c>, where <c>to</c> is a Denice type, or a member as
    /// <c>type::member</c>, of a type other than the one the identifier is written in.</summary>
    /// <param name="node">An identifier or generic name.</param>
    /// <returns>The key and the identifier's location, or null.</returns>
    internal static (string Key, Location Where)? ReferenceOf(SyntaxNodeAnalysisContext node)
    {
        ISymbol? target = node.SemanticModel.GetSymbolInfo(node.Node, node.CancellationToken).Symbol;
        INamedTypeSymbol? from = node.ContainingSymbol as INamedTypeSymbol ?? node.ContainingSymbol?.ContainingType;
        INamedTypeSymbol? to = target as INamedTypeSymbol ?? target?.ContainingType;
        if (target is null || from is null || to is null || !ServiceType.IsDenice(to.ContainingAssembly)
            || SymbolEqualityComparer.Default.Equals(to.OriginalDefinition, from.OriginalDefinition))
        {
            return null;
        }

        string name = to.OriginalDefinition.ToDisplayString() + (target is INamedTypeSymbol ? string.Empty : "::" + target.Name);
        return (from.OriginalDefinition.ToDisplayString() + "|" + name, node.Node.GetLocation());
    }

    /// <summary>The crossing record, for a call that hands a native value from one type to another:
    /// <c>crossing|caller|callee::member|what crosses</c>, where what crosses lists each argument (<c>argument 'p' (type)</c>)
    /// and the return (<c>return (type)</c>) whose type carries a native value.</summary>
    /// <param name="operation">An invocation or object creation.</param>
    /// <param name="containing">The symbol the call is written in.</param>
    /// <returns>The record and the call's location, or null.</returns>
    internal static (string Text, Location Where)? OfCrossing(IOperation operation, ISymbol containing)
    {
        IMethodSymbol? method = operation switch
        {
            IInvocationOperation invocation => invocation.TargetMethod,
            IObjectCreationOperation creation => creation.Constructor,
            _ => null,
        };
        INamedTypeSymbol? caller = containing as INamedTypeSymbol ?? containing.ContainingType;
        if (method is null || caller is null || PInvoke.IsPInvoke(method) || !ServiceType.IsDenice(method.ContainingType.ContainingAssembly)
            || SymbolEqualityComparer.Default.Equals(method.ContainingType.OriginalDefinition, caller.OriginalDefinition))
        {
            return null;
        }

        string[] crossing = method.OriginalDefinition.Parameters.Where(parameter => NativeThings.CarriesRaw(parameter.Type))
            .Select(parameter => "argument '" + parameter.Name + "' (" + parameter.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) + ")")
            .Concat(method.MethodKind != MethodKind.Constructor && NativeThings.CarriesRaw(method.OriginalDefinition.ReturnType)
                ? new[] { "return (" + method.OriginalDefinition.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) + ")" }
                : Array.Empty<string>())
            .ToArray();
        if (crossing.Length == 0)
        {
            return null;
        }

        return (string.Join("|", "crossing", caller.OriginalDefinition.ToDisplayString(), CalleeOf(method), string.Join(" ; ", crossing)), operation.Syntax.GetLocation());
    }

    /// <summary>The native-name records, at the compilation's end: a crossing for each call that hands a native name from one
    /// type to another (<c>crossing|caller|callee::member|what</c>), a name candidate for each such call whose name comes
    /// from another assembly's member (<c>namecandidate|caller|callee::member|what|type::member</c>), and a name for each
    /// field, property, method return or parameter of this assembly that carries one (<c>name|type::member</c>).</summary>
    /// <param name="names">The compilation's native names.</param>
    /// <returns>The records and their locations.</returns>
    internal static IEnumerable<(string Text, Location Where)> OfNames(NativeNames names)
    {
        HashSet<ISymbol> carriers = names.Carriers();
        foreach ((INamedTypeSymbol caller, IMethodSymbol callee, string crosses, Location where, string? dependsOn) in names.Crossings(carriers))
        {
            string head = string.Join("|", dependsOn is null ? "crossing" : "namecandidate", caller.ToDisplayString(), CalleeOf(callee), crosses);
            yield return (dependsOn is null ? head : head + "|" + dependsOn, where);
        }

        foreach (ISymbol carrier in carriers.Where(carrier => carrier is not ILocalSymbol))
        {
            if (carrier.Locations.FirstOrDefault(location => location.IsInSource) is { } at)
            {
                yield return ("name|" + NativeNames.KeyOf(carrier), at);
            }
        }
    }

    /// <summary>The type record: <c>type|name|kind|disposable|service|handleOf|handleKind|handleNative|nativeFields|owner|access|interfaces</c>.</summary>
    /// <param name="type">A type declared in source.</param>
    /// <returns>The record and the type's location, or null for a type with no source location.</returns>
    internal (string Text, Location Where)? OfType(INamedTypeSymbol type)
    {
        if (type.Locations.FirstOrDefault(location => location.IsInSource) is not { } where)
        {
            return null;
        }

        ITypeSymbol? boxed = BoxedTypeOf(type);
        string text = string.Join(
            "|",
            "type",
            type.ToDisplayString(),
            type.IsRecord ? "record" : type.TypeKind.ToString(),
            Flag(_disposal is not null && _disposal.IsDisposable(type)),
            Flag(_services.Is(type)),
            boxed?.ToDisplayString() ?? None,
            boxed is null ? None : KindOf(boxed),
            boxed is null ? None : Flag(HoldsNative(boxed)),
            NativeFields(type).ToString(CultureInfo.InvariantCulture),
            NativeOwners.Table.IsAnyOwner(_compilation, type) ? "owner" : None,
            type.DeclaredAccessibility.ToString(),
            string.Join(",", type.AllInterfaces.Where(contract => ServiceType.IsDenice(contract.ContainingAssembly)).Select(contract => contract.ToDisplayString())));
        return (text, where);
    }

    private static string CalleeOf(IMethodSymbol method) =>
        method.ContainingType.OriginalDefinition.ToDisplayString() + "::" + (method.MethodKind == MethodKind.Constructor ? ".ctor" : method.Name);

    private static string Flag(bool value) => value ? "1" : "0";

    private static IEnumerable<ITypeSymbol> SignatureOf(ISymbol member) => member switch
    {
        IMethodSymbol method when method.AssociatedSymbol is null => method.Parameters.Select(parameter => parameter.Type).Append(method.ReturnType),
        IPropertySymbol property => property.Parameters.Select(parameter => parameter.Type).Append(property.Type),
        IFieldSymbol field when field.AssociatedSymbol is null => new[] { field.Type },
        _ => Array.Empty<ITypeSymbol>(),
    };

    private static string KindOf(ITypeSymbol boxed)
    {
        if (NativeThings.IsRaw(boxed))
        {
            return "raw";
        }

        return boxed.IsRecord ? boxed.TypeKind + "-record" : boxed.TypeKind.ToString();
    }

    private ITypeSymbol? BoxedTypeOf(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, _genericHandle))
            {
                return current.TypeArguments[0];
            }
        }

        return null;
    }

    private bool HoldsNative(ITypeSymbol boxed) =>
        boxed is INamedTypeSymbol named && named.GetMembers().OfType<IFieldSymbol>().Any(field => !field.IsStatic && _natives.Carries(field.Type));

    private int NativeFields(INamedTypeSymbol type) =>
        type.GetMembers().OfType<IFieldSymbol>().Count(field => !field.IsStatic && _natives.Carries(field.Type));
}
