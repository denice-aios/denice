// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// DN0118's check at the end of a compilation: from each marked member, every fact of everything it reaches is judged:
/// every method it calls in this assembly, the field initializers every constructor it calls runs, and the static
/// initialization (static field initializers and static constructor) of every type of this assembly whose members it
/// uses, which runs once, on first use, so it may run on the marked path itself. Each problem is reported once, where it
/// is, naming the marked member it was first reached from and where it is.
/// </summary>
internal sealed class AllocationFreeCheck
{
    private static readonly SymbolDisplayFormat Display = SymbolDisplayFormat.MinimallyQualifiedFormat;

    private readonly CompilationAnalysisContext _context;
    private readonly INamedTypeSymbol _attribute;
    private readonly AllocationBodies _bodies;
    private readonly DiagnosticDescriptor _rule;
    private readonly HashSet<string> _reported = new(System.StringComparer.Ordinal);

    /// <summary>Initializes a new instance of the <see cref="AllocationFreeCheck"/> class.</summary>
    /// <param name="context">The compilation's end.</param>
    /// <param name="attribute">The attribute's type.</param>
    /// <param name="bodies">What the compilation's bodies and initializers do.</param>
    /// <param name="rule">The rule reported.</param>
    internal AllocationFreeCheck(CompilationAnalysisContext context, INamedTypeSymbol attribute, AllocationBodies bodies, DiagnosticDescriptor rule)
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

    // A member of our own whose code DN0118 does not need to read: a constructor (its initializers are read with its type),
    // an auto-property's or a record's positional property's accessor, or a native import whose arguments are passed as
    // they are. Any other member the compiler makes (a record's ToString, PrintMembers, Equals, GetHashCode or operators)
    // cannot be read, so a call to it is reported.
    private static bool HasNoBodyToRead(IMethodSymbol method)
    {
        if (method.MethodKind == MethodKind.Constructor)
        {
            return true;
        }

        if (method.IsExtern)
        {
            return method.Parameters.All(parameter => IsPassedAsIs(parameter.Type))
                && (method.ReturnsVoid || IsPassedAsIs(method.ReturnType));
        }

        if (method.MethodKind is not (MethodKind.PropertyGet or MethodKind.PropertySet))
        {
            return false;
        }

        return method.IsImplicitlyDeclared
            ? method.AssociatedSymbol is IPropertySymbol { IsImplicitlyDeclared: true } or IPropertySymbol { DeclaringSyntaxReferences.Length: 0 } || IsPositional(method)
            : method.DeclaringSyntaxReferences.All(reference => reference.GetSyntax() is AccessorDeclarationSyntax { Body: null, ExpressionBody: null });
    }

    // A record's positional property's accessor: the compiler makes it as an auto-property's.
    private static bool IsPositional(IMethodSymbol method) =>
        method.AssociatedSymbol is IPropertySymbol property
        && property.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax() is ParameterSyntax);

    // A native call's argument that is passed without marshalling: an unmanaged value or a pointer.
    private static bool IsPassedAsIs(ITypeSymbol type) => type.IsUnmanagedType || type is IPointerTypeSymbol or IFunctionPointerTypeSymbol;

    private static string Name(ISymbol symbol) => "'" + symbol.ToDisplayString(Display) + "'";

    private void Check(IMethodSymbol root)
    {
        var walk = new Walk(Normalized(root));
        while (walk.Next() is { } unit)
        {
            foreach (AllocationFact fact in Facts(unit, walk))
            {
                if (fact.Allocation is { } allocation)
                {
                    Problem(root, fact.Location, allocation + unit.Where(walk.Start));
                }
                else if (fact.Touched is { } type && !IsOurs(type))
                {
                    if (!AllocationFreeLibrary.AllowsStatics(type))
                    {
                        Problem(root, fact.Location, "reads a static field of " + Name(type) + ", in another assembly, whose static initialization DN0118 cannot see and which is not on the list" + unit.Where(walk.Start));
                    }
                }
                else if (fact.Touched is { } ours)
                {
                    Uses(walk, ours);
                }
                else if (Follow(fact, root, unit.Where(walk.Start)) is { } next)
                {
                    walk.Add(Unit.Of(next));
                }
            }
        }
    }

    // What a unit does: a method's body (and for one of this assembly, the static initialization of its type, and for a
    // constructor, its type's field initializers), or a type's initializers and static constructor.
    private IEnumerable<AllocationFact> Facts(Unit unit, Walk walk)
    {
        if (unit.Method is { } method)
        {
            if (IsOurs(method))
            {
                Uses(walk, method.ContainingType);
                if (method.MethodKind == MethodKind.Constructor)
                {
                    walk.Add(Unit.Initializers(method.ContainingType.OriginalDefinition, isStatic: false));
                }
            }

            return _bodies.Methods.TryGetValue(method, out IReadOnlyList<AllocationFact>? facts) ? facts : [];
        }

        INamedTypeSymbol type = unit.Type!;
        ConcurrentDictionary<INamedTypeSymbol, ConcurrentQueue<AllocationFact>> kind = unit.IsStatic ? _bodies.StaticInitializers : _bodies.InstanceInitializers;
        IEnumerable<AllocationFact> initializers = kind.TryGetValue(type, out ConcurrentQueue<AllocationFact>? kept) ? kept : [];
        if (unit.IsStatic && type.StaticConstructors.FirstOrDefault() is { } cctor && _bodies.Methods.TryGetValue(Normalized(cctor), out IReadOnlyList<AllocationFact>? body))
        {
            initializers = initializers.Concat(body);
        }

        return initializers;
    }

    // A type of this assembly whose member a marked path uses: its static initialization may run there, on first use.
    private void Uses(Walk walk, INamedTypeSymbol type)
    {
        if (IsOurs(type))
        {
            walk.Add(Unit.Initializers(type.OriginalDefinition, isStatic: true));
        }
    }

    private bool IsOurs(ISymbol symbol) => SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, _context.Compilation.Assembly);

    // Judges one call: the method to read next, or null when the call needs no reading or was reported.
    private IMethodSymbol? Follow(AllocationFact fact, IMethodSymbol root, string where)
    {
        IMethodSymbol target = Normalized(fact.Target!);
        if (AllocationFreeAnalyzer.IsMarked(target, _attribute))
        {
            return null;
        }

        string called = Name(target);
        if (target.MethodKind == MethodKind.DelegateInvoke)
        {
            return Problem(root, fact.Location, "invokes a delegate, whose target is not known" + where);
        }

        bool ours = IsOurs(target);
        if (!ours && AllocationFreeLibrary.Allows(fact.Target!))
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

        if (_bodies.Methods.ContainsKey(target) || HasNoBodyToRead(target))
        {
            return target;
        }

        string why = target.IsImplicitlyDeclared ? ", which the compiler makes and DN0118 cannot read" : ", whose body cannot be read";
        return Problem(root, fact.Location, "calls " + called + why + where);
    }

    private IMethodSymbol? Problem(IMethodSymbol root, Location location, string what)
    {
        if (_reported.Add(location + what))
        {
            _context.ReportDiagnostic(Diagnostic.Create(_rule, location, root.ToDisplayString(Display), what));
        }

        return null;
    }

    // One thing to read: a method, or a type's static or instance initializers.
    private sealed class Unit
    {
        private Unit(IMethodSymbol? method, INamedTypeSymbol? type, bool isStatic)
        {
            Method = method;
            Type = type;
            IsStatic = isStatic;
        }

        internal IMethodSymbol? Method { get; }

        internal INamedTypeSymbol? Type { get; }

        internal bool IsStatic { get; }

        internal static Unit Of(IMethodSymbol method) => new(method, null, false);

        internal static Unit Initializers(INamedTypeSymbol type, bool isStatic) => new(null, type, isStatic);

        // Where a problem in it is, as the message says it after what was found.
        internal string Where(IMethodSymbol start)
        {
            if (Method is { } method)
            {
                return SymbolEqualityComparer.Default.Equals(method, start) ? string.Empty : " in " + Name(method);
            }

            string where = IsStatic ? " in the static initialization of " : " in the field initializers of ";
            return where + Name(Type!);
        }
    }

    // The units still to read from one marked member, each once.
    private sealed class Walk
    {
        private readonly Stack<Unit> _pending = new();
        private readonly HashSet<ISymbol> _methods = new(SymbolEqualityComparer.Default);
        private readonly HashSet<ISymbol> _statics = new(SymbolEqualityComparer.Default);
        private readonly HashSet<ISymbol> _instances = new(SymbolEqualityComparer.Default);

        internal Walk(IMethodSymbol start)
        {
            Start = start;
            Add(Unit.Of(start));
        }

        internal IMethodSymbol Start { get; }

        internal void Add(Unit unit)
        {
            HashSet<ISymbol> seen = unit.IsStatic ? _statics : _instances;
            bool fresh = unit.Method is { } method ? _methods.Add(method) : seen.Add(unit.Type!);
            if (fresh)
            {
                _pending.Push(unit);
            }
        }

        internal Unit? Next() => _pending.Count > 0 ? _pending.Pop() : null;
    }
}
