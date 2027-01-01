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
/// registration fails loudly instead of checking less. A <c>T</c> that is a type parameter, of a method or of a type,
/// is checked where a concrete type is given for it: a generic method called with it, or a member of a generic type
/// constructed with it, through any depth of type parameters passed on (<see cref="LookupForwarders"/>), in this
/// assembly or, from the categories file's <c>forwards</c> lists the located-types pass writes, in another one. A
/// <c>T</c> that does not resolve cannot be named and is not checked. Test and analyzer assemblies, a compilation given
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
        description: "In a production assembly, every type asked of the lookup (ServiceLookup.Get, ServiceLookup.All, Resolver.Get, Resolver.All) is located by a Registrar.Shared, Registrar.Each or Registrar.Add call of a production binary on every OS the assembly ships on, or the call fails at run time on that OS. The OSes and their registrations come from the build's binary categories file; when the build could not read every registration of an OS, the report names the binaries it could not read. A type parameter, of a method or a type, is checked where a concrete type is given for it, in any assembly. Registrations count on an OS only when their binary's Register is reached from that OS's composition root. Test and analyzer assemblies, and Denice.Composition itself, are not checked.",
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

            var uses = new ConcurrentBag<Use>();
            MemberUseScanner.Register(startContext, (operationContext, member, _) =>
            {
                if (LookupForwarders.MayPass(member))
                {
                    uses.Add(new Use(operationContext.Operation.Syntax, member));
                }
            });
            startContext.RegisterCompilationEndAction(endContext => Report(endContext, uses.ToArray(), categories, assembly, rids));
        });
    }

    // Every type each use asks the lookup for, checked on every OS: a lookup's own T, and the concrete type argument a use
    // gives a forwarded type parameter (LookupForwarders), this assembly's or, from the categories file, another's.
    private static void Report(CompilationAnalysisContext context, Use[] uses, BinaryCategories categories, string assembly, ImmutableArray<string> rids)
    {
        HashSet<string> forwarded = LookupForwarders.Find(uses.Select(use => use.Member).ToList(), categories.Forwarded);
        var asks = uses
            .SelectMany(use => LookupForwarders.Passed(use.Member, forwarded)
                .Where(type => type is not ITypeParameterSymbol)
                .Select(asked => (Use: use, Asked: asked)))
            .ToList();

        // One report per place a type is given: a member used on a constructed generic type (new Holder<IFoo>().Value)
        // also uses its constructor there, so a use that contains another giving the same type is not reported again.
        foreach ((Use use, ITypeSymbol asked) in asks.Where(ask => !asks.Exists(inner =>
            !ReferenceEquals(inner.Use, ask.Use)
            && SymbolEqualityComparer.Default.Equals(inner.Asked, ask.Asked)
            && inner.Use.Syntax.SyntaxTree == ask.Use.Syntax.SyntaxTree
            && ask.Use.Syntax.Span.Contains(inner.Use.Syntax.Span)
            && ask.Use.Syntax.Span != inner.Use.Syntax.Span)))
        {
            string call = LookupMembers.LookedUpType(use.Member) is null ? Named(use.Member) : use.Syntax.ToString();
            Check(context, use.Syntax.GetLocation(), call, asked, categories, assembly, rids);
        }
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

    // A forwarder's use, named by its type and member with their type arguments (its arguments may be whole lambdas).
    private static string Named(ISymbol member)
    {
        string type = member.ContainingType is { } containing ? containing.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat) : string.Empty;
        string name = member is IMethodSymbol { MethodKind: MethodKind.Constructor } ? "new" : member.Name;
        string arguments = member is IMethodSymbol { IsGenericMethod: true } method
            ? $"<{string.Join(", ", method.TypeArguments.Select(argument => argument.ToDisplayString()))}>"
            : string.Empty;
        return $"{type}.{name}{arguments}";
    }

    // The OS the type is missing on, and, when the build could not read all its registrations, whose; the build log's
    // "Denice located types" lines say why.
    private static string Missing(BinaryCategories categories, string rid)
    {
        ImmutableArray<string> unread = categories.UnreadOn(rid);
        return unread.IsEmpty ? rid : $"{rid} (the build could not read every registration of {string.Join(", ", unread)})";
    }

    // One use of a lookup, or of a member that may pass a type on to it (LookupForwarders.MayPass).
    private sealed class Use
    {
        internal Use(SyntaxNode syntax, ISymbol member)
        {
            Syntax = syntax;
            Member = member;
        }

        internal SyntaxNode Syntax { get; }

        internal ISymbol Member { get; }
    }
}
