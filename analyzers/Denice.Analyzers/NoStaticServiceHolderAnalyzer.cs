// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// Reports a static that holds a service, or mutable state, anywhere outside the lookup (Tim, 2026-12-02: "I would argue
/// you should never store a service. Only ever call Get and then use it."; 2026-12-04: mutable statics of Denice classes
/// become services). A static (not <c>const</c>) field or property is reported in each of these cases.
/// <list type="bullet">
/// <item>its type's tree holds a service type (<see cref="ServiceType"/>);</item>
/// <item>it holds a service further down: a Denice class or struct in its tree has a field that holds one, all the way
/// down (Tim's "close");</item>
/// <item>it is mutable: a field that is not <c>readonly</c>, or an auto-property with a setter;</item>
/// <item>it is a <c>readonly</c> field (or getter-only auto-property) of a mutable collection class from
/// <c>System.Collections.Generic</c> or <c>System.Collections.Concurrent</c>.</item>
/// </list>
/// The one exemption is a native callback slot (<see cref="CallbackSlot"/>, Tim's "strict"): a private static field read
/// only inside an <c>[UnmanagedCallersOnly]</c> method of its own type. The lookup's own assembly holds the services and is
/// not analysed. The state moves into a registered service, reached with <c>ServiceLookup.Get</c> where it is used.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class NoStaticServiceHolderAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0024";

    private const string Category = "Denice.Architecture";
    private const string HoldsService = "holds a service";
    private const string HoldsServiceInside = "holds a service inside a field of what it holds";
    private const string IsMutable = "is mutable state";
    private const string IsMutableCollection = "is a mutable collection";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "A static must not hold a service or mutable state",
        messageFormat: "Static '{0}' {1}; register it in its assembly's Register method and call ServiceLookup.Get where it is used",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A static field or property must not hold a service (a type located through Registrar.Shared or Registrar.Each in any project of the solution: the registered type, or the class its factory makes with new), anywhere in its type or inside the fields of the Denice types it holds, and must not be mutable state (a non-readonly field, a settable auto-property, or a mutable collection). The state belongs to a registered service, fetched with ServiceLookup.Get at the point of use. The only exemption is a native callback slot: a private static field read only inside an [UnmanagedCallersOnly] method of its own type.",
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

    private static void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        if (string.Equals(context.Compilation.AssemblyName, ServiceType.LookupAssemblyName, StringComparison.Ordinal))
        {
            return;
        }

        ServiceType services = ServiceType.Of(context.Compilation, context.Options, context.CancellationToken);
        var slots = new CallbackSlot();
        var found = new ConcurrentBag<Finding>();
        context.RegisterOperationAction(slots.Observe, OperationKind.FieldReference);
        context.RegisterSymbolAction(symbolContext => Inspect(symbolContext.Symbol, found, services), SymbolKind.Field, SymbolKind.Property);
        context.RegisterCompilationEndAction(endContext =>
        {
            foreach (Finding finding in found)
            {
                if (finding.Holder is IFieldSymbol field && slots.IsSlot(field))
                {
                    continue;
                }

                endContext.ReportDiagnostic(Diagnostic.Create(Rule, finding.Holder.Locations[0], finding.Holder.Name, finding.Reason));
            }
        });
    }

    private static void Inspect(ISymbol holder, ConcurrentBag<Finding> found, ServiceType services)
    {
        if (!holder.IsStatic || holder.IsImplicitlyDeclared)
        {
            return;
        }

        string? why = holder switch
        {
            IFieldSymbol { IsConst: true } => null,
            IFieldSymbol field => Why(field.Type, mutable: !field.IsReadOnly, services),
            IPropertySymbol property when IsAutoProperty(property) => Why(property.Type, mutable: property.SetMethod is not null, services),
            IPropertySymbol property => services.InTree(property.Type) ? HoldsService : null,
            _ => null,
        };

        if (why is not null)
        {
            found.Add(new Finding(holder, why));
        }
    }

    private static string? Why(ITypeSymbol type, bool mutable, ServiceType services)
    {
        if (services.InTree(type))
        {
            return HoldsService;
        }

        if (services.HeldInside(type))
        {
            return HoldsServiceInside;
        }

        if (mutable)
        {
            return IsMutable;
        }

        return IsMutableCollectionType(type) ? IsMutableCollection : null;
    }

    private static bool IsAutoProperty(IPropertySymbol property)
    {
        foreach (ISymbol member in property.ContainingType.GetMembers())
        {
            if (member is IFieldSymbol field && SymbolEqualityComparer.Default.Equals(field.AssociatedSymbol, property))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsMutableCollectionType(ITypeSymbol type)
    {
        return type is INamedTypeSymbol { TypeKind: TypeKind.Class } named
            && (WellKnownType.IsInNamespace(named, KnownNamespaces.SystemCollectionsGeneric)
                || WellKnownType.IsInNamespace(named, KnownNamespaces.SystemCollectionsConcurrent));
    }

    private sealed class Finding
    {
        internal Finding(ISymbol holder, string reason)
        {
            Holder = holder;
            Reason = reason;
        }

        internal ISymbol Holder { get; }

        internal string Reason { get; }
    }
}
