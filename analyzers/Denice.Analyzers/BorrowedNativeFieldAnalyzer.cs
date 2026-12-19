// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// DN0115 (borrow rule, report only): a native thing (<see cref="NativeThings"/>) or a Resource (DN0114) that a class does
/// not own may be used only inside a method; a class that keeps one it was handed in a field (a declared field, an
/// auto-property, a positional record property, or a captured primary-constructor parameter) is reported, unless the
/// field is marked <c>[Borrowed]</c>. Handed means an unmarked or <c>[Borrowed]</c> parameter, a member read from another
/// object, or a value another type writes into the field; what the class made, or got through an <c>[Owned]</c>
/// parameter, it owns. A struct is a copy and is not read. A Resource here is one declared in the same compilation. Its
/// default severity is Info, so it reports without failing the build.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class BorrowedNativeFieldAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0115";

    private const string Category = "Denice.Reliability";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "A native thing or Resource a class does not own is not kept in a field",
        messageFormat: "'{0}' keeps '{1}' of type '{2}', which it does not own (from {3}); use it only inside a method, or mark the field [Borrowed]",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "A native thing (a native handle, pointer or nint, a SafeHandle or CriticalHandle, a Denice Handle, a COM object, or a Vortice, SharpGen, SkiaSharp or CefGlue object) or a Resource that a class does not own may be used only inside a method. Storing one it was handed in a field is reported unless the field is marked [Borrowed]. Report only.",
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    private static readonly ImmutableArray<DiagnosticDescriptor> SupportedRules = ImmutableArray.Create(Rule);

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
                start.RegisterCompilationEndAction(end => Report(end, facts));
            }
        });
    }

    private static void Report(CompilationAnalysisContext context, OwnershipFacts facts)
    {
        foreach (KeyValuePair<StoredSlot, string[]> slot in facts.Borrowed(facts.Resources()))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                Rule,
                slot.Key.Location,
                slot.Key.Holder.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                slot.Key.Name,
                slot.Key.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                string.Join(", ", slot.Value)));
        }
    }
}
