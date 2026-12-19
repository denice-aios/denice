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
/// at that parameter only. The behaviours carried over from CA2000 are listed in DisposeOwnedObjectsAnalyzer.md. A native
/// value (<c>nint</c>, <c>nuint</c>, a pointer, or a Denice <c>Handle</c> record) a native creation makes is tracked the
/// same way, and reported when it is not closed, freed or released (a call named so), returned, stored or handed on.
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
    private const string Description = "A disposable object a method creates is disposed, returned, stored or handed to an owner on every path before the method ends; a native value a native call creates is released (closed, freed or released) the same way. DN0109 replaces CA2000 and makes CA2000's decisions; [Owned] and [Borrowed] on a parameter override the default ownership at that parameter.";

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

    private static readonly DiagnosticDescriptor NotReleasedRule = new(
        DiagnosticId,
        Title,
        "Release the native value made by '{0}' (close, free or release it) before all references to it are out of scope",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: Description);

    private static readonly DiagnosticDescriptor MayBeReleasedRule = new(
        DiagnosticId,
        Title,
        "The native value made by '{0}' is not released on every path: close, free or release it on every path, or store, return or pass it on, before all references to it are out of scope",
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
        NotReleasedRule,
        MayBeReleasedRule,
        OwnedParameterNotDisposedRule,
        BorrowedParameterDisposedRule);

    private readonly NativeOwnerTable _owners;

    /// <summary>Initializes a new instance of the <see cref="DisposeOwnedObjectsAnalyzer"/> class over the production
    /// native owner table.</summary>
    public DisposeOwnedObjectsAnalyzer()
        : this(NativeOwners.Table)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="DisposeOwnedObjectsAnalyzer"/> class over
    /// <paramref name="owners"/>, which says which static fields keep a native value for the process.</summary>
    /// <param name="owners">The native owner table.</param>
    internal DisposeOwnedObjectsAnalyzer(NativeOwnerTable owners)
    {
        _owners = owners;
    }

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

    private static void AnalyzeBlock(OperationBlockAnalysisContext context, DisposalTypes types, ConcurrentDictionary<Location, bool> reported)
    {
        if (context.OwningSymbol is IMethodSymbol method)
        {
            if ((types.HasDisposableCreation(context.OperationBlocks, method) || types.HasNativeCreation(context.OperationBlocks)
                    || method.Parameters.Any(parameter => types.MarkOf(parameter) != OwnershipMark.None))
                && OwnershipRun.BodyGraphOf(context.OperationBlocks, context.GetControlFlowGraph) is { } graph)
            {
                Analyze(context, types, reported, graph, method, initializer: false);
            }

            return;
        }

        // DN0109's departure from CA2000 (DisposeOwnedObjectsAnalyzer.md): a field or property initializer runs as part of
        // its type's constructor, and a native value it makes is released, stored or handed on there like anywhere else.
        if (context.OwningSymbol is IFieldSymbol or IPropertySymbol && types.HasNativeCreation(context.OperationBlocks)
            && InitializerOwner(context.OwningSymbol) is { } constructor
            && context.OperationBlocks.FirstOrDefault(block => block is IFieldInitializerOperation or IPropertyInitializerOperation) is { } initializer)
        {
            Analyze(context, types, reported, context.GetControlFlowGraph(initializer), constructor, initializer: true);
        }
    }

    // The constructor an initializer runs in: the static constructor for a static member, else an instance constructor.
    private static IMethodSymbol? InitializerOwner(ISymbol member) =>
        member.IsStatic ? member.ContainingType.StaticConstructors.FirstOrDefault() : member.ContainingType.InstanceConstructors.FirstOrDefault();

    private static void Analyze(OperationBlockAnalysisContext context, DisposalTypes types, ConcurrentDictionary<Location, bool> reported, ControlFlowGraph graph, IMethodSymbol method, bool initializer)
    {
        if (!OwnershipRun.SupportsFlowAnalysis(graph))
        {
            return;
        }

        OwnershipOptions options = OwnershipOptions.For(context.Options, context.OperationBlocks[0].Syntax.SyntaxTree, DiagnosticId);
        var run = new OwnershipRun(types, options, context.Compilation, context.CancellationToken);
        OwnershipResult result = OwnershipAnalysis.Analyze(run, new OwnershipFrame(graph, method));
        var notDisposed = new List<Diagnostic>();
        var mayBeDisposed = new List<Diagnostic>();
        var report = new OwnershipReport(result, options, types, notDisposed, mayBeDisposed);
        report.Add(result.Exit, NotDisposedRule, MayBeDisposedRule, NotReleasedRule, MayBeReleasedRule);
        if (options.ExceptionPaths)
        {
            report.Add(result.ExceptionExit!, NotDisposedOnExceptionPathsRule, MayBeDisposedOnExceptionPathsRule, NotReleasedRule, MayBeReleasedRule);
            if (result.UnhandledExit is { } unhandled)
            {
                report.Add(unhandled, NotDisposedOnExceptionPathsRule, MayBeDisposedOnExceptionPathsRule, NotReleasedRule, MayBeReleasedRule);
            }
        }

        if (!initializer)
        {
            report.AddOwnedParameters(method, OwnedParameterNotDisposedRule);
            report.AddBorrowedDisposals(run.BorrowedDisposals, BorrowedParameterDisposedRule);
        }

        // An initializer is read for native values only: disposables made in one keep CA2000's decision (it reads methods).
        foreach (Diagnostic diagnostic in notDisposed.Concat(mayBeDisposed)
            .Where(diagnostic => !initializer || ReferenceEquals(diagnostic.Descriptor, NotReleasedRule) || ReferenceEquals(diagnostic.Descriptor, MayBeReleasedRule))
            .Where(diagnostic => reported.TryAdd(diagnostic.Location, true)))
        {
            context.ReportDiagnostic(diagnostic);
        }
    }

    private void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        if (DisposalTypes.Of(context.Compilation, _owners) is not { } types)
        {
            return;
        }

        var reported = new ConcurrentDictionary<Location, bool>();
        context.RegisterOperationBlockAction(blockContext => AnalyzeBlock(blockContext, types, reported));
    }
}
