// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// Turns the state at a method's exit into DN0109 diagnostics, as CA2000 does: an object the method's own code made that
/// is not disposed, or disposed only inside catch regions it was not made in, is "not disposed"; one disposed or carried
/// out on some paths only is "may be disposed" (when that is reported). A native value is reported the same way, worded
/// as not released. The diagnostic goes on the operation in the method
/// that made the object, or that a call made it through.
/// </summary>
internal sealed class OwnershipReport
{
    private static readonly char[] LineBreaks = { '\r', '\n' };
    private readonly OwnershipResult _result;
    private readonly OwnershipOptions _options;
    private readonly DisposalTypes _types;
    private readonly List<Diagnostic> _notDisposed;
    private readonly List<Diagnostic> _mayBeDisposed;
    private HashSet<IOperation>? _catchOperations;

    /// <summary>Initializes a new instance of the <see cref="OwnershipReport"/> class.</summary>
    /// <param name="result">The analysis of the method.</param>
    /// <param name="options">The options.</param>
    /// <param name="types">The compilation's types, to tell a native value from a disposable object.</param>
    /// <param name="notDisposed">Where "not disposed" diagnostics go.</param>
    /// <param name="mayBeDisposed">Where "may be disposed" diagnostics go.</param>
    public OwnershipReport(OwnershipResult result, OwnershipOptions options, DisposalTypes types, List<Diagnostic> notDisposed, List<Diagnostic> mayBeDisposed)
    {
        _result = result;
        _options = options;
        _types = types;
        _notDisposed = notDisposed;
        _mayBeDisposed = mayBeDisposed;
    }

    /// <summary>Adds the diagnostics for the objects a state leaves undisposed, and the native values it leaves unreleased.</summary>
    /// <param name="state">The state at an exit.</param>
    /// <param name="notDisposedRule">The rule for an object not disposed.</param>
    /// <param name="mayBeDisposedRule">The rule for an object disposed on some paths only.</param>
    /// <param name="notReleasedRule">The rule for a native value not released.</param>
    /// <param name="mayBeReleasedRule">The rule for a native value released on some paths only.</param>
    public void Add(
        OwnershipState state,
        DiagnosticDescriptor notDisposedRule,
        DiagnosticDescriptor mayBeDisposedRule,
        DiagnosticDescriptor notReleasedRule,
        DiagnosticDescriptor mayBeReleasedRule)
    {
        foreach (KeyValuePair<ObjectLocation, DisposeState> entry in state.Disposal)
        {
            ObjectLocation location = entry.Key;
            DisposeState dispose = entry.Value;
            if (dispose.Kind == DisposeKind.NotDisposable || location.Creation is null)
            {
                continue;
            }

            bool notDisposed = dispose.Kind == DisposeKind.NotDisposed
                || (!dispose.Operations.IsEmpty && dispose.Operations.All(IsInsideCatch) && !IsInsideCatch(location.OutermostCreation()));
            bool mayBeDisposed = !notDisposed && dispose.Kind is DisposeKind.MaybeDisposed or DisposeKind.NotDisposedOrEscaped;
            if ((notDisposed || (mayBeDisposed && _options.MayBeDisposed)) && NodeToReport(location) is { } syntax)
            {
                bool native = _types.IsReleasedNative(location.Type);
                DiagnosticDescriptor rule = (notDisposed, native) switch
                {
                    (true, false) => notDisposedRule,
                    (false, false) => mayBeDisposedRule,
                    (true, true) => notReleasedRule,
                    (false, true) => mayBeReleasedRule,
                };
                Diagnostic diagnostic = Diagnostic.Create(rule, syntax.GetLocation(), FirstLine(syntax.ToString()));
                (notDisposed ? _notDisposed : _mayBeDisposed).Add(diagnostic);
            }
        }
    }

    /// <summary>Adds a diagnostic for each <c>[Owned]</c> parameter the method neither disposes (or releases) nor passes on.</summary>
    /// <param name="method">The analyzed method.</param>
    /// <param name="rule">The rule.</param>
    public void AddOwnedParameters(IMethodSymbol method, DiagnosticDescriptor rule)
    {
        if (_result.ParametersOnEntry is null)
        {
            return;
        }

        foreach (IParameterSymbol parameter in method.Parameters.Where(parameter => _types.MarkOf(parameter) == OwnershipMark.Owned && _types.IsOwnable(parameter.Type)))
        {
            if (!_result.ParametersOnEntry.TryGetValue(parameter, out PointsTo? onEntry))
            {
                continue;
            }

            bool undisposed = onEntry.Locations.Any(location =>
                _result.Exit.Disposal.TryGetValue(location, out DisposeState? state)
                && (state.Kind == DisposeKind.NotDisposed || (_options.MayBeDisposed && state.Kind is DisposeKind.MaybeDisposed or DisposeKind.NotDisposedOrEscaped)));
            if (undisposed && parameter.Locations.FirstOrDefault(location => location.IsInSource) is { } where)
            {
                _notDisposed.Add(Diagnostic.Create(rule, where, parameter.Name));
            }
        }
    }

    /// <summary>Adds a diagnostic where the method disposes a <c>[Borrowed]</c> parameter or hands it to an <c>[Owned]</c> one.</summary>
    /// <param name="disposals">The operations, with the parameter each one disposes or hands over.</param>
    /// <param name="rule">The rule.</param>
    /// <remarks>
    /// A call that hands the parameter to an <c>[Owned]</c> parameter is reported at that argument only, not again at the
    /// call for what the followed callee then does with what it owns.
    /// </remarks>
    public void AddBorrowedDisposals(IReadOnlyDictionary<IOperation, IParameterSymbol> disposals, DiagnosticDescriptor rule) =>
        _notDisposed.AddRange(disposals
            .Where(disposal => !disposals.Keys.Any(other => other is IArgumentOperation && other.Parent == disposal.Key))
            .Select(disposal => Diagnostic.Create(rule, disposal.Key.Syntax.GetLocation(), disposal.Value.Name)));

    private static string FirstLine(string text)
    {
        int end = text.IndexOfAny(LineBreaks);
        return end > 0 ? text.Substring(0, end) : text;
    }

    private static bool IsLambdaOrLocalFunctionCall(IOperation operation) =>
        operation is IInvocationOperation { TargetMethod.MethodKind: MethodKind.LambdaMethod or MethodKind.LocalFunction or MethodKind.DelegateInvoke };

    private static IEnumerable<IOperation> OperationsOf(BasicBlock block)
    {
        IEnumerable<IOperation> roots = block.BranchValue is null ? block.Operations : block.Operations.Append(block.BranchValue);
        return roots.SelectMany(root => root.DescendantsAndSelf());
    }

    private static bool IsInCatchRegion(BasicBlock block)
    {
        for (ControlFlowRegion? region = block.EnclosingRegion; region is not null; region = region.EnclosingRegion)
        {
            if (region.Kind == ControlFlowRegionKind.Catch)
            {
                return true;
            }
        }

        return false;
    }

    private bool IsInsideCatch(IOperation? operation)
    {
        if (operation is null)
        {
            return false;
        }

        _catchOperations ??= new HashSet<IOperation>(_result.Graph.Blocks.Where(IsInCatchRegion).SelectMany(OperationsOf));
        return _catchOperations.Contains(operation);
    }

    private SyntaxNode? NodeToReport(ObjectLocation location)
    {
        foreach (IOperation creation in location.CallStack)
        {
            if (NodeFor(creation, location) is { } node)
            {
                return node;
            }

            if (!IsLambdaOrLocalFunctionCall(creation))
            {
                return null;
            }
        }

        return location.Creation!.Syntax;
    }

    private SyntaxNode? NodeFor(IOperation creation, ObjectLocation location)
    {
        IEnumerable<IOperation> arguments = creation switch
        {
            IInvocationOperation invocation => invocation.Arguments,
            IObjectCreationOperation objectCreation => objectCreation.Arguments,
            _ => Enumerable.Empty<IOperation>(),
        };
        return arguments.Append(creation).Where(operation => Holds(ValueOf(operation), location, new HashSet<PointsTo>())).Select(operation => operation.Syntax).FirstOrDefault();
    }

    private PointsTo ValueOf(IOperation operation) => _result.Values.TryGetValue(operation, out PointsTo? value) ? value : PointsTo.Unknown;

    private bool Holds(PointsTo value, ObjectLocation location, HashSet<PointsTo> seen) =>
        value.Locations.Contains(location)
        || (seen.Add(value) && _result.TaskResults.TryGetValue(value, out PointsTo? wrapped) && Holds(wrapped, location, seen));
}
