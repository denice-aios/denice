// Copyright (c) Denice.ai. All rights reserved.

using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// What a cast or an <c>is</c> pattern tells DN0109's flow analysis about a reference being null, as CA2000's points-to
/// analysis infers it: a cast of an object to an unrelated class always fails, a try-cast of an object to a type it
/// already is always succeeds, and boxing makes a new object.
/// </summary>
internal sealed partial class OwnershipAnalysis
{
    private static bool IsInterfaceOrTypeParameter(ITypeSymbol? type) => type?.TypeKind is TypeKind.Interface or TypeKind.TypeParameter;

    private static ITypeSymbol? PatternTypeOf(IPatternOperation pattern) => pattern switch
    {
        IDeclarationPatternOperation declaration => declaration.MatchedType,
        IRecursivePatternOperation recursive => recursive.MatchedType,
        IDiscardPatternOperation discard => discard.InputType,
        IConstantPatternOperation constant => constant.Value.Type,
        _ => null,
    };

    private static PointsTo InferredValue(ConversionInference inference, PointsTo operand)
    {
        if (inference.AlwaysFail)
        {
            return operand.MakeNull();
        }

        return inference.IsTryCast && !inference.AlwaysSucceed ? operand.MakeMayBeNull() : operand;
    }

    private static bool InferNullPattern(IPatternOperation pattern, PointsTo value, ConversionInference inference)
    {
        bool direct = true;
        if (pattern is INegatedPatternOperation negated)
        {
            pattern = negated.Pattern;
            direct = false;
        }

        if (pattern is not IConstantPatternOperation { Value.ConstantValue: { HasValue: true, Value: null } })
        {
            return false;
        }

        if (value.NullState == NullState.Null)
        {
            inference.AlwaysSucceed = direct;
        }
        else if (value.NullState == NullState.NotNull)
        {
            inference.AlwaysFail = direct;
        }

        return true;
    }

    private static void InferFromTypes(PointsTo value, ITypeSymbol targetType, ConversionInference inference)
    {
        bool alwaysFails = !inference.IsBoxing && !inference.IsUnboxing && !IsInterfaceOrTypeParameter(targetType)
            && value.Locations.All(location => location.IsNull
                || (!location.IsNone && !IsInterfaceOrTypeParameter(location.Type)
                    && !TypeFacts.DerivesFrom(targetType, location.Type) && !TypeFacts.DerivesFrom(location.Type, targetType)));
        if (alwaysFails)
        {
            if (inference.IsTryCast)
            {
                inference.AlwaysFail = true;
            }

            return;
        }

        if (inference.IsTryCast && value.Locations.All(location => location.IsNone || (!location.IsNull && TypeFacts.DerivesFrom(location.Type, targetType))))
        {
            inference.AlwaysSucceed = true;
        }
    }

    private PointsTo ConversionValue(IConversionOperation operation, PointsTo value)
    {
        ConversionInference? inferred = null;
        if (value.NullState == NullState.NotNull)
        {
            ConversionInference inference = ConversionInference.Of(operation.Type, operation.Operand.Type, operation.IsTryCast);
            if (operation.Conversion.Exists && TryInfer(operation.Operand, operation.Type, operation, inference))
            {
                inferred = inference;
                value = InferredValue(inference, value);
            }
            else
            {
                value = value.MakeMayBeNull();
            }
        }

        return BoxOrUnbox(value, operation, operation.Type, inferred ?? ConversionInference.Of(operation.Type, operation.Operand.Type, operation.IsTryCast));
    }

    private PointsTo AssignedValueForPattern(IIsPatternOperation operation, PointsTo operand)
    {
        PointsTo value = operand;
        ConversionInference? inferred = null;
        ITypeSymbol? patternType = PatternTypeOf(operation.Pattern);
        if (operand.NullState == NullState.NotNull && ShouldTrack(operation.Value.Type))
        {
            ConversionInference inference = ConversionInference.Of(patternType, operation.Value.Type, isTryCast: true);
            if (TryInfer(operation.Value, patternType, operation, inference))
            {
                inferred = inference;
                value = InferredValue(inference, operand);
            }
            else
            {
                value = operand.MakeMayBeNull();
            }
        }

        // The pattern's variable is of the pattern's type, not the bool the is-pattern yields.
        return BoxOrUnbox(value, operation, patternType, inferred ?? ConversionInference.Of(patternType, operation.Value.Type, isTryCast: true));
    }

    private bool TryInfer(IOperation operand, ITypeSymbol? targetType, IOperation operation, ConversionInference inference)
    {
        if (operand.Kind == OperationKind.Throw)
        {
            return true;
        }

        PointsTo value = CachedValue(operand);
        if (value.Kind != PointsToKind.Known)
        {
            return false;
        }

        if (!inference.IsTryCast && value.Locations.Any(location => location.IsNull))
        {
            return true;
        }

        if (operation is IIsPatternOperation isPattern && InferNullPattern(isPattern.Pattern, value, inference))
        {
            return true;
        }

        if (targetType is null)
        {
            return false;
        }

        InferFromTypes(value, targetType, inference);
        return true;
    }

    private PointsTo BoxOrUnbox(PointsTo value, IOperation operation, ITypeSymbol? type, ConversionInference inference)
    {
        if (inference.IsBoxing && type is not null)
        {
            return PointsTo.To(ObjectLocation.Created(operation, type, _frame.CallStack), mayBeNull: false);
        }

        return inference.IsUnboxing && TypeFacts.IsNonNullableValueType(type) ? PointsTo.NoLocation : value;
    }
}
