// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// Where a value the ownership analysis found in a body came from (<see cref="ValueOrigin"/>). An object the body made is
/// made by the holder: a creation, a call (a factory, an <c>await</c>) or an <c>out</c> argument a call fills; a parameter
/// is handed in unless it is <c>[Owned]</c>; a member of another object, or a static member of another type, is handed
/// in; the holder's own members, constants and zero add nothing. A collection, array or tuple the body made holds what the
/// body puts in it. A raw native value (<c>nint</c>, <c>nuint</c>, a pointer) is made only by a native creation
/// (<see cref="NativeThings.IsNativeCreation"/>); from any other call it is followed into what the callee returns or
/// leaves in the <c>out</c> parameter, and into the implementations of an interface, abstract or virtual method, up to
/// <see cref="MaxDepth"/> calls deep; a call that cannot be followed (an implementation outside this compilation, a
/// delegate) is undecidable, and a call into .NET, or a P/Invoke not marked as creating it, hands the value in. Asked to follow everything (to
/// pair a release with the native call that made what it ends), every call is followed, and a parameter is followed back to
/// the values its callers pass.
/// </summary>
internal sealed partial class OwnershipFacts
{
    /// <summary>How many calls deep a value is followed before it is undecidable.</summary>
    public const int MaxDepth = 8;

    private const string CallTo = "call to ";

    private static string MakerOf(IOperation operation) => operation switch
    {
        IInvocationOperation invocation => CallTo + invocation.TargetMethod.Name,
        IObjectCreationOperation creation => "new " + (creation.Type?.Name ?? "object"),
        IFunctionPointerInvocationOperation => "native function pointer call",
        IAwaitOperation => "await",
        _ => operation.Kind.ToString(),
    };

    // The parameters a caller may pass to instead: the same parameter of the interface members and overridden methods
    // its method implements, since a call through an interface or a base names those.
    private static IEnumerable<IParameterSymbol> DeclarationsOf(IParameterSymbol parameter)
    {
        if (parameter.ContainingSymbol is not IMethodSymbol method)
        {
            yield break;
        }

        for (IMethodSymbol? overridden = method.OverriddenMethod; overridden is not null; overridden = overridden.OverriddenMethod)
        {
            yield return overridden.Parameters[parameter.Ordinal];
        }

        foreach (IMethodSymbol member in method.ContainingType.AllInterfaces.SelectMany(type => type.GetMembers(method.Name)).OfType<IMethodSymbol>())
        {
            if (SymbolEqualityComparer.Default.Equals(method.ContainingType.FindImplementationForInterfaceMember(member), method) && member.Parameters.Length > parameter.Ordinal)
            {
                yield return member.Parameters[parameter.Ordinal];
            }
        }
    }

    private static bool Overrides(IMethodSymbol candidate, IMethodSymbol definition)
    {
        for (IMethodSymbol? current = candidate.OverriddenMethod; current is not null; current = current.OverriddenMethod)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, definition))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsHolderOrBase(INamedTypeSymbol holder, INamedTypeSymbol? type)
    {
        for (INamedTypeSymbol? current = holder; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, type?.OriginalDefinition))
            {
                return true;
            }
        }

        return false;
    }

    // Whether a member was read on the reading code's own object (this), or is a static member read by name.
    private static bool IsOwnRead(FlowEntity entity) =>
        entity.InstanceLocation.Locations.Count == 1
        && entity.InstanceLocation.Locations.Single() is { Kind: ObjectLocationKind.Symbol } instance
        && (instance.Symbol is INamedTypeSymbol || SymbolEqualityComparer.Default.Equals(instance.Symbol, entity.Symbol));

    private List<ValueOrigin> OriginsOf(PointsTo value, OwnershipBody body, INamedTypeSymbol holder, bool followAll) =>
        OriginsOf(value, body, holder, followAll, 0, new HashSet<ObjectLocation>());

    private List<ValueOrigin> OriginsOf(PointsTo value, OwnershipBody body, INamedTypeSymbol holder, bool followAll, int depth, HashSet<ObjectLocation> visited)
    {
        var found = new List<ValueOrigin>();
        foreach (ObjectLocation location in value.Locations.Where(visited.Add))
        {
            found.AddRange(OriginsOf(location, body, holder, followAll, depth, visited));
        }

        return found;
    }

    private IEnumerable<ValueOrigin> OriginsOf(ObjectLocation location, OwnershipBody body, INamedTypeSymbol holder, bool followAll, int depth, HashSet<ObjectLocation> visited) =>
        location switch
        {
            { Kind: ObjectLocationKind.Symbol, Symbol: IParameterSymbol parameter } => ParameterOrigins(parameter, followAll, depth),
            { Kind: ObjectLocationKind.Member, MemberKey: FlowEntity entity } => MemberOrigins(entity, body, holder, followAll, depth, visited),
            { Kind: ObjectLocationKind.Created, Creation: { } creation } => CreationOrigins(location, creation, body, holder, followAll, depth, visited),
            _ => Enumerable.Empty<ValueOrigin>(),
        };

    // A member of the holder itself (through this, or a static of the holder) is the holder's own state; an element of an
    // array or collection is what the array or collection holds; a captured primary-constructor parameter is that
    // parameter; any other member is read from an object or type the holder was handed.
    private IEnumerable<ValueOrigin> MemberOrigins(FlowEntity entity, OwnershipBody body, INamedTypeSymbol holder, bool followAll, int depth, HashSet<ObjectLocation> visited)
    {
        switch (entity.Symbol)
        {
            case IParameterSymbol parameter:
                return ParameterOrigins(parameter, followAll, depth);
            case null:
            case IPropertySymbol { IsIndexer: true }:
                return OriginsOf(entity.InstanceLocation, body, holder, followAll, depth, visited);
            case IMethodSymbol or IEventSymbol:
                return Enumerable.Empty<ValueOrigin>();
            case { } member when IsOwnRead(entity) && IsHolderOrBase(holder, member.ContainingType):
                return Enumerable.Empty<ValueOrigin>();
            case { } member:
                return new[] { ValueOrigin.Handed("member '" + member.ContainingType?.Name + "." + member.Name + "'") };
        }
    }

    private IEnumerable<ValueOrigin> CreationOrigins(ObjectLocation made, IOperation creation, OwnershipBody body, INamedTypeSymbol holder, bool followAll, int depth, HashSet<ObjectLocation> visited)
    {
        switch (creation)
        {
            case IArgumentOperation { Parent: { } call } argument:
                return CallOrigins(call, argument.Parameter, body, followAll, depth);
            case IInvocationOperation or IFunctionPointerInvocationOperation:
                return CallOrigins(creation, null, body, followAll, depth);
            case IArrayCreationOperation or ICollectionExpressionOperation or ITupleOperation:
            case IObjectCreationOperation { Type: { } type } when !_natives.IsNative(type) && _natives.Carries(type):
                // A collection, array or tuple the body made holds only what is put in it.
                return body.ContentsOf(made, _types).SelectMany(element => OriginsOf(body.ValueOf(element), body, holder, followAll, depth, visited));
            case IConversionOperation conversion:
                return ConvertedOrigins(conversion.Operand, body, holder, followAll, depth, visited);
            case IObjectCreationOperation { Type.SpecialType: SpecialType.System_IntPtr or SpecialType.System_UIntPtr } constant
                when constant.Arguments.All(argument => argument.Value.ConstantValue.HasValue):
                // A raw value made from a constant (a sentinel such as new IntPtr(-1)) is no native thing to release.
                return Enumerable.Empty<ValueOrigin>();
            case IObjectCreationOperation { Type: INamedTypeSymbol handle } when _natives.IsHandleBox(handle) && !_natives.OwnsItsHandle(handle) && !_natives.IsValueBox(handle):
                // A Handle to one of this process's own objects boxes no native value.
                return Enumerable.Empty<ValueOrigin>();
            case IObjectCreationOperation or IAwaitOperation or ITypeParameterObjectCreationOperation or IDynamicInvocationOperation or IDynamicObjectCreationOperation:
                return new[] { ValueOrigin.Created(MakerOf(creation)) };
            default:
                return Enumerable.Empty<ValueOrigin>();
        }
    }

    // A raw native value made from a number (or a boxed one) comes from wherever the number came from.
    private IEnumerable<ValueOrigin> ConvertedOrigins(IOperation operand, OwnershipBody body, INamedTypeSymbol holder, bool followAll, int depth, HashSet<ObjectLocation> visited)
    {
        while (operand is IConversionOperation or IParenthesizedOperation)
        {
            operand = operand is IConversionOperation inner ? inner.Operand : ((IParenthesizedOperation)operand).Operand;
        }

        switch (operand)
        {
            case IParameterReferenceOperation parameter:
                return ParameterOrigins(parameter.Parameter, followAll, depth);
            case IInvocationOperation:
                return CallOrigins(operand, null, body, followAll, depth);
            case IMemberReferenceOperation { Member: var member, Instance: var instance }
                when !(IsHolderOrBase(holder, member.ContainingType) && instance is null or IInstanceReferenceOperation):
                return new[] { ValueOrigin.Handed("member '" + member.ContainingType?.Name + "." + member.Name + "'") };
            default:
                return OriginsOf(body.ValueOf(operand), body, holder, followAll, depth, visited);
        }
    }

    // A parameter is handed in; when every call is followed, it is followed back to the values its callers pass.
    private IEnumerable<ValueOrigin> ParameterOrigins(IParameterSymbol parameter, bool followAll, int depth)
    {
        OwnershipMark mark = _types.MarkOf(parameter);
        KeyValuePair<OwnershipBody, IOperation>[] passed = followAll && depth < MaxDepth && mark != OwnershipMark.Owned
            ? new[] { parameter }.Concat(DeclarationsOf(parameter)).SelectMany(ArgumentsFor).ToArray()
            : System.Array.Empty<KeyValuePair<OwnershipBody, IOperation>>();
        return passed.Length == 0
            ? new[] { ValueOrigin.From(parameter, mark) }
            : passed.SelectMany(argument => OriginsOf(argument.Key.ValueOf(argument.Value), argument.Key, argument.Key.Holder, followAll, depth + 1, new HashSet<ObjectLocation>()));
    }

    private IEnumerable<KeyValuePair<OwnershipBody, IOperation>> ArgumentsFor(IParameterSymbol parameter) =>
        _arguments.TryGetValue(parameter.OriginalDefinition, out var passed) ? passed : Enumerable.Empty<KeyValuePair<OwnershipBody, IOperation>>();

    // Where a call's result (or what it writes to an out or ref parameter) came from. Unless every call is followed, only a
    // raw native value is followed into the call; the holder made any other value a call hands back.
    private IEnumerable<ValueOrigin> CallOrigins(IOperation call, IParameterSymbol? output, OwnershipBody body, bool followAll, int depth)
    {
        string made = output is null ? MakerOf(call) : "out argument of " + MakerOf(call);
        if (NativeThings.IsNativeCreation(call, output, body.Owner))
        {
            IMethodSymbol? maker = (call as IInvocationOperation)?.TargetMethod.OriginalDefinition;
            string through = output is null ? "native call to " : "out argument of native call to ";
            return new[] { ValueOrigin.Created(maker is null ? made : through + maker.Name, maker) };
        }

        if (call is not IInvocationOperation invocation || (!followAll && !NativeThings.IsRaw(output?.Type ?? invocation.TargetMethod.ReturnType)))
        {
            return new[] { ValueOrigin.Created(made) };
        }

        return FollowCall(invocation.TargetMethod, output, followAll, depth);
    }

    private IEnumerable<ValueOrigin> FollowCall(IMethodSymbol method, IParameterSymbol? output, bool followAll, int depth)
    {
        string name = method.ContainingType?.Name + "." + method.Name;
        if (method.MethodKind == MethodKind.DelegateInvoke)
        {
            return new[] { ValueOrigin.Undecidable("delegate call " + name) };
        }

        bool dispatched = method.ContainingType?.TypeKind == TypeKind.Interface || method.IsAbstract || method.IsVirtual || method.IsOverride;
        OwnershipBody[] bodies = (dispatched ? ImplementationsOf(method) : Enumerable.Empty<IMethodSymbol>())
            .Append(method)
            .Select(candidate => _bodies.TryGetValue(candidate.OriginalDefinition, out OwnershipBody? body) ? body : null)
            .OfType<OwnershipBody>()
            .Distinct()
            .ToArray();
        if (bodies.Length == 0)
        {
            return new[]
            {
                dispatched || (method.DeclaringSyntaxReferences.Length > 0 && !PInvoke.IsPInvoke(method))
                    ? ValueOrigin.Undecidable(CallTo + name + ", whose implementation is not in this assembly")
                    : ValueOrigin.HandedBy(CallTo + name + ", which is not a native creation", method.OriginalDefinition),
            };
        }

        if (depth >= MaxDepth)
        {
            return new[] { ValueOrigin.Undecidable(CallTo + name + " more than " + MaxDepth + " calls deep") };
        }

        ValueOrigin[] inner = bodies
            .SelectMany(body => OriginsOf(
                output is null ? body.Returned ?? PointsTo.Unknown : body.OutputOf(body.Owner.Parameters[output.Ordinal]),
                body,
                body.Holder,
                followAll,
                depth + 1,
                new HashSet<ObjectLocation>()))
            .ToArray();
        ValueOrigin[] created = inner.Where(origin => origin.Kind == ValueOriginKind.Created)
            .GroupBy(origin => origin.Maker, SymbolEqualityComparer.Default)
            .Select(group => group.First())
            .ToArray();
        if (created.Length > 0)
        {
            // Every native call the value may come from: a release ends whichever made it.
            return created.Select(origin => ValueOrigin.Created(origin.Detail + " through " + name, origin.Maker));
        }

        if (inner.FirstOrDefault(origin => origin.Kind == ValueOriginKind.Undecidable) is { } undecided)
        {
            return new[] { ValueOrigin.Undecidable(undecided.Detail + " through " + name) };
        }

        return inner.Length > 0 ? new[] { ValueOrigin.Handed(CallTo + name + ", which hands back a value it does not make") } : Enumerable.Empty<ValueOrigin>();
    }

    // The implementations in this compilation of an interface, abstract or virtual method.
    private IEnumerable<IMethodSymbol> ImplementationsOf(IMethodSymbol method)
    {
        IMethodSymbol definition = method.OriginalDefinition;
        foreach (INamedTypeSymbol type in _declared.Keys)
        {
            if (definition.ContainingType.TypeKind == TypeKind.Interface)
            {
                if (type.FindImplementationForInterfaceMember(definition) is IMethodSymbol implementation)
                {
                    yield return implementation;
                }

                continue;
            }

            foreach (IMethodSymbol candidate in type.GetMembers(definition.Name).OfType<IMethodSymbol>().Where(candidate => Overrides(candidate, definition)))
            {
                yield return candidate;
            }
        }
    }
}
