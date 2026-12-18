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
/// DN0117 (callback hand-off, report only). Tim's requirement: every native callback (a method marked
/// <c>[UnmanagedCallersOnly]</c>, or a delegate passed to native code as a function pointer) is a wrapper at the native
/// boundary. Its native parameters (nint, nuint, pointers, function pointers) are borrowed for the duration of the call.
/// The callback must convert them into safe managed values before handing anything to managed code; the managed code it
/// calls must never receive a native value.
/// <para>
/// Every native parameter and native return of every callback (<see cref="NativeCallbacks"/>) is reported once, with the
/// worst of its uses (<see cref="CallbackFlow"/>): (a) stays at the boundary, (b) converted to a managed value, (c) kept
/// inside the owner class, not converted, (d) leaks to managed code; and the managed receivers it reaches raw. A use the
/// check cannot classify is reported as not classified, with why.
/// </para>
/// <para>
/// Only production assemblies are read (the binary categories file, as DN0108 reads it). The default severity is Info, so
/// the rule reports without failing the build.
/// </para>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CallbackHandoffAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0117";

    private const string Separator = " ; ";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "A native callback converts its native values before handing anything to managed code",
        messageFormat: "{0} '{1}' ({2}) of callback '{3}': ({4}) {5} | receivers: {6} | uses: {7}",
        category: "Denice.Architecture",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "Every native callback (an [UnmanagedCallersOnly] method, or a delegate passed to native code as a function pointer) is a wrapper at the native boundary: its native parameters (nint, nuint, pointers, function pointers) are borrowed for the call and must be converted to safe managed values before anything is handed to managed code. Each native parameter and native return is classified: (a) stays at the boundary, (b) converted to a managed value, (c) kept inside the owner class, not converted, (d) leaks to managed code, with the receivers it reaches. Report only.",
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
        context.RegisterCompilationStartAction(OnCompilationStart);
    }

    private static void OnCompilationStart(CompilationStartAnalysisContext start)
    {
        if (BinaryCategories.Read(start.Options, start.CancellationToken).CategoryOf(start.Compilation) != BinaryCategory.Production)
        {
            return;
        }

        var found = new ConcurrentQueue<Diagnostic>();
        var nativeSignatures = new ConcurrentDictionary<IMethodSymbol, Diagnostic[]>(SymbolEqualityComparer.Default);
        var handedToNative = new ConcurrentDictionary<IMethodSymbol, bool>(SymbolEqualityComparer.Default);
        start.RegisterOperationBlockAction(block =>
        {
            if (block.OwningSymbol is not IMethodSymbol method || !HasNativeSignature(method))
            {
                return;
            }

            Diagnostic[] reports = Classify(method, block.OperationBlocks, method.Name).ToArray();
            if (NativeCallbacks.IsUnmanagedCallersOnly(method))
            {
                Enqueue(found, reports);
            }
            else
            {
                nativeSignatures[method.OriginalDefinition] = reports;
            }
        });
        start.RegisterOperationAction(
            operation =>
            {
                var creation = (IDelegateCreationOperation)operation.Operation;
                if (!NativeCallbacks.IsHandedToNative(creation))
                {
                    return;
                }

                switch (creation.Target)
                {
                    case IAnonymousFunctionOperation lambda when HasNativeSignature(lambda.Symbol):
                        Enqueue(found, Classify(lambda.Symbol, ImmutableArray.Create<IOperation>(lambda), "lambda in " + operation.ContainingSymbol.Name));
                        break;
                    case IMethodReferenceOperation reference:
                        handedToNative[reference.Method.OriginalDefinition] = true;
                        break;
                }
            },
            OperationKind.DelegateCreation);
        start.RegisterCompilationEndAction(end =>
        {
            foreach (KeyValuePair<IMethodSymbol, Diagnostic[]> method in nativeSignatures.Where(method => handedToNative.ContainsKey(method.Key)))
            {
                Enqueue(found, method.Value);
            }

            foreach (Diagnostic diagnostic in found)
            {
                end.ReportDiagnostic(diagnostic);
            }
        });
    }

    private static void Enqueue(ConcurrentQueue<Diagnostic> found, IEnumerable<Diagnostic> reports)
    {
        foreach (Diagnostic report in reports)
        {
            found.Enqueue(report);
        }
    }

    private static bool HasNativeSignature(IMethodSymbol method) =>
        NativeThings.IsRaw(method.ReturnType) || method.Parameters.Any(parameter => NativeThings.IsRaw(parameter.Type));

    private static IEnumerable<Diagnostic> Classify(IMethodSymbol callback, ImmutableArray<IOperation> body, string name)
    {
        INamedTypeSymbol owner = callback.ContainingType;
        string callbackName = owner.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) + "." + name;
        foreach (IParameterSymbol parameter in callback.Parameters.Where(parameter => NativeThings.IsRaw(parameter.Type)))
        {
            yield return Report(parameter.Locations.FirstOrDefault() ?? callback.Locations.FirstOrDefault(), "parameter", parameter.Name, parameter.Type, callbackName, CallbackFlow.UsesOf(body, owner, callbackName, parameter));
        }

        if (NativeThings.IsRaw(callback.ReturnType))
        {
            yield return Report(callback.Locations.FirstOrDefault(), "return", "return", callback.ReturnType, callbackName, CallbackFlow.SourcesOfReturn(body, owner, callbackName));
        }
    }

    private static Diagnostic Report(Location? location, string place, string name, ITypeSymbol type, string callbackName, IReadOnlyList<CallbackUse> uses)
    {
        CallbackHandoffKind worst = uses.Max(use => use.Kind);
        string[] receivers = uses.Where(use => use.Receiver is not null).OrderByDescending(use => use.Kind)
            .Select(use => use.Receiver + " (" + LetterOf(use.Kind) + ")").Distinct(StringComparer.Ordinal).ToArray();
        string[] details = uses.Select(use => use.Detail).Distinct(StringComparer.Ordinal).ToArray();
        return Diagnostic.Create(
            Rule,
            location,
            place,
            name,
            type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
            callbackName,
            LetterOf(worst),
            LabelOf(worst),
            receivers.Length == 0 ? "none" : string.Join(Separator, receivers),
            string.Join(Separator, details));
    }

    private static string LetterOf(CallbackHandoffKind kind) => kind switch
    {
        CallbackHandoffKind.StaysAtBoundary => "a",
        CallbackHandoffKind.Converted => "b",
        CallbackHandoffKind.KeptInsideOwner => "c",
        CallbackHandoffKind.LeaksToManagedCode => "d",
        _ => "?",
    };

    private static string LabelOf(CallbackHandoffKind kind) => kind switch
    {
        CallbackHandoffKind.StaysAtBoundary => "stays at the boundary",
        CallbackHandoffKind.Converted => "converted to a managed value",
        CallbackHandoffKind.KeptInsideOwner => "kept inside owner, not converted",
        CallbackHandoffKind.LeaksToManagedCode => "leaks to managed code",
        _ => "not classified",
    };
}
