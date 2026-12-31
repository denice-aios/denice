// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// Reports a reach from a per-OS implementation library (<c>.MacOS</c>/<c>.Linux</c>/<c>.Windows</c>) into the shared
/// desktop run (<c>Denice.Desktop.DesktopRun</c>, in <c>Denice.Desktop</c>) that is not <c>DesktopRun.Create</c> called from
/// that library's <c>PlatformServices</c>. PlatformServices builds the OS's owners, then its desktop host, then the one
/// run over it (core-layering design §1), so the run is created in exactly one place per OS and nothing else in the
/// library drives it. The shared body is <see cref="OneDoorRule"/>; this rule supplies only its calling libraries, its
/// guarded type, its door and its site.
/// <para>
/// The same analyzer guards the start's final transition inside <c>Denice.Desktop</c> (DN0125, #335): the startup owner
/// is the only armer of the ordinary and degraded boundaries, the only constructor of the start's cue hit and the only
/// driver of the final animation plan and the mixer's warm-up, and the cue hit's mix is the only caller of the
/// boundary's commit. A method group of any of these is reported wherever it is taken.
/// </para>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DesktopRunOneDoorAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0043";

    /// <summary>
    /// The diagnostic identifier reported for a use of the start's final transition outside its owner (#335).
    /// </summary>
    public const string StartupTransitionDiagnosticId = "DN0125";

    private const string Category = "Denice.Architecture";

    private const string StartupNamespace = CrossPlatformBoundary.DesktopName + ".Startup";

    private const string AudioNamespace = CrossPlatformBoundary.DesktopName + ".Audio";

    private const string FramesNamespace = CrossPlatformBoundary.DesktopName + ".Frames";

    private const string CoordinatorName = "StartupCoordinator";

    private const string RunTypeName = "DesktopRun";

    private const string DoorMethodName = "Create";

    private const string SiteFailure = "the call site is not the per-OS " + CrossPlatformBoundary.RootName + ".PlatformServices";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "The shared desktop run is created only by DesktopRun.Create(), and only in PlatformServices",
        messageFormat: "Reach from '{0}' into the shared desktop run is permitted only through the one door DesktopRun.Create(), called from the per-OS PlatformServices: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A per-OS implementation library (.MacOS/.Linux/.Windows) reaches Denice.Desktop's run only as DesktopRun.Create(host), called from its PlatformServices, which builds the OS's owners, then its desktop host, then the run. Any other member of DesktopRun, or the door called from any other type, is reported.");

    private static readonly DiagnosticDescriptor StartupTransitionRule = new(
        id: StartupTransitionDiagnosticId,
        title: "Only StartupOwner drives the start's final transition, and only CueHit.MixInto commits it",
        messageFormat: "In '{0}', the start's final transition is driven only by StartupOwner and committed only by CueHit.MixInto: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "In Denice.Desktop, StartupCoordinator.ArmBoundary and ArmDegradedBoundary, the CueHit constructor, DesktopFrames.PlanFinish, WithdrawFinish and FinalAnimation, and MixerCore.BeginWarmUp are used only by StartupOwner; the Boundary constructor only by StartupCoordinator; and Boundary.TryCommit only by CueHit.MixInto itself, not a lambda or local function in it. A method group of any of them is reported wherever it is taken.");

    private static readonly ImmutableArray<DiagnosticDescriptor> SupportedRules = ImmutableArray.Create(Rule, StartupTransitionRule);

    private static readonly Func<string?, bool> IsDesktopAssembly =
        name => string.Equals(name, CrossPlatformBoundary.DesktopName, StringComparison.Ordinal);

    private static readonly OneDoorRule.SiteRequirement OwnerSite = new(
        site => IsDesktopType(site?.ContainingType, StartupNamespace, "StartupOwner"),
        "only StartupOwner arms the start's boundaries, constructs its cue hit and drives its final animation and warm-up");

    private static readonly OneDoorRule.SiteRequirement CoordinatorSite = new(
        site => IsDesktopType(site?.ContainingType, StartupNamespace, CoordinatorName),
        "only StartupCoordinator constructs a boundary, when the owner arms one");

    private static readonly OneDoorRule.SiteRequirement MixIntoSite = new(
        site => site is IMethodSymbol { MethodKind: MethodKind.Ordinary, Name: "MixInto" } method
            && IsDesktopType(method.ContainingType, AudioNamespace, "CueHit"),
        "only CueHit.MixInto itself commits the boundary, in the cycle that holds the hit's first frame");

    private static readonly Func<ISymbol, INamedTypeSymbol, OneDoorRule.SiteRequirement?> StartupTransitionSite = SiteOf;

    // Cached so no delegate is allocated per analyzed operation.
    private static readonly Func<string?, bool> IsCallingLibrary = CrossPlatformBoundary.IsOsLibrary;

    private static readonly Func<INamedTypeSymbol, bool> IsRunType =
        type => WellKnownType.IsInAssembly(type.OriginalDefinition, CrossPlatformBoundary.DesktopName, RunTypeName, CrossPlatformBoundary.DesktopName);

    private static readonly Func<ISymbol, INamedTypeSymbol, bool> IsDoorMember =
        (member, type) => member is IMethodSymbol { IsStatic: true } method
            && string.Equals(method.Name, DoorMethodName, StringComparison.Ordinal)
            && IsRunType(type);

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
        OneDoorRule.RegisterCallGate(context, Rule, IsCallingLibrary, IsRunType, IsDoorMember, IsPlatformServicesSite, SiteFailure);
        OneDoorRule.RegisterMemberSiteGate(context, StartupTransitionRule, IsDesktopAssembly, StartupTransitionSite);
    }

    // The permitted site of each guarded member of the start's final transition; null for every other member.
    private static OneDoorRule.SiteRequirement? SiteOf(ISymbol member, INamedTypeSymbol type)
    {
        bool constructor = member is IMethodSymbol { MethodKind: MethodKind.Constructor };
        if (IsDesktopType(type, StartupNamespace, "Boundary") && IsDesktopType(type.ContainingType, StartupNamespace, CoordinatorName))
        {
            if (constructor)
            {
                return CoordinatorSite;
            }

            return string.Equals(member.Name, "TryCommit", StringComparison.Ordinal) ? MixIntoSite : null;
        }

        if (IsDesktopType(type, StartupNamespace, CoordinatorName))
        {
            return member.Name is "ArmBoundary" or "ArmDegradedBoundary" ? OwnerSite : null;
        }

        if (IsDesktopType(type, AudioNamespace, "CueHit"))
        {
            return constructor ? OwnerSite : null;
        }

        if (IsDesktopType(type, FramesNamespace, "DesktopFrames"))
        {
            return member.Name is "PlanFinish" or "WithdrawFinish" or "FinalAnimation" ? OwnerSite : null;
        }

        return IsDesktopType(type, AudioNamespace, "MixerCore") && string.Equals(member.Name, "BeginWarmUp", StringComparison.Ordinal) ? OwnerSite : null;
    }

    // A type of Denice.Desktop by namespace and name, its generic definition included.
    private static bool IsDesktopType(INamedTypeSymbol? type, string containingNamespace, string name) =>
        type is not null && WellKnownType.IsInAssembly(type.OriginalDefinition, containingNamespace, name, CrossPlatformBoundary.DesktopName);

    // The site of a call to the door: a member of the per-OS PlatformServices, a lambda in one included.
    private static bool IsPlatformServicesSite(ISymbol? site) => PlatformFactory.IsFactoryType(site?.ContainingType);
}
