// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// DN0118's check at the end of a compilation: from each marked member, every fact of every method reached is judged, and
/// each problem is reported once, where it is, naming the marked member it was first reached from and the method it is in.
/// </summary>
internal sealed class AllocationFreeCheck
{
    private static readonly SymbolDisplayFormat Display = SymbolDisplayFormat.MinimallyQualifiedFormat;

    private readonly CompilationAnalysisContext _context;
    private readonly INamedTypeSymbol _attribute;
    private readonly ConcurrentDictionary<IMethodSymbol, IReadOnlyList<AllocationFact>> _bodies;
    private readonly DiagnosticDescriptor _rule;
    private readonly HashSet<string> _reported = new(System.StringComparer.Ordinal);

    /// <summary>Initializes a new instance of the <see cref="AllocationFreeCheck"/> class.</summary>
    /// <param name="context">The compilation's end.</param>
    /// <param name="attribute">The attribute's type.</param>
    /// <param name="bodies">Every body's facts, by its method.</param>
    /// <param name="rule">The rule reported.</param>
    internal AllocationFreeCheck(CompilationAnalysisContext context, INamedTypeSymbol attribute, ConcurrentDictionary<IMethodSymbol, IReadOnlyList<AllocationFact>> bodies, DiagnosticDescriptor rule)
    {
        _context = context;
        _attribute = attribute;
        _bodies = bodies;
        _rule = rule;
    }

    /// <summary>The method a call or a body is known by: its definition, the implementation of a partial one.</summary>
    /// <param name="method">The method as called or declared.</param>
    /// <returns>The method it is known by.</returns>
    internal static IMethodSymbol Normalized(IMethodSymbol method)
    {
        IMethodSymbol definition = (method.ReducedFrom ?? method).OriginalDefinition;
        return definition.PartialImplementationPart ?? definition;
    }

    /// <summary>Checks every marked member, in source order so the same problem is always named from the same root.</summary>
    /// <param name="marked">The marked members.</param>
    internal void Report(IEnumerable<IMethodSymbol> marked)
    {
        foreach (IMethodSymbol root in marked.OrderBy(method => method.Locations.FirstOrDefault()?.SourceTree?.FilePath, System.StringComparer.Ordinal)
                     .ThenBy(method => method.Locations.FirstOrDefault()?.SourceSpan.Start ?? 0))
        {
            Check(root);
        }
    }

    // A member of our own with no body of its own: one the compiler makes (a default constructor, an auto-property's
    // accessor), or a native import whose arguments are passed as they are.
    private static bool HasNoBodyToRead(IMethodSymbol method)
    {
        if (method.IsImplicitlyDeclared)
        {
            return true;
        }

        if (method.IsExtern)
        {
            return method.Parameters.All(parameter => IsPassedAsIs(parameter.Type))
                && (method.ReturnsVoid || IsPassedAsIs(method.ReturnType));
        }

        return method.MethodKind is MethodKind.PropertyGet or MethodKind.PropertySet
            && method.DeclaringSyntaxReferences.All(reference => reference.GetSyntax() is AccessorDeclarationSyntax { Body: null, ExpressionBody: null });
    }

    // A native call's argument that is passed without marshalling: an unmanaged value or a pointer.
    private static bool IsPassedAsIs(ITypeSymbol type) => type.IsUnmanagedType || type is IPointerTypeSymbol or IFunctionPointerTypeSymbol;

    private void Check(IMethodSymbol root)
    {
        IMethodSymbol start = Normalized(root);
        var seen = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default) { start };
        var pending = new Stack<IMethodSymbol>();
        pending.Push(start);
        while (pending.Count > 0)
        {
            IMethodSymbol method = pending.Pop();
            if (!_bodies.TryGetValue(method, out IReadOnlyList<AllocationFact>? facts))
            {
                continue;
            }

            string where = SymbolEqualityComparer.Default.Equals(method, start) ? string.Empty : " in '" + method.ToDisplayString(Display) + "'";
            foreach (AllocationFact fact in facts)
            {
                if (fact.Allocation is { } allocation)
                {
                    Problem(root, fact.Location, allocation + where);
                }
                else if (Follow(fact, root, where) is { } next && seen.Add(next))
                {
                    pending.Push(next);
                }
            }
        }
    }

    // Judges one call: the method to read next, or null when the call needs no reading or was reported.
    private IMethodSymbol? Follow(AllocationFact fact, IMethodSymbol root, string where)
    {
        IMethodSymbol target = Normalized(fact.Target!);
        if (AllocationFreeAnalyzer.IsMarked(target, _attribute))
        {
            return null;
        }

        string called = "'" + target.ToDisplayString(Display) + "'";
        if (target.MethodKind == MethodKind.DelegateInvoke)
        {
            return Problem(root, fact.Location, "invokes a delegate, whose target is not known" + where);
        }

        bool ours = SymbolEqualityComparer.Default.Equals(target.ContainingAssembly, _context.Compilation.Assembly);
        if (!ours && AllocationFreeLibrary.Allows(target))
        {
            return null;
        }

        if (fact.Dispatched)
        {
            return Problem(root, fact.Location, "calls " + called + ", which is chosen at run time and not marked [AllocationFree]" + where);
        }

        if (!ours)
        {
            return Problem(root, fact.Location, "calls " + called + ", which is in another assembly, not marked [AllocationFree] and not on the list of library members that allocate nothing" + where);
        }

        if (_bodies.ContainsKey(target))
        {
            return target;
        }

        return HasNoBodyToRead(target) ? null : Problem(root, fact.Location, "calls " + called + ", whose body cannot be read" + where);
    }

    private IMethodSymbol? Problem(IMethodSymbol root, Location location, string what)
    {
        if (_reported.Add(location + what))
        {
            _context.ReportDiagnostic(Diagnostic.Create(_rule, location, root.ToDisplayString(Display), what));
        }

        return null;
    }
}
