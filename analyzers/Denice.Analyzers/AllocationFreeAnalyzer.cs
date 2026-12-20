// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// DN0118: code marked <c>[AllocationFree]</c> (Denice.Composition.AllocationFreeAttribute), which runs on every audio
/// cycle or every drawn frame, allocates no managed memory each time it runs; allocation that happens once, on first use
/// (a type's static initialization, a thread's first thread-static or thread-local storage), is allowed and not followed.
/// Every method, constructor or property accessor marked so is read with every method it calls, followed through this
/// assembly's own code, and every heap allocation reached is reported where it is, with the marked member it was reached
/// from. A call that cannot be followed must reach a member that is itself marked (checked in its own assembly) or one on
/// <see cref="AllocationFreeLibrary"/>'s list; otherwise the call is reported. Calls chosen at run time (virtual, abstract
/// and interface members) are sound only through marked members, and every override or implementation of a marked member
/// must be marked too; a delegate's target is not known, so invoking one is reported. The operand of a <c>throw</c> and a
/// <c>catch</c>'s filter and handler are not counted: they run only on the way to or after a throw, which itself allocates. Test assemblies and Denice.TestHelpers are not checked: their fakes stand in for marked
/// members only under test.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AllocationFreeAnalyzer : DiagnosticAnalyzer
{
    /// <summary>The diagnostic identifier reported by this analyzer.</summary>
    public const string DiagnosticId = "DN0118";

    private const string AttributeName = "Denice.Composition.AllocationFreeAttribute";

    private const string Category = "Denice.Performance";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Code marked [AllocationFree] allocates no managed memory each time it runs",
        messageFormat: "'{0}' is marked [AllocationFree], but {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A method, constructor or property marked [AllocationFree] runs on every audio cycle or every drawn frame: it and every method it calls, followed through the assembly's own code, allocate no managed memory each time they run. Allocation that happens once, on first use (a type's static initialization, a thread's first thread-static or thread-local storage), is allowed. Each run makes no new of a class, array or delegate, no lambda, boxing, string concatenation or formatting, params array, allocating collection expression, class enumerator, using, event, await or iterator. A call that cannot be followed (into another assembly, through a virtual or interface member, or through a delegate) must reach a member marked [AllocationFree] or one on the analyzer's list of library members that allocate nothing (a listed virtual member's reason covers every implementation the app runs). An override or implementation of a marked member must be marked. The operand of a throw and a catch's filter and handler are not counted: they run only on the way to or after a throw, which itself allocates.",
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    private static readonly ImmutableArray<DiagnosticDescriptor> SupportedRules = ImmutableArray.Create(Rule);

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => SupportedRules;

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        if (context is null)
        {
            throw new System.ArgumentNullException(nameof(context));
        }

        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            // The rule is the shipped code's: a test's fake stands in for a marked member only under test (as DN0025 skips them).
            if (TestAssembly.IsTestSystemAssembly(start.Compilation) || start.Compilation.GetTypeByMetadataName(AttributeName) is not { } attribute)
            {
                return;
            }

            var bodies = new AllocationBodies();
            var marked = new ConcurrentBag<IMethodSymbol>();
            start.RegisterOperationBlockAction(block => Read(block, bodies));
            start.RegisterSymbolAction(symbol => CheckMember(symbol, attribute, marked), SymbolKind.Method);
            start.RegisterCompilationEndAction(end => new AllocationFreeCheck(end, attribute, bodies, Rule).Report(marked));
        });
    }

    /// <summary>Gets a value indicating whether a method, or the property it is an accessor of, is marked.</summary>
    /// <param name="method">The method.</param>
    /// <param name="attribute">The attribute's type.</param>
    /// <returns>Whether it is marked.</returns>
    internal static bool IsMarked(IMethodSymbol method, INamedTypeSymbol attribute)
    {
        IMethodSymbol definition = method.OriginalDefinition;
        return HasAttribute(definition, attribute)
            || (definition.PartialDefinitionPart is { } part && HasAttribute(part, attribute))
            || (definition.AssociatedSymbol is IPropertySymbol property && HasAttribute(property, attribute));
    }

    // Reads each body once: the method's own facts, and its local functions' under their own symbols; a field's or
    // property's initializer is kept with its type's.
    private static void Read(OperationBlockAnalysisContext block, AllocationBodies bodies)
    {
        var locals = new Dictionary<IMethodSymbol, IReadOnlyList<AllocationFact>>(SymbolEqualityComparer.Default);
        var facts = new List<AllocationFact>();
        foreach (IOperation operation in block.OperationBlocks)
        {
            facts.AddRange(AllocationWalker.Read(operation, locals));
        }

        if (block.OwningSymbol is IFieldSymbol or IPropertySymbol)
        {
            bodies.AddInitializer(block.OwningSymbol, facts);
            return;
        }

        if (block.OwningSymbol is not IMethodSymbol method)
        {
            return;
        }

        if (method.IsAsync)
        {
            facts.Add(AllocationFact.Allocates("is async, which allocates its state machine", method.Locations[0]));
        }

        if (IsIterator(method))
        {
            facts.Add(AllocationFact.Allocates("is an iterator, which allocates its enumerator", method.Locations[0]));
        }

        bodies.Methods[AllocationFreeCheck.Normalized(method)] = facts;
        foreach (KeyValuePair<IMethodSymbol, IReadOnlyList<AllocationFact>> local in locals)
        {
            bodies.Methods[AllocationFreeCheck.Normalized(local.Key)] = local.Value;
        }
    }

    // A marked member is a root of the check; an override or implementation of a marked member must be marked itself.
    private static void CheckMember(SymbolAnalysisContext context, INamedTypeSymbol attribute, ConcurrentBag<IMethodSymbol> marked)
    {
        var method = (IMethodSymbol)context.Symbol;
        if (IsMarked(method, attribute))
        {
            marked.Add(method);
            return;
        }

        if (MarkedBase(method, attribute) is { } bases)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                Rule,
                method.Locations.FirstOrDefault(),
                bases.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                "'" + method.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) + "' overrides or implements it and is not marked"));
        }
    }

    // The marked member this method overrides or implements, if any.
    private static IMethodSymbol? MarkedBase(IMethodSymbol method, INamedTypeSymbol attribute)
    {
        for (IMethodSymbol? overridden = method.OverriddenMethod; overridden is not null; overridden = overridden.OverriddenMethod)
        {
            if (IsMarked(overridden, attribute))
            {
                return overridden;
            }
        }

        IEnumerable<IMethodSymbol> implemented = method.ExplicitInterfaceImplementations.Concat(
            method.ContainingType.AllInterfaces
                .SelectMany(face => face.GetMembers().OfType<IMethodSymbol>())
                .Where(member => SymbolEqualityComparer.Default.Equals(method.ContainingType.FindImplementationForInterfaceMember(member), method)));
        return implemented.FirstOrDefault(member => IsMarked(member, attribute));
    }

    private static bool HasAttribute(ISymbol symbol, INamedTypeSymbol attribute) =>
        symbol.GetAttributes().Any(applied => SymbolEqualityComparer.Default.Equals(applied.AttributeClass, attribute));

    private static bool IsIterator(IMethodSymbol method) =>
        method.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax().DescendantNodes(node => node is not (LambdaExpressionSyntax or LocalFunctionStatementSyntax or AnonymousMethodExpressionSyntax)).OfType<YieldStatementSyntax>().Any());
}
