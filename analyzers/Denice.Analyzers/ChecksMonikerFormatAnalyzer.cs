// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// DN0124 (checks-moniker-format): every <c>[Checks("…")]</c> (<c>Denice.TestHelpers.ChecksAttribute</c>) names a requirement
/// by a moniker of the valid format, so a test's result is recorded against a requirement that can exist
/// (docs/feature-release-tracking-spec.html, "Which test checked which promise?": "A new analyzer rule checks every Checks
/// moniker has the valid format"). The format is a requirement id's, as eng/work/workitem.py's <c>MONIKER</c> defines it
/// and its validator explains it: lower-case letters, digits and hyphens ending in <c>-r</c> and a number, such as
/// <c>tabs-r3</c>. The rule judges only the format: whether a requirement has that moniker is the work validator's
/// question. A test without the attribute is never reported; no existing test needs one.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ChecksMonikerFormatAnalyzer : DiagnosticAnalyzer
{
    /// <summary>The diagnostic identifier reported by this analyzer.</summary>
    public const string DiagnosticId = "DN0124";

    /// <summary>
    /// The moniker pattern, character for character eng/work/workitem.py's <c>MONIKER</c>, which Python matches whole
    /// (<c>fullmatch</c>); a test reads that file and fails if the two differ.
    /// </summary>
    internal const string MonikerPattern = "[a-z0-9]+(?:-[a-z0-9]+)*-r[0-9]+";

    private const string Category = "Denice.Architecture";

    // Whole-string, as Python's fullmatch: \z, not $, which would also accept a trailing line break.
    private static readonly Regex Moniker = new(
        @"\A(?:" + MonikerPattern + @")\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "A Checks moniker must have the valid format",
        messageFormat: "\"{0}\" is not a valid moniker. Use lower-case letters, digits and hyphens ending in -r<number>, e.g. tabs-r3.",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Every [Checks] attribute names the requirement a test checks by its moniker, the requirement's permanent id: lower-case letters, digits and hyphens ending in -r and a number (eng/work/workitem.py MONIKER), such as tabs-r3. Any other text can never match a requirement, so the test's result could not be recorded against one.");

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
        context.RegisterCompilationStartAction(OnCompilationStart);
    }

    private static void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        // Only the test system can reference Denice.TestHelpers (DN0018), so only it can carry the attribute.
        if (!TestAssembly.IsTestSystemAssembly(context.Compilation))
        {
            return;
        }

        context.RegisterSymbolAction(AnalyzeMethod, SymbolKind.Method);
    }

    private static void AnalyzeMethod(SymbolAnalysisContext context)
    {
        foreach (AttributeData attribute in context.Symbol.GetAttributes())
        {
            // An argument that is not a constant string is the compiler's error, not this rule's.
            if (!TestHelperTypes.Is(attribute.AttributeClass, TestHelperTypes.ChecksTypeName)
                || attribute.ConstructorArguments.Length != 1
                || attribute.ConstructorArguments[0].Kind != TypedConstantKind.Primitive)
            {
                continue;
            }

            TypedConstant argument = attribute.ConstructorArguments[0];
            if (IsMoniker(argument.Value as string))
            {
                continue;
            }

            SyntaxReference? applied = attribute.ApplicationSyntaxReference;
            Location location = applied is null
                ? context.Symbol.Locations[0]
                : Location.Create(applied.SyntaxTree, applied.Span);
            context.ReportDiagnostic(Diagnostic.Create(Rule, location, argument.Value as string ?? "null"));
        }
    }

    // The text a [Checks] attribute was given has the valid format: the whole text is a moniker.
    private static bool IsMoniker(string? moniker) => moniker is not null && Moniker.IsMatch(moniker);
}
