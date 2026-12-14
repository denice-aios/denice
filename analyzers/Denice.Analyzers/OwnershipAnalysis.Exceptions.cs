// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// How DN0109's flow analysis carries states along exceptions, as CA2000 does: the state at a throw is kept until a catch
/// that handles it, or a finally region it passes, merges it in; on the exception-path pass, every operation that may
/// throw (a call that is not followed, or a member access on a reference that may be null) adds the state at it as an
/// exception of type <see cref="System.Exception"/>.
/// </summary>
internal sealed partial class OwnershipAnalysis
{
    private static bool IsFirstBlockOf(BasicBlock block, ControlFlowRegionKind kind) => IsFirstOrLastBlockOf(block, kind, first: true, out _);

    private static bool IsLastBlockOf(BasicBlock block, ControlFlowRegionKind kind, out ControlFlowRegion? region) =>
        IsFirstOrLastBlockOf(block, kind, first: false, out region);

    private static bool IsFirstOrLastBlockOf(BasicBlock block, ControlFlowRegionKind kind, bool first, out ControlFlowRegion? found)
    {
        found = null;
        for (ControlFlowRegion? region = block.EnclosingRegion; region is not null; region = region.EnclosingRegion)
        {
            if ((first ? region.FirstBlockOrdinal : region.LastBlockOrdinal) != block.Ordinal)
            {
                return false;
            }

            if (region.Kind == kind)
            {
                found = region;
                return true;
            }
        }

        return false;
    }

    private static bool ContainsRegion(ControlFlowRegion outer, ControlFlowRegion inner)
    {
        for (ControlFlowRegion? region = inner; region is not null; region = region.EnclosingRegion)
        {
            if (region == outer)
            {
                return true;
            }
        }

        return false;
    }

    private static void UpdateExistingEntries(OwnershipState target, OwnershipState source)
    {
        foreach (FlowEntity entity in target.Values.Keys.ToArray())
        {
            if (source.Values.TryGetValue(entity, out PointsTo? value))
            {
                target.Values[entity] = value;
            }
        }

        foreach (ObjectLocation location in target.Disposal.Keys.ToArray())
        {
            if (source.Disposal.TryGetValue(location, out DisposeState? state))
            {
                target.Disposal[location] = state;
            }
        }
    }

    private static void AddMissingEntries(OwnershipState target, OwnershipState source)
    {
        foreach (KeyValuePair<FlowEntity, PointsTo> entry in source.Values.Where(entry => !target.Values.ContainsKey(entry.Key)))
        {
            target.Values.Add(entry.Key, entry.Value);
        }

        foreach (KeyValuePair<ObjectLocation, DisposeState> entry in source.Disposal.Where(entry => !target.Disposal.ContainsKey(entry.Key)))
        {
            target.Disposal.Add(entry.Key, entry.Value);
        }
    }

    private static bool Handles(BasicBlock block, PendingThrow pending, ITypeSymbol? caughtType)
    {
        if (pending.HandlingCatch == block.EnclosingRegion)
        {
            return true;
        }

        if (caughtType is not null || PendingThrow.ContainingRegion(block, ControlFlowRegionKind.TryAndFinally) is not { } tryAndFinally)
        {
            return false;
        }

        ControlFlowRegion tryRegion = tryAndFinally.NestedRegions[0];
        return tryRegion.FirstBlockOrdinal <= pending.BlockOrdinal && tryRegion.LastBlockOrdinal >= pending.BlockOrdinal;
    }

    private void RecordThrow(BasicBlock block, ITypeSymbol? type)
    {
        if (type is INamedTypeSymbol exception && TypeFacts.DerivesFrom(exception, _types.Exception, baseTypesOnly: true))
        {
            _unhandled[PendingThrow.Thrown(block, exception, _frame.CallStack)] = _state.Clone();
        }
    }

    private void MergeUnhandled(ITypeSymbol? caughtType)
    {
        BasicBlock block = _block!;
        foreach (KeyValuePair<PendingThrow, OwnershipState> pending in _unhandled.ToArray())
        {
            if (!Handles(block, pending.Key, caughtType))
            {
                continue;
            }

            _state = Merge(_state, pending.Value);
            if (caughtType is not null)
            {
                _unhandled.Remove(pending.Key);
            }
        }
    }

    private void HandlePossibleThrow(IOperation operation)
    {
        // In the dispose phase, creations and calls to methods record their possible throw where they start tracking or
        // dispose (CA2000).
        if (IsPointsToPhase
            || (operation.Kind != OperationKind.ObjectCreation
                && (operation is not IInvocationOperation invocation || IsLambdaOrLocalFunction(invocation.TargetMethod))))
        {
            HandlePossibleThrowCore(operation);
        }
    }

    private void HandlePossibleThrowCore(IOperation operation)
    {
        bool hasData = IsPointsToPhase ? _state.Values.Count > 0 : _state.Disposal.Count > 0;
        if ((!hasData && !_frame.IsCalled) || _types.Exception is null)
        {
            return;
        }

        if (!CanThrow(operation))
        {
            return;
        }

        PendingThrow thrown = PendingThrow.AnyFrom(_block!, _types.Exception, _frame.CallStack);
        bool keepExisting = _unhandled.TryGetValue(thrown, out OwnershipState? existing)
            && PendingThrow.ContainingRegion(_block!, ControlFlowRegionKind.Finally) is null;
        _unhandled[thrown] = keepExisting ? Merge(_state, existing!) : _state.Clone();
    }

    private bool CanThrow(IOperation operation)
    {
        IOperation? instance;
        IOperation? invocation = null;
        switch (operation)
        {
            case IMemberReferenceOperation member:
                instance = member.Instance;
                break;
            case IDynamicMemberReferenceOperation member:
                instance = member.Instance;
                break;
            case IArrayElementReferenceOperation element:
                instance = element.ArrayReference;
                break;
            case IInvocationOperation call:
                instance = call.Instance;
                invocation = operation;
                break;
            case IObjectCreationOperation creation when creation.Constructor?.IsImplicitlyDeclared != true:
                instance = null;
                invocation = operation;
                break;
            default:
                return false;
        }

        bool instanceCanThrow = instance is not null && instance.Kind != OperationKind.InstanceReference && CachedValue(instance).NullState != NullState.NotNull;
        bool invocationCanThrow = invocation is not null && !_calls.ContainsKey(operation);
        return instanceCanThrow || invocationCanThrow;
    }

    private void ApplyCalleeUnhandled(OwnershipResult result)
    {
        if (result.Unhandled is null)
        {
            return;
        }

        foreach (KeyValuePair<PendingThrow, OwnershipState> thrown in result.Unhandled)
        {
            PendingThrow adjusted = thrown.Key.At(_block!, _frame.CallStack);

            // CA2000's dispose analysis takes the caller's state at the call for each exception a called body lets out (it
            // clones its current state where it means to clone the called body's), so an object the called body made is
            // never reported along those exceptions at the call.
            OwnershipState data = IsPointsToPhase ? thrown.Value.Clone() : _state.Clone();
            AddMissingEntries(data, _state);
            _unhandled[adjusted] = _unhandled.TryGetValue(adjusted, out OwnershipState? existing) ? Merge(existing, data) : data;
        }
    }
}
