// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// DN0119 (native owners report, report only). The facts the native-owners plan is built from, read from each production
/// compilation with the repo's own definitions and deciding nothing: one result per production type (<see cref="NativeOwnerFacts.OfType"/>:
/// kind, IDisposable, service, the <c>T</c> of the Denice <c>Handle</c> it derives from, how many instance fields carry a
/// native thing, native owner, accessibility, the Denice interfaces it implements); one per member whose signature carries a
/// native value (<see cref="NativeOwnerFacts.OfMember"/>); one per reference from a production type to another Denice type or
/// member, with the files it is made in (the callers); and one per call that hands a native value from one type to another
/// (<see cref="NativeOwnerFacts.OfCrossing"/>): an argument or a return whose type carries a native value
/// (<see cref="NativeThings.CarriesRaw(ITypeSymbol)"/>, a Denice <c>Handle</c> included), made in one type on a method of
/// another Denice type that is not a native call (<see cref="TypeCrossing.CallerOf"/>: a P/Invoke or a native delegate's
/// Invoke is not a crossing). Each result's message is a <c>|</c>-separated record whose first field names
/// its kind (type, member, reference, crossing, name, name candidate). A native name (<see cref="NativeNames"/>: an integer a
/// native library hands back as the name of a resource it made, a GL texture or a CUDA device pointer) crosses like a
/// native value: its crossings are reported, each member of this assembly that carries one is reported as a name, and a
/// call whose name comes from another assembly's member is reported as a name candidate naming that member, for the join
/// with that assembly's names. Its default severity is Info, so it reports without failing the build.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NativeOwnersReportAnalyzer : DiagnosticAnalyzer
{
    /// <summary>The diagnostic identifier reported by this analyzer.</summary>
    public const string DiagnosticId = "DN0119";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Native owners report: the facts the native-owners plan is built from",
        messageFormat: "{0}",
        category: "Denice.Architecture",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "Report only. For every production type: its kind, IDisposable, service, the T of the Denice Handle it derives from, its native fields, native owner, accessibility and Denice interfaces; every member whose signature carries a native value; every reference to another Denice type or member; every call that hands a native value or a native name from one type to another (a call into native code, a P/Invoke or a native delegate, is not one); and the native names: each member that carries an integer a native library hands back as the name of a resource it made (a GL texture, a GL program, a CUDA device pointer), and each call whose name comes from another assembly's member, as a name candidate naming that member.",
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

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

    private static void OnCompilationStart(CompilationStartAnalysisContext start)
    {
        if (BinaryCategories.Read(start.Options, start.CancellationToken).CategoryOf(start.Compilation) != BinaryCategory.Production)
        {
            return;
        }

        var facts = new NativeOwnerFacts(start.Compilation, ServiceType.Of(start.Compilation, start.Options, start.CancellationToken));
        var found = new ConcurrentQueue<(string Text, Location Where)>();
        var references = new ConcurrentDictionary<string, (Location Where, ConcurrentDictionary<string, byte> Files)>(StringComparer.Ordinal);
        start.RegisterSymbolAction(symbol => Enqueue(found, facts.OfType((INamedTypeSymbol)symbol.Symbol)), SymbolKind.NamedType);
        start.RegisterSymbolAction(symbol => Enqueue(found, NativeOwnerFacts.OfMember(symbol.Symbol)), SymbolKind.Method, SymbolKind.Property, SymbolKind.Field);
        start.RegisterSyntaxNodeAction(node => Remember(references, NativeOwnerFacts.ReferenceOf(node)), SyntaxKind.IdentifierName, SyntaxKind.GenericName);
        start.RegisterOperationAction(
            operation => Enqueue(found, NativeOwnerFacts.OfCrossing(operation.Operation, operation.ContainingSymbol)),
            OperationKind.Invocation,
            OperationKind.ObjectCreation);
        var names = new NativeNames(start.Compilation.Assembly);
        start.RegisterOperationAction(operation => names.OnOperation(operation.Operation, operation.ContainingSymbol), NativeNames.Kinds);
        start.RegisterCompilationEndAction(end =>
        {
            foreach ((string text, Location where) in NativeOwnerFacts.OfNames(names))
            {
                found.Enqueue((text, where));
            }

            Report(end, found, references);
        });
    }

    private static void Enqueue(ConcurrentQueue<(string Text, Location Where)> found, (string Text, Location Where)? fact)
    {
        if (fact is { } kept)
        {
            found.Enqueue(kept);
        }
    }

    private static void Remember(
        ConcurrentDictionary<string, (Location Where, ConcurrentDictionary<string, byte> Files)> references, (string Key, Location Where)? reference)
    {
        if (reference is not { } kept)
        {
            return;
        }

        (Location _, ConcurrentDictionary<string, byte> files) = references.GetOrAdd(kept.Key, _ => (kept.Where, new ConcurrentDictionary<string, byte>(StringComparer.Ordinal)));
        files.TryAdd(kept.Where.SourceTree?.FilePath ?? string.Empty, 0);
    }

    private static void Report(
        CompilationAnalysisContext context,
        IEnumerable<(string Text, Location Where)> found,
        IEnumerable<KeyValuePair<string, (Location Where, ConcurrentDictionary<string, byte> Files)>> references)
    {
        foreach ((string text, Location where) in found)
        {
            context.ReportDiagnostic(Diagnostic.Create(Rule, where, text));
        }

        foreach (KeyValuePair<string, (Location Where, ConcurrentDictionary<string, byte> Files)> reference in references)
        {
            string files = string.Join(";", reference.Value.Files.Keys.OrderBy(file => file, StringComparer.Ordinal));
            context.ReportDiagnostic(Diagnostic.Create(Rule, reference.Value.Where, "reference|" + reference.Key + "|" + files));
        }
    }
}
