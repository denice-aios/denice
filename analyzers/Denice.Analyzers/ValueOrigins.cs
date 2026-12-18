// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// Reads where a value stored in a field came from (<see cref="ValueOrigin"/>), inside the method that stores it. A
/// creation, a call (a factory, an <c>await</c>) or an <c>out</c> argument a call fills is made by the holder; a parameter
/// is handed in unless it is <c>[Owned]</c>; a member read from another object or a static member of another type is
/// handed in; a local is followed to every value the method writes to it, a <c>foreach</c> variable to its collection, a
/// pattern variable to the value it matched. Constants, defaults, the holder's own members and arithmetic on them add
/// nothing. A raw native value (<c>nint</c>, <c>nuint</c>, a pointer) is made only by a native creation (a P/Invoke, a
/// native function pointer call, or one of .NET's native allocators); from any other call it is followed into the callee
/// (<see cref="MethodOutputs"/>: what it returns or writes to the out parameter) and its implementations, up to
/// <see cref="MaxDepth"/> calls deep; a call it cannot follow (an implementation outside this compilation, a delegate) is
/// undecidable, and a call into .NET that creates nothing hands the value in.
/// </summary>
internal sealed class ValueOrigins
{
    /// <summary>How many calls deep a raw native value is followed before it is undecidable.</summary>
    public const int MaxDepth = 8;

    private const string CallTo = "call to ";

    private readonly DisposalTypes _types;
    private readonly INamedTypeSymbol _holder;
    private readonly NativeThings _natives;
    private readonly MethodOutputs _outputs;
    private readonly int _depth;
    private readonly bool _followAll;
    private readonly List<ValueOrigin> _found = new();
    private readonly HashSet<ILocalSymbol> _visited = new(SymbolEqualityComparer.Default);

    private ValueOrigins(DisposalTypes types, NativeThings natives, MethodOutputs outputs, INamedTypeSymbol holder, int depth, bool followAll)
    {
        _followAll = followAll;
        _natives = natives;
        _types = types;
        _outputs = outputs;
        _holder = holder;
        _depth = depth;
    }

    /// <summary>Returns where a stored value came from.</summary>
    /// <param name="value">The stored value.</param>
    /// <param name="types">The compilation's types, for the <c>[Owned]</c> and <c>[Borrowed]</c> marks.</param>
    /// <param name="natives">The compilation's native things: a new collection of them is followed to its elements.</param>
    /// <param name="outputs">What the compilation's methods hand back, to follow a raw native value into a call.</param>
    /// <param name="holder">The type whose field stores it.</param>
    /// <returns>The origins; empty when it adds nothing (a constant, a default, the holder's own member).</returns>
    public static IReadOnlyList<ValueOrigin> Of(IOperation value, DisposalTypes types, NativeThings natives, MethodOutputs outputs, INamedTypeSymbol holder) =>
        Of(value, types, natives, outputs, holder, 0, followAll: false);

    /// <summary>
    /// Returns where a value came from, following every call (not only those that hand back a raw native value) and
    /// looking through a handle box (a Denice <c>Handle</c> record, a SafeHandle) to the raw value it was made from, so the
    /// origin names the native call that made the thing inside: used to pair a release with the creation it ends.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="types">The compilation's types.</param>
    /// <param name="natives">The compilation's native things.</param>
    /// <param name="outputs">What the compilation's methods hand back.</param>
    /// <param name="holder">The type whose code reads the value.</param>
    /// <returns>The origins.</returns>
    public static IReadOnlyList<ValueOrigin> OfAnyNative(IOperation value, DisposalTypes types, NativeThings natives, MethodOutputs outputs, INamedTypeSymbol holder) =>
        Of(value, types, natives, outputs, holder, 0, followAll: true);

    /// <summary>Returns a short name for an operation that made a value.</summary>
    /// <param name="operation">The operation.</param>
    /// <returns>The name.</returns>
    public static string MakerOf(IOperation operation) => operation switch
    {
        IInvocationOperation invocation => CallTo + invocation.TargetMethod.Name,
        IObjectCreationOperation creation => "new " + (creation.Type?.Name ?? "object"),
        IFunctionPointerInvocationOperation => "native function pointer call",
        IAwaitOperation => "await",
        _ => operation.Kind.ToString(),
    };

    private static List<ValueOrigin> Of(IOperation value, DisposalTypes types, NativeThings natives, MethodOutputs outputs, INamedTypeSymbol holder, int depth, bool followAll)
    {
        var origins = new ValueOrigins(types, natives, outputs, holder, depth, followAll);
        origins.Collect(value);
        return origins._found;
    }

    private static IOperation RootOf(IOperation operation)
    {
        while (operation.Parent is { } parent)
        {
            operation = parent;
        }

        return operation;
    }

    private static bool IsZero(ISymbol member) =>
        member.ContainingType?.SpecialType is SpecialType.System_IntPtr or SpecialType.System_UIntPtr && string.Equals(member.Name, "Zero", StringComparison.Ordinal);

    private static bool IsLocal(IOperation value, ILocalSymbol local) => value switch
    {
        ILocalReferenceOperation reference => SymbolEqualityComparer.Default.Equals(reference.Local, local),
        IDeclarationExpressionOperation declaration => IsLocal(declaration.Expression, local),
        IConversionOperation conversion => IsLocal(conversion.Operand, local),
        _ => false,
    };

    private static IEnumerable<IOperation> AncestorsOf(IOperation operation)
    {
        for (IOperation? current = operation.Parent; current is not null; current = current.Parent)
        {
            yield return current;
        }
    }

    private static IOperation? MatchedValueOf(IOperation pattern)
    {
        foreach (IOperation ancestor in AncestorsOf(pattern))
        {
            switch (ancestor)
            {
                case IIsPatternOperation isPattern:
                    return isPattern.Value;
                case ISwitchExpressionOperation switchExpression:
                    return switchExpression.Value;
                case ISwitchOperation switchStatement:
                    return switchStatement.Value;
            }
        }

        return null;
    }

    private static IEnumerable<IOperation> ElementsOf(IObjectOrCollectionInitializerOperation? initializer) =>
        initializer?.Initializers.SelectMany(element => element switch
        {
            IInvocationOperation add => add.Arguments.Select(argument => argument.Value),
            ISimpleAssignmentOperation assignment => Some(assignment.Value),
            _ => Enumerable.Empty<IOperation>(),
        }) ?? Enumerable.Empty<IOperation>();

    private static IEnumerable<IOperation> Some(params IOperation?[] parts) => parts.OfType<IOperation>();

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

    // The parts of a compound value that the stored value may come from.
    private static IEnumerable<IOperation> PartsOf(IOperation value) => value switch
    {
        IConversionOperation conversion => Some(conversion.Operand),
        IArrayElementReferenceOperation element => Some(element.ArrayReference),
        IConditionalOperation conditional => Some(conditional.WhenTrue, conditional.WhenFalse),
        ICoalesceOperation coalesce => Some(coalesce.Value, coalesce.WhenNull),
        IBinaryOperation binary => Some(binary.LeftOperand, binary.RightOperand),
        IUnaryOperation unary => Some(unary.Operand),
        IConditionalAccessOperation access => Some(access.WhenNotNull),
        IConditionalAccessInstanceOperation instance => Some(AncestorsOf(instance).OfType<IConditionalAccessOperation>().FirstOrDefault()?.Operation),
        ISwitchExpressionOperation @switch => @switch.Arms.Select(arm => arm.Value),
        ISimpleAssignmentOperation assignment => Some(assignment.Value),
        ITupleOperation tuple => tuple.Elements,
        IArrayCreationOperation { Initializer: { } initializer } => initializer.ElementValues,
        ICollectionExpressionOperation collection => collection.Elements,
        _ => Enumerable.Empty<IOperation>(),
    };

    private void Collect(IOperation? value)
    {
        switch (value)
        {
            case null:
                return;
            case IParameterReferenceOperation parameter:
                CollectParameter(parameter.Parameter);
                return;
            case ILocalReferenceOperation local:
                CollectLocal(local.Local, RootOf(local));
                return;
            case IMemberReferenceOperation member:
                CollectMember(member);
                return;
            case IObjectCreationOperation { Type: INamedTypeSymbol box } boxing when _followAll && _natives.IsHandleBox(box):
                foreach (IArgumentOperation argument in boxing.Arguments)
                {
                    Collect(argument.Value);
                }

                return;
            case IObjectCreationOperation creation when creation.Type is { } made && !_natives.IsNative(made) && _natives.Carries(made):
                // A new collection of native things holds only what is put in it.
                foreach (IOperation element in ElementsOf(creation.Initializer))
                {
                    Collect(element);
                }

                return;
            case IArgumentOperation { Parameter.RefKind: RefKind.Out or RefKind.Ref } argument when argument.Parent is { } call:
                CollectCall(call, argument.Parameter);
                return;
            case IInvocationOperation or IFunctionPointerInvocationOperation:
                CollectCall(value, null);
                return;
            case IObjectCreationOperation or IAwaitOperation
                or ITypeParameterObjectCreationOperation or IDynamicInvocationOperation or IDynamicObjectCreationOperation:
                _found.Add(ValueOrigin.Created(MakerOf(value)));
                return;
            default:
                foreach (IOperation part in PartsOf(value))
                {
                    Collect(part);
                }

                return;
        }
    }

    // A member of the holder itself (through this, or a static of the holder) is the holder's own state; IntPtr.Zero is a
    // constant; any other member is read from an object or type the holder was handed.
    private void CollectMember(IMemberReferenceOperation member)
    {
        bool own = IsHolderOrBase(member.Member.ContainingType)
            && (member.Instance is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance } || member.Instance is null);
        if (own || IsZero(member.Member) || member is IMethodReferenceOperation or IEventReferenceOperation)
        {
            return;
        }

        if (member is IPropertyReferenceOperation { Arguments.IsEmpty: false })
        {
            Collect(member.Instance);
            return;
        }

        _found.Add(ValueOrigin.Handed("member '" + member.Member.ContainingType?.Name + "." + member.Member.Name + "'"));
    }

    private void CollectLocal(ILocalSymbol local, IOperation root)
    {
        if (!_visited.Add(local))
        {
            return;
        }

        foreach (IOperation operation in root.DescendantsAndSelf())
        {
            switch (operation)
            {
                case IVariableDeclaratorOperation declarator when SymbolEqualityComparer.Default.Equals(declarator.Symbol, local):
                    Collect((declarator.Initializer ?? (declarator.Parent as IVariableDeclarationOperation)?.Initializer)?.Value);
                    break;
                case IAssignmentOperation { Target: ILocalReferenceOperation target } assignment
                    when SymbolEqualityComparer.Default.Equals(target.Local, local) && assignment is ISimpleAssignmentOperation or ICoalesceAssignmentOperation:
                    Collect(assignment is ISimpleAssignmentOperation simple ? simple.Value : ((ICoalesceAssignmentOperation)assignment).Value);
                    break;
                case ISimpleAssignmentOperation { Target: IArrayElementReferenceOperation { ArrayReference: ILocalReferenceOperation array } } element
                    when SymbolEqualityComparer.Default.Equals(array.Local, local):
                    Collect(element.Value);
                    break;
                case IArgumentOperation { Parameter.RefKind: RefKind.Out } argument when IsLocal(argument.Value, local) && argument.Parent is { } call:
                    CollectCall(call, argument.Parameter);
                    break;
                case IForEachLoopOperation loop when loop.Locals.Contains(local, SymbolEqualityComparer.Default):
                    Collect(loop.Collection);
                    break;
                case IDeclarationPatternOperation pattern when SymbolEqualityComparer.Default.Equals(pattern.DeclaredSymbol, local):
                    Collect(MatchedValueOf(pattern));
                    break;
            }
        }
    }

    // A parameter is handed in; when every call is followed, it is followed back to the values its callers pass.
    private void CollectParameter(IParameterSymbol parameter)
    {
        OwnershipMark mark = _types.MarkOf(parameter);
        KeyValuePair<IOperation, INamedTypeSymbol>[] passed = _followAll && _depth < MaxDepth && mark != OwnershipMark.Owned
            ? _outputs.ArgumentsFor(parameter).Concat(DeclarationsOf(parameter).SelectMany(_outputs.ArgumentsFor)).ToArray()
            : Array.Empty<KeyValuePair<IOperation, INamedTypeSymbol>>();
        if (passed.Length == 0)
        {
            _found.Add(ValueOrigin.From(parameter, mark));
            return;
        }

        foreach (KeyValuePair<IOperation, INamedTypeSymbol> argument in passed)
        {
            _found.AddRange(Of(argument.Key, _types, _natives, _outputs, argument.Value, _depth + 1, _followAll));
        }
    }

    private bool IsHolderOrBase(INamedTypeSymbol? type)
    {
        for (INamedTypeSymbol? current = _holder; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, type?.OriginalDefinition))
            {
                return true;
            }
        }

        return false;
    }

    // Where a call's result (or what it writes to an out or ref parameter) came from. Only a raw native value is followed
    // into the call; the holder made any other value a call hands back.
    private void CollectCall(IOperation call, IParameterSymbol? output)
    {
        if (call is not IInvocationOperation invocation)
        {
            _found.Add(ValueOrigin.Created(output is null ? MakerOf(call) : "out argument of " + MakerOf(call)));
            return;
        }

        IMethodSymbol method = invocation.TargetMethod;
        string name = method.ContainingType?.Name + "." + method.Name;
        if (NativeThings.IsNativeCreation(method))
        {
            _found.Add(ValueOrigin.Created((output is null ? "native call to " : "out argument of native call to ") + method.Name, method.OriginalDefinition));
            return;
        }

        if (!_followAll && !NativeThings.IsRaw(output?.Type ?? method.ReturnType))
        {
            _found.Add(ValueOrigin.Created(output is null ? MakerOf(call) : "out argument of " + MakerOf(call)));
            return;
        }

        FollowCall(method, output, name);
    }

    private void FollowCall(IMethodSymbol method, IParameterSymbol? output, string name)
    {
        if (method.MethodKind == MethodKind.DelegateInvoke)
        {
            _found.Add(ValueOrigin.Undecidable("delegate call " + name));
            return;
        }

        bool dispatched = method.ContainingType?.TypeKind == TypeKind.Interface || method.IsAbstract || method.IsVirtual || method.IsOverride;
        IMethodSymbol[] bodies = (dispatched ? _outputs.ImplementationsOf(method) : Enumerable.Empty<IMethodSymbol>())
            .Concat(MethodOutputs.HasSource(method) ? new[] { method } : Array.Empty<IMethodSymbol>())
            .Distinct<IMethodSymbol>(SymbolEqualityComparer.Default)
            .ToArray();
        if (bodies.Length == 0)
        {
            _found.Add(dispatched || method.DeclaringSyntaxReferences.Length > 0
                ? ValueOrigin.Undecidable(CallTo + name + ", whose implementation is not in this assembly")
                : ValueOrigin.Handed(CallTo + name + ", which is not a native creation"));
            return;
        }

        if (_depth >= MaxDepth)
        {
            _found.Add(ValueOrigin.Undecidable(CallTo + name + " more than " + MaxDepth + " calls deep"));
            return;
        }

        ValueOrigin[] inner = bodies
            .SelectMany(body => _outputs.Of(body, output is null ? null : body.Parameters[output.Ordinal])
                .SelectMany(value => Of(value, _types, _natives, _outputs, body.ContainingType, _depth + 1, _followAll)))
            .ToArray();
        ValueOrigin[] created = inner.Where(origin => origin.Kind == ValueOriginKind.Created)
            .GroupBy(origin => origin.Maker, SymbolEqualityComparer.Default)
            .Select(group => group.First())
            .ToArray();
        if (created.Length > 0)
        {
            // Every native call the value may come from: a release ends whichever made it.
            _found.AddRange(created.Select(origin => ValueOrigin.Created(origin.Detail + " through " + name, origin.Maker)));
        }
        else if (inner.FirstOrDefault(origin => origin.Kind == ValueOriginKind.Undecidable) is { } undecided)
        {
            _found.Add(ValueOrigin.Undecidable(undecided.Detail + " through " + name));
        }
        else if (inner.Length > 0)
        {
            _found.Add(ValueOrigin.Handed(CallTo + name + ", which hands back a value it does not make"));
        }
    }
}
