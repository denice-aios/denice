// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// DN0109 (dispose objects before losing scope): Denice's own rule in place of CA2000, with CA2000's analysis rewritten
/// on Roslyn's control flow graph so ownership can be marked where the default is wrong. With no marks it reports what
/// CA2000 reports: a disposable object a method creates, and does not dispose, return, store or hand to an owner on every
/// path. <c>[Owned]</c> and <c>[Borrowed]</c> (<c>Denice.Abstractions.Ownership</c>) on a parameter override the default
/// at that parameter only. The behaviours carried over from CA2000 are listed in DisposeOwnedObjectsAnalyzer.md.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DisposeOwnedObjectsAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0109";

    private const string Category = "Denice.Reliability";
    private const string Title = "Dispose objects before losing scope";
    private const string Description = "A disposable object a method creates is disposed, returned, stored or handed to an owner on every path before the method ends. DN0109 replaces CA2000 and makes CA2000's decisions; [Owned] and [Borrowed] on a parameter override the default ownership at that parameter.";

    private static readonly DiagnosticDescriptor NotDisposedRule = new(
        DiagnosticId,
        Title,
        "Call System.IDisposable.Dispose on object created by '{0}' before all references to it are out of scope",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: Description);

    private static readonly DiagnosticDescriptor MayBeDisposedRule = new(
        DiagnosticId,
        Title,
        "Use recommended dispose pattern to ensure that object created by '{0}' is disposed on all paths. If possible, wrap the creation within a 'using' statement or a 'using' declaration. Otherwise, use a try-finally pattern, with a dedicated local variable declared before the try region and an unconditional Dispose invocation on non-null value in the 'finally' region, say 'x?.Dispose()'. If the object is explicitly disposed within the try region or the dispose ownership is transfered to another object or method, assign 'null' to the local variable just after such an operation to prevent double dispose in 'finally'.",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: Description);

    private static readonly DiagnosticDescriptor NotDisposedOnExceptionPathsRule = new(
        DiagnosticId,
        Title,
        "Object created by '{0}' is not disposed along all exception paths. Call System.IDisposable.Dispose on the object before all references to it are out of scope.",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: Description);

    private static readonly DiagnosticDescriptor MayBeDisposedOnExceptionPathsRule = new(
        DiagnosticId,
        Title,
        "Use recommended dispose pattern to ensure that object created by '{0}' is disposed on all exception paths. If possible, wrap the creation within a 'using' statement or a 'using' declaration. Otherwise, use a try-finally pattern, with a dedicated local variable declared before the try region and an unconditional Dispose invocation on non-null value in the 'finally' region, say 'x?.Dispose()'. If the object is explicitly disposed within the try region or the dispose ownership is transfered to another object or method, assign 'null' to the local variable just after such an operation to prevent double dispose in 'finally'.",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: Description);

    private static readonly DiagnosticDescriptor OwnedParameterNotDisposedRule = new(
        DiagnosticId,
        Title,
        "Parameter '{0}' is marked [Owned], so this method owns what it is given: dispose it, or pass it on, before all references to it are out of scope",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: Description);

    private static readonly DiagnosticDescriptor BorrowedParameterDisposedRule = new(
        DiagnosticId,
        Title,
        "Parameter '{0}' is marked [Borrowed], so this method does not own what it is given: do not dispose it or hand it to an [Owned] parameter",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: Description);

    private static readonly ImmutableArray<DiagnosticDescriptor> SupportedRules = ImmutableArray.Create(
        NotDisposedRule,
        MayBeDisposedRule,
        NotDisposedOnExceptionPathsRule,
        MayBeDisposedOnExceptionPathsRule,
        OwnedParameterNotDisposedRule,
        BorrowedParameterDisposedRule);

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => SupportedRules;

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(OnCompilationStart);
    }

    private static void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        if (DisposalTypes.Of(context.Compilation) is not { } types)
        {
            return;
        }

        var reported = new ConcurrentDictionary<Location, bool>();
        context.RegisterOperationBlockAction(blockContext => AnalyzeBlock(blockContext, types, reported));
    }

    private static void AnalyzeBlock(OperationBlockAnalysisContext context, DisposalTypes types, ConcurrentDictionary<Location, bool> reported)
    {
        if (context.OwningSymbol is not IMethodSymbol method || !HasDisposableCreation(context.OperationBlocks, method, types)
            || GraphOf(context) is not { } graph || !OwnershipRun.SupportsFlowAnalysis(graph))
        {
            return;
        }

        OwnershipOptions options = OwnershipOptions.For(context.Options, context.OperationBlocks[0].Syntax.SyntaxTree);
        var run = new OwnershipRun(types, options, context.Compilation, context.CancellationToken);
        OwnershipResult result = OwnershipAnalysis.Analyze(run, new OwnershipFrame(graph, method));
        var notDisposed = new List<Diagnostic>();
        var mayBeDisposed = new List<Diagnostic>();
        var report = new OwnershipReport(result, options, notDisposed, mayBeDisposed);
        report.Add(result.Exit, NotDisposedRule, MayBeDisposedRule);
        if (options.ExceptionPaths)
        {
            report.Add(result.ExceptionExit!, NotDisposedOnExceptionPathsRule, MayBeDisposedOnExceptionPathsRule);
            if (result.UnhandledExit is { } unhandled)
            {
                report.Add(unhandled, NotDisposedOnExceptionPathsRule, MayBeDisposedOnExceptionPathsRule);
            }
        }

        report.AddOwnedParameters(method, types, OwnedParameterNotDisposedRule);
        report.AddBorrowedDisposals(run.BorrowedDisposals, BorrowedParameterDisposedRule);
        foreach (Diagnostic diagnostic in notDisposed.Concat(mayBeDisposed).Where(diagnostic => reported.TryAdd(diagnostic.Location, true)))
        {
            context.ReportDiagnostic(diagnostic);
        }
    }

    private static ControlFlowGraph? GraphOf(OperationBlockAnalysisContext context) =>
        context.OperationBlocks
            .Where(block => block is IMethodBodyOperation or IConstructorBodyOperation or IBlockOperation)
            .Select(context.GetControlFlowGraph)
            .FirstOrDefault();

    private static bool HasDisposableCreation(ImmutableArray<IOperation> blocks, IMethodSymbol method, DisposalTypes types)
    {
        bool hasCreation = blocks.SelectMany(block => block.DescendantsAndSelf()).Any(operation =>
            (operation.Kind is OperationKind.ObjectCreation or OperationKind.TypeParameterObjectCreation or OperationKind.DynamicObjectCreation or OperationKind.Invocation
                || operation.Parent is IArgumentOperation { Parameter.RefKind: RefKind.Out })
            && types.IsDisposable(operation.Type));
        return hasCreation
            || (method.MethodKind == MethodKind.Constructor && method.Parameters.Any(parameter => types.IsTransferType(parameter.Type)))
            || method.Parameters.Any(parameter => types.MarkOf(parameter) != OwnershipMark.None);
    }
}
