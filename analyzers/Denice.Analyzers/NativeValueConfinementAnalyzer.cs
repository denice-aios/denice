// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// DN0113 (native-value confinement, report only). Tim's rule: "A native value (nint, nuint, a pointer or a function
/// pointer) may exist only as a private field of the one class that creates it and releases it. That class gets it from
/// the native call that opens or creates it, and releases it in its Dispose. Nowhere else may a native value appear: not in
/// another class's field, internal or private, and not in a property, parameter, return type, record or interface." This
/// analyzer reports every place that rule is broken.
/// <para>
/// Every declaration that carries a native value (<see cref="NativeValueDeclarations"/>) is reported, except a private
/// field of a class (not a record) that both creates and releases it: every value the class writes to the field comes
/// from a native creation (<see cref="NativeThings.IsNativeCreation"/>, followed through calls), and the class's Dispose
/// methods release it (a call named close, free, release, destroy... given the field's value), as DN0110 reads them; the
/// writes and releases are the shared ownership facts (<see cref="OwnershipFacts"/>). A static or function-pointer field of a class the native owner table
/// names as an owner is a handle kept for the whole process (a loaded library, a resolved function pointer) and needs no
/// release. P/Invoke declarations, <c>[StructLayout]</c> native structs' fields, and locals inside a method are allowed.
/// </para>
/// <para>
/// Only production assemblies are read (the binary categories file, as DN0108 reads it). The default severity is Info, so
/// the rule reports without failing the build.
/// </para>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NativeValueConfinementAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0113";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "A native value exists only as a private field of the class that creates and releases it",
        messageFormat: "{0} '{1}' carries the native value '{2}': {3}",
        category: "Denice.Architecture",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "A native value (nint, nuint, a pointer or a function pointer) may exist only as a private field of the one class that creates it (from the native call that opens or creates it) and releases it in its Dispose. It may not appear in another class's field, a property, a parameter, a return type, a record or an interface. Allowed: P/Invoke declarations, [StructLayout] native structs' fields, locals inside a method, and process-lifetime handles (static or function-pointer fields) in a native owner class. Report only.",
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    private static readonly ImmutableArray<DiagnosticDescriptor> SupportedRules = ImmutableArray.Create(Rule);

    private readonly NativeOwnerTable _table;

    /// <summary>Initializes a new instance of the <see cref="NativeValueConfinementAnalyzer"/> class over the production
    /// native owner table.</summary>
    public NativeValueConfinementAnalyzer()
        : this(NativeOwners.Table)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="NativeValueConfinementAnalyzer"/> class over
    /// <paramref name="table"/>, so the rule can be exercised against a fixture table.</summary>
    /// <param name="table">The native owner table.</param>
    internal NativeValueConfinementAnalyzer(NativeOwnerTable table)
    {
        _table = table;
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

    // Whether every value written to a field is a library handle (NativeLibrary.Load or TryLoad made it) or an export
    // looked up in a library (GetExport, TryGetExport): what a native owner keeps for the whole process.
    private static bool IsLibraryHandle(IReadOnlyList<FieldWrite> writes) =>
        writes.Count > 0 && writes.SelectMany(write => write.Origins).All(origin =>
            (origin.Kind == ValueOriginKind.Created && NativeThings.IsLibraryLoad(origin.Maker))
            || (origin.Kind == ValueOriginKind.Handed && NativeThings.IsLibraryExport(origin.Source)));

    private static string NameOf(ISymbol member) => member switch
    {
        IParameterSymbol parameter => parameter.Name + "' of '" + parameter.ContainingSymbol.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
        INamedTypeSymbol type => type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
        _ => member.ContainingType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) + "." + member.Name,
    };

    private void OnCompilationStart(CompilationStartAnalysisContext start)
    {
        if (BinaryCategories.Read(start.Options, start.CancellationToken).CategoryOf(start.Compilation) != BinaryCategory.Production)
        {
            return;
        }

        OwnershipFacts? facts = OwnershipFacts.Start(start);
        var found = new ConcurrentQueue<NativeValueAppearance>();
        start.RegisterSymbolAction(
            symbol =>
            {
                foreach (NativeValueAppearance appearance in NativeValueDeclarations.Of(symbol.Symbol))
                {
                    found.Enqueue(appearance);
                }
            },
            SymbolKind.NamedType,
            SymbolKind.Field,
            SymbolKind.Property,
            SymbolKind.Method);
        start.RegisterCompilationEndAction(end => Report(end, found, facts));
    }

    private void Report(CompilationAnalysisContext context, IEnumerable<NativeValueAppearance> found, OwnershipFacts? facts)
    {
        DisposalTypes? types = DisposalTypes.Of(context.Compilation);
        foreach (NativeValueAppearance appearance in found)
        {
            string? why = appearance.Why ?? WhyNotOwned(context.Compilation, (IFieldSymbol)appearance.Member, facts, types);
            if (why is not null && appearance.Member.Locations.FirstOrDefault(location => location.IsInSource) is { } location)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    Rule,
                    location,
                    appearance.PlaceName,
                    NameOf(appearance.Member),
                    appearance.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                    why));
            }
        }
    }

    // Why a private field of a class is not that class's own native value: it is not created there from a native call, or
    // not released in its Dispose. Null when it is, or when it is a handle kept for the whole process by a native owner.
    private string? WhyNotOwned(Compilation compilation, IFieldSymbol field, OwnershipFacts? facts, DisposalTypes? types)
    {
        INamedTypeSymbol holder = field.ContainingType;
        bool processLifetime = field.IsStatic || field.Type is IFunctionPointerTypeSymbol;
        IReadOnlyList<FieldWrite> writes = StoredSlot.Of(field) is { } slot && facts is not null ? facts.WritesOf(slot) : Array.Empty<FieldWrite>();
        if (_table.KeepsForProcess(compilation, field) && IsLibraryHandle(writes))
        {
            return null;
        }

        var problems = new List<string>();
        string[] notCreated = writes.SelectMany(write => write.Origins).Where(origin => origin.Kind != ValueOriginKind.Created)
            .Select(origin => origin.Detail).Distinct(StringComparer.Ordinal).OrderBy(detail => detail, StringComparer.Ordinal).ToArray();
        if (notCreated.Length > 0)
        {
            problems.Add("not created here (from " + string.Join(", ", notCreated) + ")");
        }
        else if (writes.Count == 0)
        {
            problems.Add("not created here (no native call in '" + holder.Name + "' writes it)");
        }

        if (types is null || !types.IsDisposable(holder))
        {
            problems.Add("not released in Dispose ('" + holder.Name + "' is not IDisposable)");
        }
        else if (facts is null || !facts.IsReleasedInDispose(field))
        {
            problems.Add("not released in Dispose (no close, free or release of it runs in '" + holder.Name + ".Dispose')");
        }

        if (problems.Count > 0 && processLifetime)
        {
            problems.Add("a static or function pointer is kept for the whole process only by its library's owner class in the native owner table");
        }

        return problems.Count == 0 ? null : string.Join("; ", problems);
    }
}
