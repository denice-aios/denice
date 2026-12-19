// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// An exception DN0109's flow analysis sees thrown and not yet caught: the block it is thrown in, the catch region that
/// will handle it, the finally region it is thrown inside, and its type. The state at the throw is kept under it, merged
/// into the handling catch and into every finally region it passes through, as CA2000 does.
/// </summary>
internal sealed class PendingThrow : IEquatable<PendingThrow>
{
    private PendingThrow(BasicBlock block, INamedTypeSymbol type, ImmutableStack<IOperation> callStack, bool isDefault)
    {
        BlockOrdinal = block.Ordinal;
        HandlingCatch = HandlerOf(block, type);
        ContainingFinally = ContainingRegion(block, ControlFlowRegionKind.Finally);
        Type = type;
        CallStack = callStack;
        IsDefault = isDefault;
    }

    /// <summary>Gets the ordinal of the block the exception is thrown in.</summary>
    public int BlockOrdinal { get; }

    /// <summary>Gets the catch region that handles it, if any.</summary>
    public ControlFlowRegion? HandlingCatch { get; }

    /// <summary>Gets the finally region it is thrown inside, if any.</summary>
    public ControlFlowRegion? ContainingFinally { get; }

    /// <summary>Gets the exception's type.</summary>
    public INamedTypeSymbol Type { get; }

    /// <summary>Gets the call stack of the body it is thrown in.</summary>
    public ImmutableStack<IOperation> CallStack { get; }

    /// <summary>Gets a value indicating whether this stands for any exception an operation may throw (exception paths).</summary>
    public bool IsDefault { get; }

    /// <summary>Makes the exception a throw branch throws.</summary>
    /// <param name="block">The block.</param>
    /// <param name="type">The thrown type.</param>
    /// <param name="callStack">The body's call stack.</param>
    /// <returns>The exception.</returns>
    public static PendingThrow Thrown(BasicBlock block, INamedTypeSymbol type, ImmutableStack<IOperation> callStack) =>
        new(block, type, callStack, isDefault: false);

    /// <summary>Makes the <see cref="System.Exception"/> any operation of a block may throw.</summary>
    /// <param name="block">The block.</param>
    /// <param name="exception">The <see cref="System.Exception"/> type.</param>
    /// <param name="callStack">The body's call stack.</param>
    /// <returns>The exception.</returns>
    public static PendingThrow AnyFrom(BasicBlock block, INamedTypeSymbol exception, ImmutableStack<IOperation> callStack) =>
        new(block, exception, callStack, isDefault: true);

    /// <summary>Returns the region of a kind that contains a block, innermost first.</summary>
    /// <param name="block">The block.</param>
    /// <param name="kind">The region kind.</param>
    /// <returns>The region, or null.</returns>
    public static ControlFlowRegion? ContainingRegion(BasicBlock block, ControlFlowRegionKind kind)
    {
        for (ControlFlowRegion? region = block.EnclosingRegion; region is not null; region = region.EnclosingRegion)
        {
            if (region.Kind == kind)
            {
                return region;
            }
        }

        return null;
    }

    /// <summary>Returns the same exception seen from a caller: thrown at the calling block.</summary>
    /// <param name="block">The caller's block.</param>
    /// <param name="callStack">The caller's call stack.</param>
    /// <returns>The exception.</returns>
    public PendingThrow At(BasicBlock block, ImmutableStack<IOperation> callStack) => new(block, Type, callStack, IsDefault);

    /// <inheritdoc />
    public bool Equals(PendingThrow? other) =>
        other is not null
        && BlockOrdinal == other.BlockOrdinal
        && HandlingCatch == other.HandlingCatch
        && ContainingFinally == other.ContainingFinally
        && SymbolEqualityComparer.Default.Equals(Type, other.Type)
        && CallStack.SequenceEqual(other.CallStack)
        && IsDefault == other.IsDefault;

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as PendingThrow);

    /// <inheritdoc />
    public override int GetHashCode() => (BlockOrdinal * 31) + SymbolEqualityComparer.Default.GetHashCode(Type) + (IsDefault ? 1 : 0);

    private static ControlFlowRegion? HandlerOf(BasicBlock block, INamedTypeSymbol type)
    {
        for (ControlFlowRegion? region = block.EnclosingRegion; region is not null; region = region.EnclosingRegion)
        {
            if (region.Kind != ControlFlowRegionKind.TryAndCatch)
            {
                continue;
            }

            ControlFlowRegion? handler = region.NestedRegions.Skip(1).FirstOrDefault(nested =>
                nested.Kind == ControlFlowRegionKind.Catch
                && (nested.ExceptionType is null || nested.ExceptionType.SpecialType == SpecialType.System_Object
                    || TypeFacts.DerivesFrom(type, nested.ExceptionType, baseTypesOnly: true)));
            if (handler is not null)
            {
                return handler;
            }
        }

        return null;
    }
}
