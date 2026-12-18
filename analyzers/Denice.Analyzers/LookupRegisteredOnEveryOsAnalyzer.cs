// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// Reports a lookup — <c>ServiceLookup.Get&lt;T&gt;()</c>, <c>ServiceLookup.All&lt;T&gt;()</c>, or a factory's
/// <c>Resolver.Get&lt;T&gt;()</c> or <c>Resolver.All&lt;T&gt;()</c> (<see cref="LookupMembers.LookedUpType"/>), called or
/// captured — in a production assembly, when on any OS that assembly ships on no registration locates <c>T</c>. Where the
/// code runs and what each OS registers both come from the build's binary categories file (<see cref="BinaryCategories"/>):
/// the located-types pass loads every project once per target OS and reads every registration
/// (<see cref="LocatedRegistrations"/>), and the categories pass works out each OS's shipped closure, so every compilation,
/// on any build machine, sees every OS's registrations, which no one compilation can see on its own (a per-OS project
/// compiles only into its own OS's build). When the pass could not read every registration of an OS's binaries, the
/// report names them, so a build that cannot see a registration fails loudly instead of checking less. A <c>T</c> that is
/// a type parameter or does not resolve cannot be named and is not checked; test and analyzer assemblies, a compilation given no categories file, and the lookup's own assembly
/// (Denice.Composition) are never reported.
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
        description: "In a production assembly, every type asked of the lookup (ServiceLookup.Get, ServiceLookup.All, Resolver.Get, Resolver.All) is located by a Registrar.Shared, Registrar.Each or Registrar.Add call of a production binary on every OS the assembly ships on, or the call fails at run time on that OS. The OSes and their registrations come from the build's binary categories file; when the build could not read every registration of an OS, the report names the binaries it could not read. A type parameter is not checked. Test and analyzer assemblies, and Denice.Composition itself, are not checked.");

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

            MemberUseScanner.Register(startContext, (operationContext, member, _) => Inspect(operationContext, member, categories, assembly, rids));
        });
    }

    private static void Inspect(OperationAnalysisContext context, ISymbol member, BinaryCategories categories, string assembly, ImmutableArray<string> rids)
    {
        if (LookupMembers.LookedUpType(member) is not { } asked
            || LocatedRegistrations.NameOf(asked, out _) is not { } name)
        {
            return;
        }

        string[] missing = rids.Where(rid => !categories.IsLocatedOn(rid, name)).Select(rid => Missing(categories, rid)).ToArray();
        if (missing.Length == 0)
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            Rule,
            context.Operation.Syntax.GetLocation(),
            context.Operation.Syntax.ToString(),
            asked.ToDisplayString(),
            string.Join(", ", missing),
            assembly,
            string.Join(", ", rids)));
    }

    // The OS the type is missing on, and, when the build could not read all its registrations, whose; the build log's
    // "Denice located types" lines say why.
    private static string Missing(BinaryCategories categories, string rid)
    {
        ImmutableArray<string> unread = categories.UnreadOn(rid);
        return unread.IsEmpty ? rid : $"{rid} (the build could not read every registration of {string.Join(", ", unread)})";
    }
}
