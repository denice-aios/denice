// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// DN0113 (native-value confinement, report only). Tim's rule: "A native value (nint, nuint, a pointer or a function
/// pointer) may exist only as a private field of the one class that creates it and releases it. That class gets it from
/// the native call that opens or creates it, and releases it in its Dispose. Nowhere else may a native value appear: not in
/// another class's field, internal or private, and not in a property, parameter, return type, record or interface." This
/// analyzer reports every place that rule is broken.
/// <para>
/// A Denice <c>Handle</c> (the base record and every record derived from it) counts as a native value: Tim's ruling, a
/// wrapper holding a raw native value is a raw native value (<see cref="NativeThings.IsHandleValue"/>).
/// </para>
/// <para>
/// Every declaration that carries a native value (<see cref="NativeValueDeclarations"/>) is reported, except a private
/// field of a class (not a record) that both creates and releases it: every value the class writes to the field comes
/// from a native creation (<see cref="ValueOrigins"/>: a P/Invoke, a native function pointer call, or .NET's native
/// allocators, followed through calls), and a release of the field (a call named close, free, release, destroy...) is made
/// in the class's <c>Dispose</c> or a method it calls (<see cref="DisposeReach"/>); the writes and releases are the
/// Resource rule's (<see cref="ResourceFacts"/>). A static or function-pointer field of a class the native owner table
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
        description: "A native value (nint, nuint, a pointer or a function pointer, or a Denice Handle, which wraps one) may exist only as a private field of the one class that creates it (from the native call that opens or creates it) and releases it in its Dispose. It may not appear in another class's field, a property, a parameter, a return type, a record or an interface. Allowed: P/Invoke declarations, [StructLayout] native structs' fields, locals inside a method, and process-lifetime handles (static or function-pointer fields) in a native owner class. Report only.",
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

        ResourceFacts? facts = ResourceFacts.Start(start);
        var reach = new DisposeReach();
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
        start.RegisterOperationAction(operation => reach.OnCall((IInvocationOperation)operation.Operation, operation.ContainingSymbol), OperationKind.Invocation);
        start.RegisterCompilationEndAction(end => Report(end, found, facts, reach));
    }

    private void Report(CompilationAnalysisContext context, IEnumerable<NativeValueAppearance> found, ResourceFacts? facts, DisposeReach reach)
    {
        IReadOnlyDictionary<StoredSlot, StoredWrite[]> slots = facts?.Slots() ?? new Dictionary<StoredSlot, StoredWrite[]>();
        DisposalTypes? types = DisposalTypes.Of(context.Compilation);
        foreach (NativeValueAppearance appearance in found)
        {
            string? why = appearance.Why ?? WhyNotOwned(context.Compilation, (IFieldSymbol)appearance.Member, slots, facts, types, reach);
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
    private string? WhyNotOwned(
        Compilation compilation, IFieldSymbol field, IReadOnlyDictionary<StoredSlot, StoredWrite[]> slots, ResourceFacts? facts, DisposalTypes? types, DisposeReach reach)
    {
        INamedTypeSymbol holder = field.ContainingType;
        bool processLifetime = field.IsStatic || field.Type is IFunctionPointerTypeSymbol;
        if (processLifetime && _table.IsAnyOwner(compilation, holder))
        {
            return null;
        }

        var problems = new List<string>();
        StoredWrite[] writes = StoredSlot.Of(field) is { } slot && slots.TryGetValue(slot, out StoredWrite[]? kept) ? kept : Array.Empty<StoredWrite>();
        string[] notCreated = writes.Where(write => write.Origin.Kind != ValueOriginKind.Created)
            .Select(write => write.Origin.Detail).Distinct(StringComparer.Ordinal).OrderBy(detail => detail, StringComparer.Ordinal).ToArray();
        if (notCreated.Length > 0)
        {
            problems.Add("not created here (from " + string.Join(", ", notCreated) + ")");
        }
        else if (writes.Length == 0)
        {
            problems.Add("not created here (no native call in '" + holder.Name + "' writes it)");
        }

        if (types is null || !types.IsDisposable(holder))
        {
            problems.Add("not released in Dispose ('" + holder.Name + "' is not IDisposable)");
        }
        else if (StoredSlot.Of(field) is not { } released || facts is null || !facts.ReleasedIn(released).Any(reach.RunsInDispose))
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
