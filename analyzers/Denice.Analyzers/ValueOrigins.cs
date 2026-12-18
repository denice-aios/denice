// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// Reads where a value stored in a field came from (<see cref="ValueOrigin"/>), inside the method that stores it. A
/// creation, a call (a native call, a factory, an <c>await</c>) or an <c>out</c> argument a call fills is made by the
/// holder; a parameter is handed in unless it is <c>[Owned]</c>; a member read from another object or a static member of
/// another type is handed in; a local is followed to every value the method writes to it, a <c>foreach</c> variable to its
/// collection, a pattern variable to the value it matched. Constants, defaults, the holder's own members and arithmetic
/// on them add nothing.
/// </summary>
internal sealed class ValueOrigins
{
    private readonly DisposalTypes _types;
    private readonly INamedTypeSymbol _holder;
    private readonly NativeThings _natives;
    private readonly List<ValueOrigin> _found = new();
    private readonly HashSet<ILocalSymbol> _visited = new(SymbolEqualityComparer.Default);

    private ValueOrigins(DisposalTypes types, NativeThings natives, INamedTypeSymbol holder)
    {
        _natives = natives;
        _types = types;
        _holder = holder;
    }

    /// <summary>Returns where a stored value came from.</summary>
    /// <param name="value">The stored value.</param>
    /// <param name="types">The compilation's types, for the <c>[Owned]</c> and <c>[Borrowed]</c> marks.</param>
    /// <param name="natives">The compilation's native things: a new collection of them is followed to its elements.</param>
    /// <param name="holder">The type whose field stores it.</param>
    /// <returns>The origins; empty when it adds nothing (a constant, a default, the holder's own member).</returns>
    public static IReadOnlyList<ValueOrigin> Of(IOperation value, DisposalTypes types, NativeThings natives, INamedTypeSymbol holder)
    {
        var origins = new ValueOrigins(types, natives, holder);
        origins.Collect(value);
        return origins._found;
    }

    /// <summary>Returns a short name for an operation that made a value.</summary>
    /// <param name="operation">The operation.</param>
    /// <returns>The name.</returns>
    public static string MakerOf(IOperation operation) => operation switch
    {
        IInvocationOperation invocation => "call to " + invocation.TargetMethod.Name,
        IObjectCreationOperation creation => "new " + (creation.Type?.Name ?? "object"),
        IFunctionPointerInvocationOperation => "native function pointer call",
        IAwaitOperation => "await",
        _ => operation.Kind.ToString(),
    };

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
        ITupleOperation tuple => tuple.Elements,
            _ => Enumerable.Empty<IOperation>(),
        }) ?? Enumerable.Empty<IOperation>();

    private static IEnumerable<IOperation> Some(params IOperation?[] parts) => parts.OfType<IOperation>();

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
                _found.Add(ValueOrigin.From(parameter.Parameter, _types.MarkOf(parameter.Parameter)));
                return;
            case ILocalReferenceOperation local:
                CollectLocal(local.Local, RootOf(local));
                return;
            case IMemberReferenceOperation member:
                CollectMember(member);
                return;
            case IObjectCreationOperation creation when creation.Type is { } made && !_natives.IsNative(made) && _natives.Carries(made):
                // A new collection of native things holds only what is put in it.
                foreach (IOperation element in ElementsOf(creation.Initializer))
                {
                    Collect(element);
                }

                return;
            case IInvocationOperation or IObjectCreationOperation or IFunctionPointerInvocationOperation or IAwaitOperation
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
        bool own = member.Instance is IInstanceReferenceOperation { ReferenceKind: InstanceReferenceKind.ContainingTypeInstance }
            || (member.Instance is null && SymbolEqualityComparer.Default.Equals(member.Member.ContainingType?.OriginalDefinition, _holder));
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
                case IArgumentOperation { Parameter.RefKind: RefKind.Out } argument when IsLocal(argument.Value, local):
                    _found.Add(ValueOrigin.Created("out argument of " + MakerOf(argument.Parent!)));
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
}
