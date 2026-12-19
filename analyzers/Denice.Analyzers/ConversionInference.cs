// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// What DN0109's flow analysis infers about one cast or <c>is</c> pattern: whether it is a try-cast, boxes or unboxes,
/// and whether it always succeeds or always fails for the objects the operand may be.
/// </summary>
internal sealed class ConversionInference
{
    private ConversionInference(bool isTryCast, bool isBoxing, bool isUnboxing)
    {
        IsTryCast = isTryCast;
        AlwaysSucceed = !isTryCast;
        IsBoxing = isBoxing;
        IsUnboxing = isUnboxing;
    }

    /// <summary>Gets a value indicating whether the conversion is a try-cast (<c>as</c> or a pattern).</summary>
    public bool IsTryCast { get; }

    /// <summary>Gets a value indicating whether the conversion boxes a value.</summary>
    public bool IsBoxing { get; }

    /// <summary>Gets a value indicating whether the conversion unboxes a value.</summary>
    public bool IsUnboxing { get; }

    /// <summary>Gets or sets a value indicating whether the conversion always succeeds.</summary>
    public bool AlwaysSucceed { get; set; }

    /// <summary>Gets or sets a value indicating whether the conversion always fails.</summary>
    public bool AlwaysFail { get; set; }

    /// <summary>Starts the inference for a conversion between two types.</summary>
    /// <param name="targetType">The type converted to.</param>
    /// <param name="sourceType">The type converted from.</param>
    /// <param name="isTryCast">Whether the conversion is a try-cast.</param>
    /// <returns>The inference.</returns>
    public static ConversionInference Of(ITypeSymbol? targetType, ITypeSymbol? sourceType, bool isTryCast) =>
        new(
            isTryCast,
            targetType is not null && !targetType.IsValueType && sourceType?.IsValueType == true,
            targetType is not null && targetType.IsValueType && sourceType is not null && !sourceType.IsValueType);
}
