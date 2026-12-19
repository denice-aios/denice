// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// DN0110's view of one type: which of its disposable fields it owns, and, for a disposable type, which of them its
/// Dispose methods dispose. A disposable type is read as CA2213 reads it, a type that is not disposable as CA1001 reads
/// it; an <c>[Owned]</c> parameter's object assigned to a field (directly or through a local) makes the type own the
/// field as an object the type created does. For a disposable type it also reads which native fields (<c>nint</c>, a
/// pointer, a Denice <c>Handle</c> record) its Dispose methods release; which native fields the type owns is the
/// compilation-wide facts' reading (<see cref="OwnershipFacts"/>).
/// </summary>
internal sealed class TypeFieldOwnership
{
    private readonly DisposalTypes _types;
    private readonly ImmutableHashSet<IFieldSymbol> _fields;
    private readonly ConcurrentDictionary<IFieldSymbol, FieldSource> _owned = new(SymbolEqualityComparer.Default);
    private readonly ConcurrentDictionary<IFieldSymbol, bool> _disposed = new(SymbolEqualityComparer.Default);
    private int _hasErrors;

    private TypeFieldOwnership(INamedTypeSymbol type, DisposalTypes types, ImmutableHashSet<IFieldSymbol> fields)
    {
        _types = types;
        _fields = fields;
        IsDisposable = types.IsDisposable(type);
    }

    /// <summary>Gets a value indicating whether the type is disposable (CA2213's view) or not (CA1001's view).</summary>
    public bool IsDisposable { get; }

    /// <summary>Gets a value indicating whether the type holds an invalid operation: CA2213 then reports nothing.</summary>
    public bool HasErrors => Volatile.Read(ref _hasErrors) != 0;

    /// <summary>Starts the view of a type and registers what it reads, when the type has disposable fields to own.</summary>
    /// <param name="context">The symbol start context.</param>
    /// <param name="types">The compilation's types.</param>
    /// <param name="report">What to do at the type's end with the finished view.</param>
    public static void Start(SymbolStartAnalysisContext context, DisposalTypes types, System.Action<SymbolAnalysisContext, TypeFieldOwnership> report)
    {
        if (Begin(context, types) is { } ownership)
        {
            context.RegisterSymbolEndAction(endContext => report(endContext, ownership));
        }
    }

    /// <summary>
    /// Starts the view of a type and registers what it reads, when the type has disposable fields to own, and returns it;
    /// the view is complete once the type's analysis ends (the Resource and borrow rules read it at the compilation's end).
    /// </summary>
    /// <param name="context">The symbol start context.</param>
    /// <param name="types">The compilation's types.</param>
    /// <returns>The view, or null when the type has no disposable fields to own and, for a disposable type, no native
    /// fields to release.</returns>
    public static TypeFieldOwnership? Begin(SymbolStartAnalysisContext context, DisposalTypes types)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        bool disposable = types.IsDisposable(type);
        ImmutableHashSet<IFieldSymbol> fields = disposable ? DisposableFieldsOf(type, types) : CandidateFieldsOf(type, types);
        ImmutableHashSet<IFieldSymbol> nativeFields = disposable ? NativeFieldsOf(type, types) : ImmutableHashSet<IFieldSymbol>.Empty;
        if (fields.IsEmpty && nativeFields.IsEmpty)
        {
            return null;
        }

        var ownership = new TypeFieldOwnership(type, types, fields);
        context.RegisterOperationAction(_ => Interlocked.Exchange(ref ownership._hasErrors, 1), OperationKind.Invalid);
        context.RegisterOperationAction(operationContext => ownership.OnFieldInitializer((IFieldInitializerOperation)operationContext.Operation), OperationKind.FieldInitializer);
        context.RegisterOperationBlockAction(ownership.OnBody);
        return ownership;
    }

    /// <summary>Returns the owned fields the type never disposes, with why each is owned (CA2213's view).</summary>
    /// <returns>The fields.</returns>
    public IEnumerable<KeyValuePair<IFieldSymbol, FieldSource>> OwnedButNotDisposed() =>
        _owned
            .Where(owned => !_disposed.ContainsKey(owned.Key) && HasDisposeMethod(owned.Key.ContainingType))
            .OrderBy(owned => owned.Key.Name, System.StringComparer.Ordinal);

    /// <summary>
    /// Returns whether the type's Dispose methods dispose a field, or release a native field: at their end the object
    /// (or native value) the field held on entry is disposed, maybe disposed, handed on, or unknown. Complete once the
    /// type's analysis has ended.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <returns><see langword="true"/> when they do.</returns>
    public bool IsDisposed(IFieldSymbol field) => _disposed.ContainsKey(field);

    /// <summary>Returns the owned fields of a type that is not disposable, with why each is owned (CA1001's view).</summary>
    /// <returns>The fields.</returns>
    public IEnumerable<KeyValuePair<IFieldSymbol, FieldSource>> Owned() =>
        _owned.OrderBy(owned => owned.Key.Name, System.StringComparer.Ordinal);

    private static ImmutableHashSet<IFieldSymbol> DisposableFieldsOf(INamedTypeSymbol type, DisposalTypes types) =>
        type.GetMembers()
            .OfType<IFieldSymbol>()
            .Where(field => types.IsDisposable(field.Type) && !types.NeedsNoDispose(field.Type))
            .ToImmutableHashSet<IFieldSymbol>(SymbolEqualityComparer.Default);

    // The instance fields holding a native value (nint, a pointer, a Denice Handle record), which a disposable type's
    // Dispose methods release.
    private static ImmutableHashSet<IFieldSymbol> NativeFieldsOf(INamedTypeSymbol type, DisposalTypes types) =>
        type.GetMembers()
            .OfType<IFieldSymbol>()
            .Where(field => !field.IsStatic && !field.IsConst && types.IsReleasedNative(field.Type))
            .ToImmutableHashSet<IFieldSymbol>(SymbolEqualityComparer.Default);

    private static ImmutableHashSet<IFieldSymbol> CandidateFieldsOf(INamedTypeSymbol type, DisposalTypes types) =>
        type.GetMembers()
            .OfType<IFieldSymbol>()
            .Where(field => !field.IsStatic && types.IsDisposable(field.Type))
            .ToImmutableHashSet<IFieldSymbol>(SymbolEqualityComparer.Default);

    private static IOperation WalkDownConversion(IOperation operation)
    {
        while (operation is IConversionOperation conversion)
        {
            operation = conversion.Operand;
        }

        return operation;
    }

    private static IEnumerable<IOperation> OperationsOf(ControlFlowGraph graph) =>
        graph.Blocks
            .SelectMany(block => block.BranchValue is null ? block.Operations : block.Operations.Append(block.BranchValue))
            .SelectMany(root => root.DescendantsAndSelf());

    private static IEnumerable<INamedTypeSymbol> BaseTypesOf(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? current = type.BaseType; current is not null; current = current.BaseType)
        {
            yield return current;
        }
    }

    private void Own(IFieldSymbol field, FieldSource source) => _owned.AddOrUpdate(field, source, (_, current) => current.Merge(source));

    private void OnFieldInitializer(IFieldInitializerOperation initializer)
    {
        // CA2213 owns every initialized disposable instance field; CA1001 only one initialized with a creation.
        bool created = WalkDownConversion(initializer.Value).Kind == OperationKind.ObjectCreation;
        foreach (IFieldSymbol field in initializer.InitializedFields.Where(field => !field.IsStatic && _fields.Contains(field) && (IsDisposable || created)))
        {
            Own(field, FieldSource.Created);
        }
    }

    private void OnBody(OperationBlockAnalysisContext context)
    {
        if (context.OwningSymbol is not IMethodSymbol method)
        {
            return;
        }

        if (!IsDisposable)
        {
            OwnCreatedFields(context.OperationBlocks);
        }

        bool hasOwnedParameter = method.Parameters.Any(parameter => _types.MarkOf(parameter) == OwnershipMark.Owned);
        bool readsAssignments = IsDisposable ? _types.HasDisposableCreation(context.OperationBlocks, method) || hasOwnedParameter : hasOwnedParameter;
        bool readsDispose = IsDisposable && _types.DisposeMethodKindOf(method) != DisposeMethodKind.None;
        if ((!readsAssignments && !readsDispose)
            || OwnershipRun.BodyGraphOf(context.OperationBlocks, context.GetControlFlowGraph) is not { } graph
            || !OwnershipRun.SupportsFlowAnalysis(graph))
        {
            return;
        }

        SyntaxTree tree = context.OperationBlocks[0].Syntax.SyntaxTree;
        if (readsAssignments)
        {
            OwnAssignedFields(context, method, graph, OwnershipOptions.For(context.Options, tree, DisposeOwnedFieldsAnalyzer.DiagnosticId, followCallsByDefault: false));
        }

        if (readsDispose)
        {
            MarkDisposedFields(context, method, graph, OwnershipOptions.For(context.Options, tree, DisposeOwnedFieldsAnalyzer.DiagnosticId).OnNonExceptionPaths());
        }
    }

    /// <summary>CA1001: a field assigned a creation is owned.</summary>
    private void OwnCreatedFields(ImmutableArray<IOperation> blocks)
    {
        foreach (IAssignmentOperation assignment in blocks.SelectMany(block => block.DescendantsAndSelf()).OfType<ISimpleAssignmentOperation>())
        {
            if (assignment.Target is IFieldReferenceOperation target && _fields.Contains(target.Field)
                && WalkDownConversion(assignment.Value).Kind == OperationKind.ObjectCreation)
            {
                Own(target.Field, FieldSource.Created);
            }
        }
    }

    /// <summary>
    /// CA2213: an instance field of this object assigned an object the method created (or, in a constructor with a
    /// transfer-type parameter, a parameter's object) is owned; and, with a mark, an <c>[Owned]</c> parameter's object.
    /// For a type that is not disposable only the marked case is read here: CA1001's own case is read without flow.
    /// </summary>
    private void OwnAssignedFields(OperationBlockAnalysisContext context, IMethodSymbol method, ControlFlowGraph graph, OwnershipOptions options)
    {
        var run = new OwnershipRun(_types, options, context.Compilation, context.CancellationToken);
        OwnershipResult pointsTo = OwnershipAnalysis.FindPointsTo(run, new OwnershipFrame(graph, method));
        foreach (ISimpleAssignmentOperation assignment in OperationsOf(graph).OfType<ISimpleAssignmentOperation>())
        {
            if (assignment.Target is not IFieldReferenceOperation { Field.IsStatic: false, Instance.Kind: OperationKind.InstanceReference } target
                || !IsOwnable(target.Field)
                || !pointsTo.Values.TryGetValue(assignment.Value, out PointsTo? value))
            {
                continue;
            }

            foreach (FieldSource source in value.Locations.Select(location => SourceOf(location, method)).OfType<FieldSource>().Take(1))
            {
                Own(target.Field, source);
            }
        }
    }

    private bool IsOwnable(IFieldSymbol field) =>
        IsDisposable
            ? field.ContainingType is { } owner && DisposableFieldsOf(owner, _types).Contains(field)
            : _fields.Contains(field);

    /// <summary>
    /// Returns why an object assigned to a field makes the type own it: CA2213's IsDisposableCreationOrDisposeOwnershipTransfer,
    /// where a mark on the parameter the object came from decides first.
    /// </summary>
    private FieldSource? SourceOf(ObjectLocation location, IMethodSymbol method)
    {
        if (location.Creation is { } creation)
        {
            return IsDisposable && _types.IsDisposableCreation(creation) ? FieldSource.Created : null;
        }

        if (location.Symbol is not IParameterSymbol parameter)
        {
            return null;
        }

        return _types.MarkOf(parameter) switch
        {
            OwnershipMark.Owned => FieldSource.From(parameter),
            OwnershipMark.Borrowed => null,
            _ => IsDisposable && method.MethodKind == MethodKind.Constructor && method.Parameters.Any(candidate => _types.IsTransferType(candidate.Type))
                ? FieldSource.Created
                : null,
        };
    }

    /// <summary>
    /// CA2213: a Dispose method disposes a field when, at its end, the object the field held on entry is disposed, maybe
    /// disposed, handed on, or unknown.
    /// </summary>
    private void MarkDisposedFields(OperationBlockAnalysisContext context, IMethodSymbol method, ControlFlowGraph graph, OwnershipOptions options)
    {
        ImmutableHashSet<IFieldSymbol> tracked = DisposableFieldsOf(method.ContainingType, _types).Union(NativeFieldsOf(method.ContainingType, _types));
        if (tracked.IsEmpty)
        {
            return;
        }

        var run = new OwnershipRun(_types, options, context.Compilation, context.CancellationToken, tracked);
        OwnershipResult result = OwnershipAnalysis.Analyze(run, new OwnershipFrame(graph, method));
        foreach (KeyValuePair<IFieldSymbol, ObjectLocation> field in run.FieldLocations)
        {
            if (result.Exit.Disposal.TryGetValue(field.Value, out DisposeState? state)
                && state.Kind is DisposeKind.MaybeDisposed or DisposeKind.Unknown or DisposeKind.Escaped or DisposeKind.Disposed)
            {
                _disposed[field.Key] = true;
            }
        }
    }

    private bool IsDisposeMethod(ISymbol member) => member is IMethodSymbol method && _types.DisposeMethodKindOf(method) != DisposeMethodKind.None;

    private bool HasDisposeMethod(INamedTypeSymbol type) =>
        type.GetMembers().Any(IsDisposeMethod)
        || BaseTypesOf(type).Any(baseType => baseType.GetMembers().Any(member => member.IsVirtual && IsDisposeMethod(member)));
}
