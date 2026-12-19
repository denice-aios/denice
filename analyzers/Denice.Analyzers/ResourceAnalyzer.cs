// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// DN0114 (Resource rule, report only): a class is a Resource when it owns a native thing (<see cref="NativeThings"/>): it
/// made it, or got it through an <c>[Owned]</c> parameter; a <c>SafeHandle</c> or <c>CriticalHandle</c> owns the handle
/// it boxes. A Resource must be <see cref="IDisposable"/> and release what it owns. For a disposable native thing in a
/// disposable class the ownership is DN0110's own decision (<see cref="TypeFieldOwnership"/>), and DN0110 checks that it
/// is released; this rule adds the native things that are not disposable (<c>nint</c>, pointers, Denice <c>Handle</c>s,
/// COM interfaces) and the classes that are not disposable (see <see cref="OwnershipFacts"/>). It
/// reports each class the rule makes a Resource, naming what it owns and the release it found for each (or that it found
/// none), each Resource that is not disposable, and each raw native value whose owner it cannot decide (a call it cannot
/// follow), with why. A raw native value (<c>nint</c>, <c>nuint</c>, a pointer) is owned only when it comes from a native
/// creation (a P/Invoke, a native function pointer call, or .NET's native allocators), followed through calls. Its
/// default severity is Info, so it reports without failing the build.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ResourceAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0114";

    private const string Category = "Denice.Reliability";
    private const string Title = "A class that owns a native thing is a Resource";
    private const string Description = "A class is a Resource when it owns a native thing (a native handle, pointer or nint, a SafeHandle or CriticalHandle, a Denice Handle, a COM object, or a Vortice, SharpGen, SkiaSharp or CefGlue object): it created it, or got it through an [Owned] parameter. A Resource must be IDisposable and release what it owns; DN0110 checks the releasing of disposable fields. Report only.";

    private static readonly DiagnosticDescriptor IsResourceRule = new(
        DiagnosticId,
        Title,
        "'{0}' is a Resource: it owns {1}",
        Category,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: Description,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    private static readonly DiagnosticDescriptor NotDisposableRule = new(
        DiagnosticId,
        Title,
        "Resource '{0}' is not IDisposable: make it IDisposable and release {1}",
        Category,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: Description,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    private static readonly DiagnosticDescriptor UndecidedRule = new(
        DiagnosticId,
        Title,
        "'{0}' keeps {1}, and whether it owns it cannot be decided: {2}",
        Category,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: Description,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    private static readonly ImmutableArray<DiagnosticDescriptor> SupportedRules = ImmutableArray.Create(IsResourceRule, NotDisposableRule, UndecidedRule);

    private readonly Action<OwnershipFacts>? _onFacts;

    /// <summary>Initializes a new instance of the <see cref="ResourceAnalyzer"/> class.</summary>
    public ResourceAnalyzer()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ResourceAnalyzer"/> class that also hands the finished ownership facts
    /// of each compilation to <paramref name="onFacts"/>, so the facts no rule reports yet (the pairing of releases with
    /// the native calls that made what they end) can be exercised.
    /// </summary>
    /// <param name="onFacts">What to do with the facts at the compilation's end.</param>
    internal ResourceAnalyzer(Action<OwnershipFacts> onFacts)
    {
        _onFacts = onFacts;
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
        context.RegisterCompilationStartAction(start =>
        {
            if (OwnershipFacts.Start(start) is { } facts)
            {
                start.RegisterCompilationEndAction(end =>
                {
                    Report(end, facts);
                    _onFacts?.Invoke(facts);
                });
            }
        });
    }

    private static void Report(CompilationAnalysisContext context, OwnershipFacts facts)
    {
        foreach (ResourceType resource in facts.Resources())
        {
            Location? where = resource.Type.Locations.FirstOrDefault(location => location.IsInSource);
            string name = resource.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            string owned = string.Join(", ", resource.Owned);
            context.ReportDiagnostic(Diagnostic.Create(IsResourceRule, where, name, owned));
            if (!resource.IsDisposable)
            {
                context.ReportDiagnostic(Diagnostic.Create(NotDisposableRule, where, name, owned));
            }
        }

        foreach (KeyValuePair<StoredSlot, string[]> slot in facts.Undecided())
        {
            context.ReportDiagnostic(Diagnostic.Create(
                UndecidedRule,
                slot.Key.Location,
                slot.Key.Holder.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                OwnershipFacts.Describe(slot.Key),
                string.Join(", ", slot.Value)));
        }
    }
}
