// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// DN0110 (dispose owned fields): Denice's own rule in place of CA2213 (disposable fields should be disposed) and CA1001
/// (types that own disposable fields should be disposable), rewritten on DN0109's flow analysis so that a field holding an
/// <c>[Owned]</c> parameter's object is owned by its type. With no marks it reports what CA2213 and CA1001 report: a
/// disposable type whose Dispose methods never dispose a field it assigned an object it created, and a type that is not
/// disposable but assigns a created object to a disposable field. A field assigned an <c>[Owned]</c> parameter's object
/// (directly or through a local) is owned the same way, and reported naming the parameter. The behaviours carried over
/// are listed in DisposeOwnedObjectsAnalyzer.md. A native field (<c>nint</c>, <c>nuint</c>, a pointer, a Denice
/// <c>Handle</c> record) the class owns (a native creation's value, or an <c>[Owned]</c> parameter's, as the shared
/// ownership facts read it) is reported the same way when the class is not disposable or its Dispose methods never
/// release it (a call named close, free or release given its value).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DisposeOwnedFieldsAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0110";

    private const string Category = "Denice.Reliability";
    private const string Title = "Dispose owned fields";
    private const string Description = "A type that owns a disposable field (assigned an object the type created, or an [Owned] parameter's object) is disposable and disposes the field in its Dispose method. DN0110 replaces CA2213 and CA1001 and makes their decisions.";

    private static readonly DiagnosticDescriptor FieldNotDisposedRule = new(
        DiagnosticId,
        Title,
        "'{0}' contains field '{1}' that is of IDisposable type '{2}', but it is never disposed. Change the Dispose method on '{0}' to call Close or Dispose on this field.",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: Description);

    private static readonly DiagnosticDescriptor TypeNotDisposableRule = new(
        DiagnosticId,
        Title,
        "Type '{0}' owns disposable field(s) '{1}' but is not disposable",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: Description);

    private static readonly DiagnosticDescriptor OwnedFieldNotDisposedRule = new(
        DiagnosticId,
        Title,
        "'{0}' owns field '{1}', which holds what [Owned] parameter '{2}' was given, but never disposes it. Change the Dispose method on '{0}' to call Close or Dispose on this field.",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: Description);

    private static readonly DiagnosticDescriptor OwnedFieldTypeNotDisposableRule = new(
        DiagnosticId,
        Title,
        "Type '{0}' owns field '{1}', which holds what [Owned] parameter '{2}' was given, but is not disposable. Make '{0}' disposable and dispose the field.",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: Description);

    private static readonly DiagnosticDescriptor NativeFieldNotReleasedRule = new(
        DiagnosticId,
        Title,
        "'{0}' owns native field '{1}' of type '{2}' ({3}), but its Dispose methods never release it. Close, free or release '{1}' in the Dispose method of '{0}'.",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: Description,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    private static readonly DiagnosticDescriptor NativeTypeNotDisposableRule = new(
        DiagnosticId,
        Title,
        "Type '{0}' owns native field '{1}' of type '{2}' ({3}) but is not disposable. Make '{0}' disposable and release '{1}' in its Dispose method.",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: Description,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    private static readonly ImmutableArray<DiagnosticDescriptor> SupportedRules = ImmutableArray.Create(
        FieldNotDisposedRule,
        TypeNotDisposableRule,
        OwnedFieldNotDisposedRule,
        OwnedFieldTypeNotDisposableRule,
        NativeFieldNotReleasedRule,
        NativeTypeNotDisposableRule);

    private readonly NativeOwnerTable _owners;

    /// <summary>Initializes a new instance of the <see cref="DisposeOwnedFieldsAnalyzer"/> class over the production
    /// native owner table.</summary>
    public DisposeOwnedFieldsAnalyzer()
        : this(NativeOwners.Table)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="DisposeOwnedFieldsAnalyzer"/> class over
    /// <paramref name="owners"/>, which says which fields may keep a library for the process.</summary>
    /// <param name="owners">The native owner table.</param>
    internal DisposeOwnedFieldsAnalyzer(NativeOwnerTable owners)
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

        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(OnCompilationStart);
    }

    /// <summary>
    /// The native fields (<c>nint</c>, a pointer, a Denice <c>Handle</c> record) a class owns, as the shared ownership
    /// facts read them (a native creation's value, followed through calls, or an <c>[Owned]</c> parameter's): a class that
    /// is not disposable, or whose Dispose methods never release the field, is reported.
    /// </summary>
    private static void ReportNative(CompilationAnalysisContext context, OwnershipFacts facts)
    {
        foreach (KeyValuePair<INamedTypeSymbol, List<KeyValuePair<StoredSlot, string>>> holder in facts.OwnedNativeSlots())
        {
            if (facts.OwnershipOf(holder.Key)?.HasErrors == true)
            {
                continue;
            }

            bool disposable = facts.IsDisposable(holder.Key);
            foreach (KeyValuePair<StoredSlot, string> owned in holder.Value.Where(owned => facts.IsReleasedNative(owned.Key.Type)))
            {
                if (owned.Key.Symbol is IFieldSymbol field && ((disposable && facts.IsReleasedInDispose(field)) || facts.IsKeptForProcess(field)))
                {
                    continue;
                }

                context.ReportDiagnostic(Diagnostic.Create(
                    disposable ? NativeFieldNotReleasedRule : NativeTypeNotDisposableRule,
                    owned.Key.Location,
                    holder.Key.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                    owned.Key.Name,
                    owned.Key.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                    owned.Value));
            }
        }
    }

    private static void Report(SymbolAnalysisContext context, TypeFieldOwnership ownership)
    {
        if (ownership.IsDisposable)
        {
            ReportNotDisposed(context, ownership);
        }
        else
        {
            ReportNotDisposable(context, ownership);
        }
    }

    /// <summary>CA2213's report at each owned field a disposable type never disposes.</summary>
    private static void ReportNotDisposed(SymbolAnalysisContext context, TypeFieldOwnership ownership)
    {
        if (ownership.HasErrors)
        {
            return;
        }

        foreach (KeyValuePair<IFieldSymbol, FieldSource> owned in ownership.OwnedButNotDisposed())
        {
            IFieldSymbol field = owned.Key;
            string typeName = field.ContainingType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            context.ReportDiagnostic(owned.Value.OwnedParameter is { } parameter
                ? Diagnostic.Create(OwnedFieldNotDisposedRule, field.Locations.FirstOrDefault(), typeName, field.Name, parameter.Name)
                : Diagnostic.Create(FieldNotDisposedRule, field.Locations.FirstOrDefault(), typeName, field.Name, field.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
        }
    }

    /// <summary>CA1001's report at a type that is not disposable but owns disposable fields.</summary>
    private static void ReportNotDisposable(SymbolAnalysisContext context, TypeFieldOwnership ownership)
    {
        Location? where = context.Symbol.Locations.FirstOrDefault();
        string[] created = ownership.Owned().Where(owned => owned.Value.OwnedParameter is null).Select(owned => owned.Key.Name).ToArray();
        if (created.Length > 0)
        {
            context.ReportDiagnostic(Diagnostic.Create(TypeNotDisposableRule, where, context.Symbol.Name, string.Join("', '", created)));
        }

        foreach (KeyValuePair<IFieldSymbol, FieldSource> owned in ownership.Owned().Where(owned => owned.Value.OwnedParameter is not null))
        {
            context.ReportDiagnostic(Diagnostic.Create(OwnedFieldTypeNotDisposableRule, owned.Key.Locations.FirstOrDefault(), context.Symbol.Name, owned.Key.Name, owned.Value.OwnedParameter!.Name));
        }
    }

    private void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        if (OwnershipFacts.Start(context, Report, _owners) is { } facts)
        {
            context.RegisterCompilationEndAction(end => ReportNative(end, facts));
        }
    }
}
