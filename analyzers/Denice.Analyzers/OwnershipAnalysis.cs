// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// DN0109's flow analysis of one body over Roslyn's control flow graph, in CA2000's two phases: first the points-to
/// phase finds the objects each operation may be (with its own pass over exception paths when the body has a try
/// region), then the dispose phase walks the body again, reading those objects, and tracks whether each disposable
/// object is disposed: creations start "not disposed", Dispose and Close calls dispose them, and returning, storing,
/// adding to a collection or handing to an owner carries them out of the method. Calls to methods, lambdas and local
/// functions with a body in this compilation are followed with their arguments, up to the configured depth. Native values
/// (<see cref="NativeThings.IsNativeValue"/>) are tracked the same way: a native creation starts "not disposed", and a call
/// that closes, frees or releases one (<see cref="NativeThings.IsRelease"/>) disposes it.
/// </summary>
internal sealed partial class OwnershipAnalysis : OperationVisitor<object?, PointsTo>, IOwnershipTransfer
{
    private readonly OwnershipRun _run;
    private readonly OwnershipFrame _frame;
    private readonly DisposalTypes _types;
    private readonly HashSet<CaptureId> _lvalueCaptures;
    private readonly Dictionary<IOperation, PointsTo> _values = new();
    private readonly Dictionary<IOperation, OwnershipResult> _calls = new();
    private readonly Dictionary<PointsTo, PointsTo> _taskResults = new();
    private readonly HashSet<IOperation> _returnValues = new();
    private readonly List<IArgumentOperation> _pendingArguments = new();
    private readonly HashSet<IArgumentOperation> _unfollowedArguments = new();
    private readonly Dictionary<IOperation, HashSet<ObjectLocation>> _escapes = new();
    private readonly Dictionary<IOperation, HashSet<ObjectLocation>> _returnEscapes = new();
    private readonly Dictionary<FlowEntity, HashSet<ObjectLocation>> _entityEscapes = new();
    private readonly Dictionary<ISymbol, PointsTo> _symbolLocations = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<CaptureId, FlowEntity> _captureCopies = new();
    private readonly Dictionary<IParameterSymbol, PointsTo> _parametersOnEntry = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<PendingThrow, OwnershipState> _unhandled = new();
    private readonly Dictionary<int, bool> _reachable = new();
    private readonly OwnershipResult? _pointsTo;
    private readonly FlowEntity _this;
    private readonly PointsTo _thisValue;
    private OwnershipState _state = new();
    private BasicBlock? _block;
    private bool _blockReachable = true;
    private bool _exceptionPass;
    private bool _insideAnonymousObject;
    private bool _parametersBound;
    private ControlFlowConditionKind _condition;

    private OwnershipAnalysis(OwnershipRun run, OwnershipFrame frame, OwnershipResult? pointsTo)
    {
        _run = run;
        _frame = frame;
        _pointsTo = pointsTo;
        _types = run.Types;
        _lvalueCaptures = new HashSet<CaptureId>(frame.Graph.Blocks
            .SelectMany(block => block.Operations.Concat(block.BranchValue is null ? Enumerable.Empty<IOperation>() : new[] { block.BranchValue }))
            .SelectMany(operation => operation.DescendantsAndSelf())
            .OfType<IFlowCaptureReferenceOperation>()
            .Where(IsLValueReference)
            .Select(reference => reference.Id));
        _thisValue = frame.Instance?.Value ?? ThisValueOf(frame);
        _this = frame.Instance?.Entity is { IsThis: true } callerThis ? callerThis : FlowEntity.ForThis(frame.Owner.ContainingType, _thisValue);
    }

    private bool IsPointsToPhase => _pointsTo is null;

    /// <summary>Analyzes a body: the points-to phase, then the dispose phase.</summary>
    /// <param name="run">The shared run.</param>
    /// <param name="frame">The body.</param>
    /// <returns>What the dispose phase found.</returns>
    public static OwnershipResult Analyze(OwnershipRun run, OwnershipFrame frame) => Analyze(run, frame, FindPointsTo(run, frame));

    /// <summary>Runs the dispose phase of a body, reading what its points-to phase found.</summary>
    /// <param name="run">The shared run.</param>
    /// <param name="frame">The body.</param>
    /// <param name="pointsTo">What the points-to phase found.</param>
    /// <returns>What the dispose phase found.</returns>
    public static OwnershipResult Analyze(OwnershipRun run, OwnershipFrame frame, OwnershipResult pointsTo) =>
        new OwnershipAnalysis(run, frame, pointsTo).Run();

    /// <summary>Runs the points-to phase of a body.</summary>
    /// <param name="run">The shared run.</param>
    /// <param name="frame">The body.</param>
    /// <returns>What the points-to phase found.</returns>
    public static OwnershipResult FindPointsTo(OwnershipRun run, OwnershipFrame frame) => new OwnershipAnalysis(run, frame, null).Run();

    /// <inheritdoc />
    public OwnershipState Initial() => _frame.InitialState?.Clone() ?? new OwnershipState();

    /// <inheritdoc />
    public OwnershipState Flow(BasicBlock block, OwnershipState input, bool reachable)
    {
        _block = block;
        _state = input;
        if (_pointsTo is null)
        {
            _reachable[block.Ordinal] = reachable;
            _blockReachable = reachable;
        }
        else
        {
            _blockReachable = !_pointsTo.Reachable.TryGetValue(block.Ordinal, out bool found) || found;
        }

        StartBlock(block);
        foreach (IOperation statement in block.Operations)
        {
            Visit(statement, null);
        }

        EndBlock(block);
        return _state;
    }

    /// <inheritdoc />
    public BranchOutcome FlowBranch(BasicBlock source, FlowBranch branch, OwnershipState input)
    {
        _block = source;
        _state = input;
        bool feasible = true;
        if (branch.Value is { } value)
        {
            _condition = branch.Condition;
            Visit(value, null);
            feasible = branch.Condition == ControlFlowConditionKind.None || !IsNeverTaken(value, branch.Condition);
            _condition = ControlFlowConditionKind.None;
        }

        switch (branch.Kind)
        {
            case ControlFlowBranchSemantics.Return:
                ProcessReturnValue(branch.Value);
                break;
            case ControlFlowBranchSemantics.Throw:
            case ControlFlowBranchSemantics.Rethrow:
                RecordThrow(source, branch.Value?.Type ?? EnclosingExceptionType(source));
                break;
        }

        return new BranchOutcome(_state, feasible);
    }

    /// <inheritdoc />
    public void LeaveScopes(OwnershipState state, IEnumerable<ILocalSymbol> locals, IEnumerable<CaptureId> captures)
    {
        foreach (ILocalSymbol local in locals)
        {
            FlowEntity entity = VariableEntity(local, local.Type);
            RemoveWithChildren(state, entity);
        }

        foreach (CaptureId capture in captures)
        {
            foreach (FlowEntity entity in state.Values.Keys.Where(key => key.CaptureKey is not null && IsCapture(key, capture)).ToArray())
            {
                RemoveWithChildren(state, entity);
            }
        }
    }

    /// <inheritdoc />
    public OwnershipState Merge(OwnershipState first, OwnershipState second) => OwnershipState.Merge(first, second, DefaultValueOf);

    /// <summary>
    /// Visits an operation: computes the objects it may be, keeps them for later operations, post-processes the
    /// arguments of a call it is the parent of, and applies the escapes it caused.
    /// </summary>
    /// <param name="operation">The operation.</param>
    /// <param name="argument">Unused.</param>
    /// <returns>The objects the operation may be.</returns>
    public override PointsTo Visit(IOperation? operation, object? argument)
    {
        if (operation is null)
        {
            return PointsTo.Unknown;
        }

        PointsTo value = operation.Kind == OperationKind.None ? DefaultVisit(operation, argument) : operation.Accept(this, argument)!;
        if (_pointsTo is not null && _pointsTo.Values.TryGetValue(operation, out PointsTo? found))
        {
            value = found;
        }

        _values[operation] = value;
        if (_exceptionPass)
        {
            HandlePossibleThrow(operation);
        }

        foreach (IArgumentOperation pending in _pendingArguments.Where(pending => pending.Parent == operation).ToArray())
        {
            _pendingArguments.Remove(pending);
            PostProcessArgument(pending, _unfollowedArguments.Remove(pending));
        }

        ApplyRecordedEscapes(operation);
        return value;
    }

    /// <inheritdoc />
    public override PointsTo DefaultVisit(IOperation operation, object? argument)
    {
        foreach (IOperation child in operation.ChildOperations)
        {
            Visit(child, argument);
        }

        return ValueOfLiteral(operation);
    }

    private static bool IsLValueReference(IFlowCaptureReferenceOperation reference) =>
        reference.Parent is IAssignmentOperation assignment && assignment.Target == reference;

    private static PointsTo ThisValueOf(OwnershipFrame frame) =>
        !frame.Owner.IsStatic && !TypeFacts.HasValueCopySemantics(frame.Owner.ContainingType)
            ? PointsTo.To(ObjectLocation.OfSymbol(frame.Owner.ContainingType, frame.Owner.ContainingType, frame.CallStack), mayBeNull: false)
            : PointsTo.NoLocation;

    private static ITypeSymbol? EnclosingExceptionType(BasicBlock block)
    {
        for (ControlFlowRegion? region = block.EnclosingRegion; region is not null; region = region.EnclosingRegion)
        {
            if (region.ExceptionType is not null)
            {
                return region.ExceptionType;
            }
        }

        return null;
    }

    // A raw native value that is zero (0, IntPtr.Zero, a null pointer) is the null reference: it names no native thing.
    private static PointsTo ValueOfLiteral(IOperation operation)
    {
        if (operation.ConstantValue.HasValue)
        {
            return operation.Type is null || operation.ConstantValue.Value is null || IsNativeZero(operation) ? PointsTo.NullLocation : PointsTo.NoLocation;
        }

        return TypeFacts.IsNonNullableValueType(operation.Type) && !NativeThings.IsRawValue(operation.Type) ? PointsTo.NoLocation : PointsTo.Unknown;
    }

    private static bool IsNativeZero(IOperation operation) =>
        NativeThings.IsRawValue(operation.Type) && operation.ConstantValue.Value is IConvertible number
        && number.ToDecimal(System.Globalization.CultureInfo.InvariantCulture) == 0;

    private bool IsCapture(FlowEntity entity, CaptureId capture) =>
        entity.Equals(FlowEntity.ForCapture(_frame.Graph, capture, entity.Type));

    private OwnershipResult Run()
    {
        var driver = new OwnershipFlowDriver(_frame.Graph, this);
        driver.Run();
        OwnershipState exit = driver.Exit ?? Initial();
        OwnershipState? exceptionExit = null;
        if ((_run.Options.ExceptionPaths || driver.HasTry) && _types.Exception is not null)
        {
            _exceptionPass = true;
            driver.RunAgain();
            _exceptionPass = false;
            exceptionExit = driver.Exit ?? Initial();
        }

        return new OwnershipResult(_frame.Graph, exit, ReturnedValue(), _values, _taskResults)
        {
            ExceptionExit = exceptionExit,
            ParametersOnEntry = _parametersOnEntry,
            Unhandled = new Dictionary<PendingThrow, OwnershipState>(_unhandled),
            UnhandledExit = MergedUnhandled(),
            Calls = _calls,
            Escapes = _escapes,
            ReturnEscapes = _returnEscapes,
            EntityEscapes = _entityEscapes,
            Predicates = _predicates,
            Reachable = _reachable,
        };
    }

    private OwnershipState? MergedUnhandled()
    {
        OwnershipState? merged = null;
        foreach (OwnershipState state in _unhandled.Values)
        {
            merged = merged is null ? state : Merge(merged, state);
        }

        return merged;
    }

    private void StartBlock(BasicBlock block)
    {
        if (block.Kind == BasicBlockKind.Entry && !_parametersBound)
        {
            _parametersBound = true;
            BindParameters();
        }

        if (block.Kind == BasicBlockKind.Exit)
        {
            EscapeParametersOnExit();
        }
        else if (_unhandled.Count > 0 && IsFirstBlockOf(block, ControlFlowRegionKind.Finally))
        {
            MergeUnhandled(caughtType: null);
        }

        if (!_state.Values.ContainsKey(_this) && TracksEntity(_this))
        {
            _state.Values[_this] = _thisValue;
        }
    }

    private void EndBlock(BasicBlock block)
    {
        if (_unhandled.Count == 0 || block.EnclosingRegion is null || block.EnclosingRegion.LastBlockOrdinal != block.Ordinal
            || !IsLastBlockOf(block, ControlFlowRegionKind.Finally, out ControlFlowRegion? finallyRegion))
        {
            return;
        }

        foreach (KeyValuePair<PendingThrow, OwnershipState> pending in _unhandled
            .Where(pending => pending.Key.ContainingFinally is null || !ContainsRegion(finallyRegion!, pending.Key.ContainingFinally))
            .ToArray())
        {
            UpdateExistingEntries(pending.Value, _state);
        }
    }

    private void EscapeParametersOnExit()
    {
        if (_frame.IsCalled)
        {
            return;
        }

        if (_pointsTo is null)
        {
            foreach (IParameterSymbol parameter in _frame.Owner.Parameters.Where(parameter => parameter.RefKind != RefKind.None))
            {
                FlowEntity entity = VariableEntity(parameter, parameter.Type);
                _entityEscapes[entity] = EscapedLocationsOf(ValueOf(entity), entity);
            }

            return;
        }

        foreach (ObjectLocation location in _pointsTo.EntityEscapes.Values.SelectMany(locations => locations).Where(location => _types.IsOwnable(location.Type)))
        {
            SetDisposeState(location, DisposeState.Unknown);
        }
    }

    private PointsTo? ReturnedValue()
    {
        if (_frame.Owner.ReturnsVoid)
        {
            return null;
        }

        if (_returnValues.Count == 0)
        {
            return DefaultOfType(_frame.Owner.ReturnType);
        }

        PointsTo merged = PointsTo.Undefined;
        foreach (IOperation returned in _returnValues)
        {
            merged = PointsTo.Merge(merged, ReturnValueOf(returned, out _));
        }

        return merged;
    }

    private PointsTo ReturnValueOf(IOperation returned, out PointsTo? implicitTask)
    {
        implicitTask = null;
        PointsTo value = CachedValue(returned);
        if (_frame.Owner.IsAsync && _types.GenericTask is not null
            && SymbolEqualityComparer.Default.Equals(_frame.Owner.ReturnType.OriginalDefinition, _types.GenericTask)
            && !SymbolEqualityComparer.Default.Equals(_frame.Owner.ReturnType, returned.Type))
        {
            implicitTask = PointsTo.To(ObjectLocation.Created(returned, _frame.Owner.ReturnType, _frame.CallStack), mayBeNull: false);
            return implicitTask;
        }

        return value;
    }

    private void ProcessReturnValue(IOperation? returned)
    {
        if (returned is null)
        {
            return;
        }

        _returnValues.Add(returned);
        ReturnValueOf(returned, out PointsTo? implicitTask);
        if (implicitTask is not null)
        {
            SetTaskResult(implicitTask, CachedValue(returned));
        }

        if (!_frame.IsCalled)
        {
            EscapeThrough(returned, returned, _returnEscapes);
        }
    }

    private PointsTo CachedValue(IOperation operation) =>
        _values.TryGetValue(operation, out PointsTo? value) ? value : PointsTo.Unknown;

    private void SetTaskResult(PointsTo task, PointsTo result)
    {
        if (task.Kind != PointsToKind.Unknown)
        {
            _taskResults[task] = result;
        }
    }
}
