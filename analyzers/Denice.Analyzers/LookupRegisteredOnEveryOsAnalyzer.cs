// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// Reports a lookup — <c>ServiceLookup.Get&lt;T&gt;()</c>, <c>ServiceLookup.All&lt;T&gt;()</c>, or a factory's
/// <c>Resolver.Get&lt;T&gt;()</c> or <c>Resolver.All&lt;T&gt;()</c> (<see cref="LookupMembers.LookedUpType"/>), called or
/// captured — in a production assembly, when on any OS that assembly ships on no registration reached from that OS's
/// composition root locates <c>T</c>. Where the code runs and what each OS registers both come from the build's binary
/// categories file (<see cref="BinaryCategories"/>): the located-types pass loads every project once per target OS, reads
/// every registration (<see cref="LocatedRegistrations"/>), which <c>Register</c> calls which, and whose <c>Register</c>
/// <c>ServiceLookup.Start</c> is given; a binary's registrations count on an OS only when its <c>Register</c> is reached
/// from there, not merely because it ships. So every compilation, on any build machine, sees every OS's registrations,
/// which no one compilation can see on its own (a per-OS project compiles only into its own OS's build). When the pass
/// could not read every registration of an OS's binaries, the report names them, so a build that cannot see a
/// registration fails loudly instead of checking less. A <c>T</c> that is a type parameter of a method of this assembly
/// is checked where that method (or a method passing its own type parameter on to it, to any depth) is called with a
/// concrete type argument; a type parameter of a type, or of a method only called from other assemblies, and a
/// <c>T</c> that does not resolve, cannot be named and are not checked. Test and analyzer assemblies, a compilation given
/// no categories file, and the lookup's own assembly (Denice.Composition) are never reported.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class LookupRegisteredOnEveryOsAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0111";

    private const string Category = "Denice.Architecture";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "What the lookup is asked for is registered on every OS the code runs on",
        messageFormat: "'{0}' asks the lookup for '{1}', which no registration locates on {2}; {3} ships on {4}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "In a production assembly, every type asked of the lookup (ServiceLookup.Get, ServiceLookup.All, Resolver.Get, Resolver.All) is located by a Registrar.Shared, Registrar.Each or Registrar.Add call of a production binary on every OS the assembly ships on, or the call fails at run time on that OS. The OSes and their registrations come from the build's binary categories file; when the build could not read every registration of an OS, the report names the binaries it could not read. A type parameter of a method is checked where the method is called with a concrete type argument. Registrations count on an OS only when their binary's Register is reached from that OS's composition root. Test and analyzer assemblies, and Denice.Composition itself, are not checked.",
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
        context.RegisterCompilationStartAction(startContext =>
        {
            string? assembly = startContext.Compilation.AssemblyName;
            BinaryCategories categories = BinaryCategories.Read(startContext.Options, startContext.CancellationToken);
            if (assembly is null
                || string.Equals(assembly, ServiceType.LookupAssemblyName, StringComparison.Ordinal)
                || categories.CategoryOf(assembly) != BinaryCategory.Production
                || categories.RunsOn(assembly) is not { IsEmpty: false } rids)
            {
                return;
            }

            IAssemblySymbol own = startContext.Compilation.Assembly;
            var uses = new ConcurrentBag<Use>();
            MemberUseScanner.Register(startContext, (operationContext, member, _) =>
            {
                if (member is IMethodSymbol method
                    && (LookupMembers.LookedUpType(method) is not null
                        || (method.IsGenericMethod && SymbolEqualityComparer.Default.Equals(method.OriginalDefinition.ContainingAssembly, own))))
                {
                    uses.Add(new Use(operationContext.Operation.Syntax, method));
                }
            });
            startContext.RegisterCompilationEndAction(endContext => Report(endContext, uses.ToArray(), categories, assembly, rids));
        });
    }

    // Every type each use asks the lookup for, checked on every OS: a lookup's own T, and, for a call of a method that
    // passes one of its type parameters on to the lookup (a forwarder, found to a fixed point), the type argument it is
    // called with there. A type argument that is itself a type parameter makes its own method a forwarder.
    private static void Report(CompilationAnalysisContext context, Use[] uses, BinaryCategories categories, string assembly, ImmutableArray<string> rids)
    {
        Dictionary<IMethodSymbol, HashSet<int>> forwarders = Forwarders(uses);
        foreach (Use use in uses)
        {
            if (LookupMembers.LookedUpType(use.Method) is { } asked)
            {
                Check(context, use.Syntax.GetLocation(), use.Syntax.ToString(), asked, categories, assembly, rids);
            }
            else if (forwarders.TryGetValue(use.Method.OriginalDefinition, out HashSet<int>? ordinals))
            {
                foreach (int ordinal in ordinals.OrderBy(ordinal => ordinal))
                {
                    Check(context, use.Syntax.GetLocation(), Named(use.Method), use.Method.TypeArguments[ordinal], categories, assembly, rids);
                }
            }
        }
    }

    private static Dictionary<IMethodSymbol, HashSet<int>> Forwarders(Use[] uses)
    {
        var forwarders = new Dictionary<IMethodSymbol, HashSet<int>>(SymbolEqualityComparer.Default);
        bool changed = true;
        while (changed)
        {
            changed = false;
            List<ITypeParameterSymbol> passed = uses.SelectMany(use => Passed(use.Method, forwarders)).OfType<ITypeParameterSymbol>().ToList();
            foreach (ITypeParameterSymbol parameter in passed.Where(parameter => parameter.DeclaringMethod is not null))
            {
                IMethodSymbol declaring = parameter.DeclaringMethod!.OriginalDefinition;
                if (!forwarders.TryGetValue(declaring, out HashSet<int>? into))
                {
                    forwarders[declaring] = into = [];
                }

                changed |= into.Add(parameter.Ordinal);
            }
        }

        return forwarders;
    }

    // The types a call passes to the lookup: a lookup's own T, or the type arguments a forwarder passes on.
    private static List<ITypeSymbol> Passed(IMethodSymbol method, Dictionary<IMethodSymbol, HashSet<int>> forwarders)
    {
        if (LookupMembers.LookedUpType(method) is { } asked)
        {
            return [asked];
        }

        return forwarders.TryGetValue(method.OriginalDefinition, out HashSet<int>? ordinals)
            ? ordinals.Select(ordinal => method.TypeArguments[ordinal]).ToList()
            : [];
    }

    private static void Check(CompilationAnalysisContext context, Location location, string call, ITypeSymbol asked, BinaryCategories categories, string assembly, ImmutableArray<string> rids)
    {
        if (LocatedRegistrations.NameOf(asked, out _) is not { } name)
        {
            return;
        }

        string[] missing = rids.Where(rid => !categories.IsLocatedOn(rid, name)).Select(rid => Missing(categories, rid)).ToArray();
        if (missing.Length == 0)
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Rule, location, call, asked.ToDisplayString(), string.Join(", ", missing), assembly, string.Join(", ", rids)));
    }

    // A forwarder's call, named by its method and type arguments (its arguments may be whole lambdas).
    private static string Named(IMethodSymbol method) =>
        $"{method.ContainingType.Name}.{method.Name}<{string.Join(", ", method.TypeArguments.Select(argument => argument.ToDisplayString()))}>";

    // The OS the type is missing on, and, when the build could not read all its registrations, whose; the build log's
    // "Denice located types" lines say why.
    private static string Missing(BinaryCategories categories, string rid)
    {
        ImmutableArray<string> unread = categories.UnreadOn(rid);
        return unread.IsEmpty ? rid : $"{rid} (the build could not read every registration of {string.Join(", ", unread)})";
    }

    // One use of a lookup, or of a generic method of this assembly that may forward to it.
    private sealed class Use
    {
        internal Use(SyntaxNode syntax, IMethodSymbol method)
        {
            Syntax = syntax;
            Method = method;
        }

        internal SyntaxNode Syntax { get; }

        internal IMethodSymbol Method { get; }
    }
}
