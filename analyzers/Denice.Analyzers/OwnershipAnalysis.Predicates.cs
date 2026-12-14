// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// The null checks DN0109's flow analysis reads at a branch, as CA2000's points-to predicate analysis reads them: a
/// comparison with null, an is-null check, an <c>is</c> pattern, string.IsNull*, Equals and ReferenceEquals make the
/// checked reference null or not null on each branch, and a branch a known null state rules out is not taken.
/// </summary>
internal sealed partial class OwnershipAnalysis
{
    private readonly Dictionary<IOperation, PredicateKind> _predicates = new();

    private static NullState Negate(NullState value) => value == NullState.Null ? NullState.NotNull : NullState.Null;

    private static bool IsValidPredicateValue(NullState value) => value is NullState.Null or NullState.NotNull;

    private static bool IsRootOfCondition(IOperation operation)
    {
        IOperation? current = operation.Parent;
        while (current is IConversionOperation or IParenthesizedOperation)
        {
            current = current.Parent;
        }

        return current is null;
    }

    private static bool IsNotNullWhenFalse(IPatternOperation pattern) =>
        pattern switch
        {
            IConstantPatternOperation { Value.ConstantValue: { HasValue: true, Value: null } } => true,
            IBinaryPatternOperation { OperatorKind: BinaryOperatorKind.Or } or => IsNotNullWhenFalse(or.LeftPattern) || IsNotNullWhenFalse(or.RightPattern),
            _ => false,
        };

    private static bool IsNotNullWhenTrue(IPatternOperation pattern) =>
        pattern switch
        {
            INegatedPatternOperation { Pattern: IConstantPatternOperation { Value.ConstantValue: { HasValue: true, Value: null } } } => true,
            IBinaryPatternOperation { OperatorKind: BinaryOperatorKind.And } and => IsNotNullWhenTrue(and.LeftPattern) || IsNotNullWhenTrue(and.RightPattern),
            _ => false,
        };

    private static PredicateKind Flip(PredicateKind kind) => kind switch
    {
        PredicateKind.AlwaysTrue => PredicateKind.AlwaysFalse,
        PredicateKind.AlwaysFalse => PredicateKind.AlwaysTrue,
        _ => kind,
    };

    private static bool IsEqualsMethod(IMethodSymbol method)
    {
        if (!string.Equals(method.Name, "Equals", StringComparison.Ordinal) || method.Parameters.Length != 1 || method.ReturnType.SpecialType != SpecialType.System_Boolean)
        {
            return false;
        }

        if (method.Parameters[0].Type.SpecialType == SpecialType.System_Object && (method.ContainingType.SpecialType == SpecialType.System_Object || method.IsOverride))
        {
            return true;
        }

        return method.ContainingType.AllInterfaces
            .Where(implemented => string.Equals(implemented.OriginalDefinition.ToDisplayString(), "System.IEquatable<T>", StringComparison.Ordinal))
            .SelectMany(implemented => implemented.GetMembers("Equals").OfType<IMethodSymbol>())
            .Any(member => SymbolEqualityComparer.Default.Equals(method.ContainingType.FindImplementationForInterfaceMember(member), method));
    }

    private bool IsNeverTaken(IOperation value, ControlFlowConditionKind condition)
    {
        if (value.Type?.SpecialType == SpecialType.System_Boolean && value.ConstantValue is { HasValue: true, Value: bool constant })
        {
            return constant ? condition == ControlFlowConditionKind.WhenFalse : condition == ControlFlowConditionKind.WhenTrue;
        }

        IReadOnlyDictionary<IOperation, PredicateKind> predicates = _pointsTo?.Predicates ?? _predicates;
        return predicates.TryGetValue(value, out PredicateKind kind)
            && ((kind == PredicateKind.AlwaysFalse && condition == ControlFlowConditionKind.WhenTrue)
                || (kind == PredicateKind.AlwaysTrue && condition == ControlFlowConditionKind.WhenFalse));
    }

    private void AnalyzePredicate(IOperation operation)
    {
        if (_condition == ControlFlowConditionKind.None || !IsRootOfCondition(operation))
        {
            return;
        }

        PredicateKind kind = PredicateOf(operation);
        if (kind != PredicateKind.Unknown || _predicates.ContainsKey(operation))
        {
            _predicates[operation] = _condition == ControlFlowConditionKind.WhenFalse ? Flip(kind) : kind;
        }
    }

    private PredicateKind PredicateOf(IOperation operation)
    {
        bool whenTrue = _condition == ControlFlowConditionKind.WhenTrue;
        switch (operation)
        {
            case IIsNullOperation isNull:
                return SetValueForIsNull(isNull.Operand, equals: whenTrue);
            case IIsPatternOperation pattern:
                return PredicateOfPattern(pattern, whenTrue);
            case IBinaryOperation binary when binary.OperatorKind is BinaryOperatorKind.Equals or BinaryOperatorKind.ObjectValueEquals:
                return SetValueForEqualsOrNotEquals(binary.LeftOperand, binary.RightOperand, equals: whenTrue);
            case IBinaryOperation binary when binary.OperatorKind is BinaryOperatorKind.NotEquals or BinaryOperatorKind.ObjectValueNotEquals:
                return SetValueForEqualsOrNotEquals(binary.LeftOperand, binary.RightOperand, equals: !whenTrue);
            case IUnaryOperation { OperatorKind: UnaryOperatorKind.Not } not:
                _condition = whenTrue ? ControlFlowConditionKind.WhenFalse : ControlFlowConditionKind.WhenTrue;
                PredicateKind inner = PredicateOf(not.Operand);
                _condition = whenTrue ? ControlFlowConditionKind.WhenTrue : ControlFlowConditionKind.WhenFalse;
                return inner == PredicateKind.Unknown ? inner : Flip(inner);
            case IConversionOperation conversion:
                return PredicateOf(conversion.Operand);
            case IParenthesizedOperation parenthesized:
                return PredicateOf(parenthesized.Operand);
            case IInvocationOperation invocation when invocation.Type?.SpecialType == SpecialType.System_Boolean:
                return PredicateOfInvocation(invocation, whenTrue);
            default:
                return PredicateKind.Unknown;
        }
    }

    private PredicateKind PredicateOfPattern(IIsPatternOperation operation, bool whenTrue)
    {
        switch (operation.Pattern)
        {
            case IDeclarationPatternOperation declaration:
                PredicateKind kind = declaration.MatchesNull ? PredicateKind.Unknown : SetValueForIsNull(declaration, equals: !whenTrue);
                if (whenTrue)
                {
                    SetValueForIsNull(operation.Value, equals: false);
                }

                return kind;
            case IDiscardPatternOperation or IRecursivePatternOperation or IRelationalPatternOperation:
                return whenTrue ? SetValueForIsNull(operation.Value, equals: false) : PredicateKind.Unknown;
            case IConstantPatternOperation constant:
                return SetValueForEqualsOrNotEquals(operation.Value, constant.Value, equals: whenTrue);
            case INegatedPatternOperation { Pattern: IConstantPatternOperation negated }:
                return SetValueForEqualsOrNotEquals(operation.Value, negated.Value, equals: !whenTrue);
            case IBinaryPatternOperation binary:
                bool notNull = whenTrue ? IsNotNullWhenTrue(binary) : IsNotNullWhenFalse(binary);
                return notNull ? SetValueForIsNull(operation.Value, equals: false) : PredicateKind.Unknown;
            default:
                return PredicateKind.Unknown;
        }
    }

    private PredicateKind PredicateOfInvocation(IInvocationOperation invocation, bool whenTrue)
    {
        IMethodSymbol method = invocation.TargetMethod;
        if (method.IsStatic && method.ReturnType.SpecialType == SpecialType.System_Boolean && method.Name.StartsWith("IsNull", StringComparison.Ordinal)
            && method.Parameters.Length == 1 && !method.Parameters[0].Type.IsValueType)
        {
            if (invocation.Arguments.Length == 1 && !whenTrue)
            {
                SetValueForIsNull(invocation.Arguments[0].Value, equals: false);
            }

            return PredicateKind.Unknown;
        }

        if (invocation.Arguments.Length == 2 && method.IsStatic && method.ContainingType.SpecialType == SpecialType.System_Object
            && method.Name is "Equals" or "ReferenceEquals")
        {
            return SetValueForEqualsOrNotEquals(invocation.Arguments[0].Value, invocation.Arguments[1].Value, equals: whenTrue);
        }

        if (invocation.Arguments.Length == 1 && invocation.Instance is not null && IsEqualsMethod(method))
        {
            return SetValueForEqualsOrNotEquals(invocation.Instance, invocation.Arguments[0].Value, equals: whenTrue);
        }

        return PredicateKind.Unknown;
    }

    private PredicateKind SetValueForIsNull(IOperation target, bool equals) =>
        SetValueForNullCompare(target, NullState.Null, equals) ?? PredicateKind.Unknown;

    private PredicateKind SetValueForEqualsOrNotEquals(IOperation left, IOperation right, bool equals) =>
        SetValueForNullCompare(left, CachedValue(right).NullState, equals)
        ?? SetValueForNullCompare(right, CachedValue(left).NullState, equals)
        ?? PredicateKind.Unknown;

    private PredicateKind? SetValueForNullCompare(IOperation target, NullState value, bool equals)
    {
        if (!IsValidPredicateValue(value) || !TryGetEntity(target, out FlowEntity entity) || !TracksEntity(entity))
        {
            return null;
        }

        PredicateKind kind = PredicateKind.Unknown;
        bool infer = !(value == NullState.NotNull && !equals);
        var keys = new List<FlowEntity> { entity };
        if (target is IFlowCaptureReferenceOperation reference && _captureCopies.TryGetValue(reference.Id, out FlowEntity? copy))
        {
            keys.Add(copy);
        }

        foreach (FlowEntity key in keys)
        {
            kind = NarrowFromPredicate(key, value, entity.Type, equals, infer, kind);
        }

        return kind;
    }

    private PredicateKind NarrowFromPredicate(FlowEntity key, NullState value, ITypeSymbol targetType, bool equals, bool infer, PredicateKind kind)
    {
        if (!TracksEntity(key))
        {
            return kind;
        }

        NullState negated = Negate(value);
        if (_state.Values.TryGetValue(key, out PointsTo? existing) && IsValidPredicateValue(existing.NullState)
            && (existing.NullState == NullState.Null || value == NullState.Null))
        {
            if ((value == existing.NullState && equals) || (negated == existing.NullState && !equals))
            {
                kind = PredicateKind.AlwaysTrue;
                negated = NullState.Invalid;
                infer = false;
            }

            if ((negated == existing.NullState && equals) || (value == existing.NullState && !equals))
            {
                kind = PredicateKind.AlwaysFalse;
                value = NullState.Invalid;
            }
        }

        if (!equals && value != NullState.Invalid && negated != NullState.Invalid)
        {
            value = negated;
        }

        if (infer)
        {
            SetPredicatedValue(key, value, targetType);
        }

        return kind;
    }

    private void SetPredicatedValue(FlowEntity key, NullState nullState, ITypeSymbol targetType)
    {
        if (!SymbolEqualityComparer.Default.Equals(targetType, key.Type))
        {
            CommonConversion conversion = _run.Compilation.ClassifyCommonConversion(targetType, key.Type);
            if (!conversion.Exists)
            {
                return;
            }

            if (!conversion.IsIdentity && !conversion.IsNumeric && !conversion.IsNullable
                && ((nullState == NullState.Null && conversion.IsImplicit) || (nullState == NullState.NotNull && !conversion.IsImplicit)))
            {
                return;
            }
        }

        PointsTo existing = _state.Values.TryGetValue(key, out PointsTo? value) ? value : DefaultValueOf(key);
        PointsTo narrowed = nullState switch
        {
            NullState.Null => existing.MakeNull(),
            NullState.NotNull => existing.MakeNonNull(),
            _ => PointsTo.Invalid,
        };
        _state.Values[key] = narrowed;
    }
}
