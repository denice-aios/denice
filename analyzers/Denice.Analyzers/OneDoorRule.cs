// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Denice.Analyzers;

/// <summary>
/// The shared body of a one-door rule: gate to the calling assembly, filter the use down to the guarded target, test
/// it against that rule's single permitted door, test the site where the gate requires it, and report naming EVERY
/// condition that failed. The three one-door rules — DN0040 (Engine into <c>Denice.Boundaries</c>), DN0023 (into
/// the core <c>Denice.CrossPlatform</c> assembly), and DN0029 (into a per-OS implementation assembly) — were the
/// same target-filter, door-test, report sequence spelled once each; that sequence lives here, and each rule supplies
/// only its descriptor and its own scope and door tests.
/// <para>
/// Two gates exist, and they are deliberately different. The <c>Denice.Boundaries</c> gate carries NO caller
/// constraint — the pre-existing behaviour, preserved exactly, so the door may be called from anywhere in that
/// assembly and nothing outside Engine is loosened. The <c>Denice.Engine</c> gate adds the caller constraint (the
/// door may be reached only from <c>Denice.Engine.Registration.Register</c>, matched by
/// <see cref="CompositionPoint.IsContainerFactoryMethod"/>) and adds TYPE-reference coverage through the two shared
/// lenses, <see cref="WrittenNameScanner"/> and <see cref="DeclaredTypeScanner"/>.
/// </para>
/// <para>
/// Every message is built the same way: <c>{0}</c> is the calling assembly and <c>{1}</c> is the list of conditions
/// that failed. Each rule's descriptor names its own door in the fixed text, so the failure list stays rule-neutral
/// and a reach that IS the door but sits outside <c>Register</c> reports that its site is wrong — never the falsehood
/// that a reach to the door is not the door.
/// </para>
/// </summary>
internal static class OneDoorRule
{
    private const string CallSiteFailure = "the call site is not " + CompositionPoint.ContainerFactoryDescription;

    private const string ReferenceSiteFailure =
        "the reference site is not " + CompositionPoint.ContainerFactoryDescription;

    private const string NotTheDoor = "' is not the permitted door";

    private const string FailureSeparator = "; and ";

    private const string MethodGroupFailure = "' is taken as a method group, which carries it past its permitted site";

    // The site requirement of the two gates that pin a door to Denice.Engine.Registration.Register, and of the gate that
    // places no requirement on the site.
    private static readonly SiteRequirement ContainerFactorySite = new(CompositionPoint.IsContainerFactoryMethod, CallSiteFailure);

    private static readonly SiteRequirement AnySite = new(_ => true, CallSiteFailure);

    /// <summary>
    /// Registers the single <c>Denice.Engine</c> CALL gate: a member use that reaches the guarded assembly is
    /// reported unless it is the door AND the call site is <c>Denice.Engine.Registration.Register</c>. This is
    /// DN0040's whole shape — it guards calls into <c>Denice.Boundaries</c> and adds no type-reference coverage,
    /// because Engine legitimately names Boundaries nowhere at all.
    /// </summary>
    /// <param name="context">The analysis context to register on.</param>
    /// <param name="rule">The descriptor to report.</param>
    /// <param name="isInScope">The rule's target filter — true when the used type belongs to the guarded assembly.</param>
    /// <param name="isDoorMember">The rule's door test for a used member.</param>
    internal static void RegisterEngineCallGate(
        AnalysisContext context,
        DiagnosticDescriptor rule,
        Func<INamedTypeSymbol, bool> isInScope,
        Func<ISymbol, INamedTypeSymbol, bool> isDoorMember)
    {
        context.RegisterCompilationStartAction(startContext => MemberUseScanner.RegisterForAssembly(
            startContext,
            EngineAssembly.Name,
            (operationContext, member, type) => InspectCall(
                operationContext, rule, member, type, isInScope, isDoorMember, ContainerFactorySite)));
    }

    /// <summary>
    /// Registers BOTH gates of a rule that guards one target assembly from two consumers: the unchanged
    /// <c>Denice.Boundaries</c> call gate, and the <c>Denice.Engine</c> gate with its caller constraint and its
    /// two type-reference lenses. This is the shape DN0023 and DN0029 share; they differ only in which assembly is the
    /// target and which type is the door.
    /// <para>
    /// The two gates take SEPARATE target filters, deliberately. The Boundaries gate keeps each rule's pre-existing
    /// filter untouched, so no expectation outside Engine moves. The Engine-facing registrations — the call gate and
    /// BOTH type-reference lenses — take the filter that also admits a same-named decoy squatting the guarded
    /// namespace from a foreign assembly, so such a decoy lands in scope and then FAILS the door test instead of
    /// falling out of scope and being silently accepted. All three Engine-facing registrations receive the same
    /// filter, because a decoy reached as a written or carried TYPE is the same spoof as one reached by a call.
    /// </para>
    /// </summary>
    /// <param name="context">The analysis context to register on.</param>
    /// <param name="rule">The descriptor to report.</param>
    /// <param name="isInScopeFromBoundaries">The rule's target filter for the unchanged <c>Denice.Boundaries</c>
    /// gate — true when a reached type belongs to the guarded assembly.</param>
    /// <param name="isInScopeFromEngine">The rule's target filter for every <c>Denice.Engine</c>-facing
    /// registration — true when a reached type belongs to the guarded assembly OR could pose as this rule's door from
    /// a foreign one.</param>
    /// <param name="isDoorMember">The rule's door test for a used member.</param>
    /// <param name="isDoorType">The rule's door test for a referenced type.</param>
    internal static void RegisterBoundariesAndEngineGates(
        AnalysisContext context,
        DiagnosticDescriptor rule,
        Func<INamedTypeSymbol, bool> isInScopeFromBoundaries,
        Func<INamedTypeSymbol, bool> isInScopeFromEngine,
        Func<ISymbol, INamedTypeSymbol, bool> isDoorMember,
        Func<INamedTypeSymbol, bool> isDoorType)
    {
        context.RegisterCompilationStartAction(startContext =>
        {
            string? callingAssembly = startContext.Compilation.AssemblyName;

            MemberUseScanner.RegisterForAssembly(
                startContext,
                BoundaryAssembly.Name,
                (operationContext, member, type) => InspectCall(
                    operationContext,
                    rule,
                    member,
                    type,
                    isInScopeFromBoundaries,
                    isDoorMember,
                    AnySite));

            MemberUseScanner.RegisterForAssembly(
                startContext,
                EngineAssembly.Name,
                (operationContext, member, type) => InspectCall(
                    operationContext,
                    rule,
                    member,
                    type,
                    isInScopeFromEngine,
                    isDoorMember,
                    ContainerFactorySite));

            WrittenNameScanner.RegisterForAssembly(
                startContext,
                EngineAssembly.Name,
                (nodeContext, symbol) => InspectWrittenName(nodeContext, rule, symbol, isInScopeFromEngine, isDoorType));

            DeclaredTypeScanner.RegisterForAssembly(
                startContext,
                EngineAssembly.Name,
                (declaredType, declaringSymbol, location) => TypeReferenceDiagnostic(
                    rule, location, callingAssembly, declaredType, declaringSymbol, isInScopeFromEngine, isDoorType));
        });
    }

    /// <summary>
    /// Registers a CALL gate for the calling assemblies <paramref name="isCallingAssembly"/> admits: a member use that
    /// reaches the guarded type is reported unless it is the door AND the call site satisfies
    /// <paramref name="isPermittedSite"/>. This is the shape of a door INSIDE the platform layer, such as the one door into
    /// the shared desktop run (DN0043), where the caller is a per-OS library rather than Denice.Engine or Denice.Boundaries.
    /// </summary>
    /// <param name="context">The analysis context to register on.</param>
    /// <param name="rule">The descriptor to report.</param>
    /// <param name="isCallingAssembly">Whether a compilation, by its assembly name, is guarded by the gate.</param>
    /// <param name="isInScope">The rule's target filter — true when the used type is guarded.</param>
    /// <param name="isDoorMember">The rule's door test for a used member.</param>
    /// <param name="isPermittedSite">The rule's site test for the symbol enclosing a call to the door.</param>
    /// <param name="siteFailure">The condition the message names when the site test fails.</param>
    internal static void RegisterCallGate(
        AnalysisContext context,
        DiagnosticDescriptor rule,
        Func<string?, bool> isCallingAssembly,
        Func<INamedTypeSymbol, bool> isInScope,
        Func<ISymbol, INamedTypeSymbol, bool> isDoorMember,
        Func<ISymbol?, bool> isPermittedSite,
        string siteFailure)
    {
        var site = new SiteRequirement(isPermittedSite, siteFailure);
        context.RegisterCompilationStartAction(startContext =>
        {
            if (!isCallingAssembly(startContext.Compilation.AssemblyName))
            {
                return;
            }

            MemberUseScanner.Register(
                startContext,
                (operationContext, member, type) => InspectCall(operationContext, rule, member, type, isInScope, isDoorMember, site));
        });
    }

    /// <summary>
    /// Registers a MEMBER gate for the calling assemblies <paramref name="isCallingAssembly"/> admits: each guarded member
    /// has its own permitted site, given by <paramref name="siteOf"/> (null for a member the gate does not guard). A use of
    /// a guarded member is reported when its innermost enclosing symbol fails that member's site, and always when it is a
    /// method-group reference, because a delegate made from the member can be invoked from any site. This is the shape of
    /// the start's final transition (DN0125), where several members of one assembly each have one permitted caller.
    /// </summary>
    /// <param name="context">The analysis context to register on.</param>
    /// <param name="rule">The descriptor to report.</param>
    /// <param name="isCallingAssembly">Whether a compilation, by its assembly name, is guarded by the gate.</param>
    /// <param name="siteOf">The permitted site of a used member and its declaring type, or null when it is not guarded.</param>
    internal static void RegisterMemberSiteGate(
        AnalysisContext context,
        DiagnosticDescriptor rule,
        Func<string?, bool> isCallingAssembly,
        Func<ISymbol, INamedTypeSymbol, SiteRequirement?> siteOf)
    {
        context.RegisterCompilationStartAction(startContext =>
        {
            if (!isCallingAssembly(startContext.Compilation.AssemblyName))
            {
                return;
            }

            MemberUseScanner.Register(
                startContext,
                (operationContext, member, type) => InspectGuardedMember(operationContext, rule, member, type, siteOf));
        });
    }

    // A use of a member with its own permitted site: a method group anywhere, or any other use outside that site.
    private static void InspectGuardedMember(
        OperationAnalysisContext context,
        DiagnosticDescriptor rule,
        ISymbol member,
        INamedTypeSymbol type,
        Func<ISymbol, INamedTypeSymbol, SiteRequirement?> siteOf)
    {
        SiteRequirement? site = siteOf(member, type);
        if (site is null)
        {
            return;
        }

        string? failure;
        if (context.Operation is IMethodReferenceOperation)
        {
            failure = "the member '" + MemberUseScanner.Describe(member, type) + MethodGroupFailure;
        }
        else
        {
            ISymbol? enclosing = SymbolResolution.EnclosingSymbol(
                context.Operation.SemanticModel,
                context.Operation.Syntax,
                context.ContainingSymbol,
                context.CancellationToken);
            failure = site.IsPermitted(enclosing) && (site.IsPermittedUse is null || site.IsPermittedUse(context.Operation))
                ? null
                : "the use of '" + MemberUseScanner.Describe(member, type) + "' is outside its site: " + site.Description;
        }

        if (failure is not null)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                rule, context.Operation.Syntax.GetLocation(), context.Compilation.AssemblyName, failure));
        }
    }

    // A member use: the target filter first — a use that does not reach the guarded assembly at all is not this rule's
    // business, so neither the door nor the site is considered for it.
    private static void InspectCall(
        OperationAnalysisContext context,
        DiagnosticDescriptor rule,
        ISymbol member,
        INamedTypeSymbol type,
        Func<INamedTypeSymbol, bool> isInScope,
        Func<ISymbol, INamedTypeSymbol, bool> isDoorMember,
        SiteRequirement site)
    {
        if (!isInScope(type))
        {
            return;
        }

        bool doorFailed = !isDoorMember(member, type);
        bool siteFailed = !site.IsPermitted(SymbolResolution.EnclosingSymbol(
            context.Operation.SemanticModel,
            context.Operation.Syntax,
            context.ContainingSymbol,
            context.CancellationToken));

        if (!doorFailed && !siteFailed)
        {
            return;
        }

        string subject = "the called member '" + MemberUseScanner.Describe(member, type) + NotTheDoor;
        context.ReportDiagnostic(Diagnostic.Create(
            rule,
            context.Operation.Syntax.GetLocation(),
            context.Compilation.AssemblyName,
            Failure(subject, doorFailed, siteFailed, site.Description)));
    }

    // A written name: only a TYPE reference is this half's business, because a member reach is already the call half's.
    private static void InspectWrittenName(
        SyntaxNodeAnalysisContext context,
        DiagnosticDescriptor rule,
        ISymbol symbol,
        Func<INamedTypeSymbol, bool> isInScope,
        Func<INamedTypeSymbol, bool> isDoorType)
    {
        if (symbol is not ITypeSymbol referenced)
        {
            return;
        }

        Diagnostic? diagnostic = TypeReferenceDiagnostic(
            rule,
            context.Node.GetLocation(),
            context.Compilation.AssemblyName,
            referenced,
            SymbolResolution.EnclosingSymbol(
                context.SemanticModel, context.Node, context.ContainingSymbol, context.CancellationToken),
            isInScope,
            isDoorType);

        if (diagnostic is not null)
        {
            context.ReportDiagnostic(diagnostic);
        }
    }

    // A TYPE reference — a type the source wrote out, or a type a declaration carries. It is reported unless every
    // guarded type it reaches is this rule's door type AND the reference sits directly inside
    // Denice.Engine.Registration.Register. The whole type tree is walked through the shared TypeTree owner, so a
    // guarded type nested inside a generic argument, an array element, or a pointer target is caught; the two walks
    // are separate so the message can tell "reaches a guarded type that is not the door" from "reaches the door from
    // the wrong site".
    private static Diagnostic? TypeReferenceDiagnostic(
        DiagnosticDescriptor rule,
        Location location,
        string? callingAssembly,
        ITypeSymbol? referenced,
        ISymbol? containingSymbol,
        Func<INamedTypeSymbol, bool> isInScope,
        Func<INamedTypeSymbol, bool> isDoorType)
    {
        bool reachesNonDoor = TypeTree.Any(referenced, reached => isInScope(reached) && !isDoorType(reached));
        bool reachesDoor = TypeTree.Any(referenced, reached => isInScope(reached) && isDoorType(reached));
        bool siteFailed = reachesDoor && !CompositionPoint.IsContainerFactoryMethod(containingSymbol);

        if (!reachesNonDoor && !siteFailed)
        {
            return null;
        }

        string subject = "the referenced type '" + TypeTree.Describe(referenced) + NotTheDoor;
        return Diagnostic.Create(
            rule, location, callingAssembly, Failure(subject, reachesNonDoor, siteFailed, ReferenceSiteFailure));
    }

    // Names every condition that failed, and only those: the subject alone when the door test failed, the site alone
    // when the reached symbol IS the door but the site is wrong, and both joined when both failed.
    private static string Failure(string subject, bool subjectFailed, bool siteFailed, string siteFailure)
    {
        if (subjectFailed && siteFailed)
        {
            return subject + FailureSeparator + siteFailure;
        }

        return subjectFailed ? subject : siteFailure;
    }

    /// <summary>
    /// Where a call to a gate's door may be made, and the condition a message names when it is made elsewhere.
    /// </summary>
    internal sealed class SiteRequirement
    {
        /// <summary>Initializes a new instance of the <see cref="SiteRequirement"/> class.</summary>
        /// <param name="isPermitted">The site test for the symbol enclosing a use.</param>
        /// <param name="description">The condition a message names when the site test fails.</param>
        internal SiteRequirement(Func<ISymbol?, bool> isPermitted, string description)
            : this(isPermitted, null, description)
        {
        }

        /// <summary>Initializes a new instance of the <see cref="SiteRequirement"/> class.</summary>
        /// <param name="isPermitted">The site test for the symbol enclosing a use.</param>
        /// <param name="isPermittedUse">
        /// The member-site gate's further test of the use itself, in its operation tree, or <see langword="null"/> for none.
        /// </param>
        /// <param name="description">The condition a message names when the site test fails.</param>
        internal SiteRequirement(Func<ISymbol?, bool> isPermitted, Func<IOperation, bool>? isPermittedUse, string description)
        {
            IsPermitted = isPermitted;
            IsPermittedUse = isPermittedUse;
            Description = description;
        }

        /// <summary>Gets the site test for the symbol enclosing a use.</summary>
        internal Func<ISymbol?, bool> IsPermitted { get; }

        /// <summary>
        /// Gets the member-site gate's further test of the use itself, such as the argument a lambda is passed as, or
        /// <see langword="null"/> for none.
        /// </summary>
        internal Func<IOperation, bool>? IsPermittedUse { get; }

        /// <summary>Gets the condition a message names when the site test fails.</summary>
        internal string Description { get; }
    }
}
