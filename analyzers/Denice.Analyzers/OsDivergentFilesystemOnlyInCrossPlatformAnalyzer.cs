// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Denice.Analyzers;

/// <summary>
/// Reports a raw OS-divergent filesystem call — one whose behavior differs by operating system — made anywhere but
/// the ONE per-OS class that owns OS-divergent behavior: a class implementing
/// <c>Denice.Abstractions.Contracts.IPlatformFileSystem</c> (the per-OS <c>PosixFileSystem</c>/<c>WindowsFileSystem</c>
/// implementations). There is no shared-helper carve-out (ag0101-one-owner-per-os): the shared helper
/// <c>Denice.CrossPlatform.PlatformFileSystemShared</c> is NOT exempt and must make zero raw divergent calls — its
/// divergent logic moves into the per-OS class. The owner is exempt only when compiled into one of the per-OS
/// implementation libraries (<c>Denice.CrossPlatform.MacOS</c>/<c>.Linux</c>/<c>.Windows</c>, or the shared
/// <c>Denice.CrossPlatform.Posix</c>), where <c>PosixFileSystem</c>/<c>WindowsFileSystem</c> live — NOT the core
/// <c>Denice.CrossPlatform</c> contract assembly, which holds <c>PlatformFileSystemShared</c>
/// (ag0101-one-owner-per-os): a class implementing <c>IPlatformFileSystem</c> in any other assembly, including the core
/// assembly, stays RED (the self-grant is blocked). The shared <c>PosixFileSystem</c>'s OS half — the class
/// implementing <c>Denice.CrossPlatform.Posix.IPosixVariant</c> — is part of the same owner, but only when compiled into
/// the macOS or Linux library (core-layering design, step 13). That covers the
/// STATIC Unix-mode members (<c>File.SetUnixFileMode</c>/<c>GetUnixFileMode</c>), the STATIC symlink members
/// (<c>File</c>/<c>Directory.CreateSymbolicLink</c>, <c>File</c>/<c>Directory.ResolveLinkTarget</c>), <c>Marshal</c>,
/// and filesystem or unclassified P/Invoke calls (including the native case-sensitivity query). Known desktop
/// graphics/media interop is separately confined by <see cref="DesktopNativeInterop"/> to the per-OS capability
/// namespaces and a fixed native-library list; it does not grant filesystem ownership. Wherever
/// <see cref="NativeOwnerRollout"/> enforces the native owner table (every assembly with no native code today), the
/// native half is instead the table's policy, <see cref="NativeOwnerRule"/>: each of the six native-use shapes is legal
/// only inside its library's owner class, in that owner's assembly; the per-OS assemblies switch over as their owners land. The NATIVE-interop half
/// — <c>Marshal</c> and a P/Invoke call site — is recognized through the one <see cref="NativeInteropUse"/> detector. DN0101's shared File/Directory owner
/// identity (<c>ContractInterfaces.PlatformFileSystem</c>, used by DN0020) is untouched. The interface owner is
/// resolved structurally (the enclosing type's implemented interfaces), paired with the platform-library assembly
/// gate; the raw call is a build error even in another class of the same platform library (including
/// <c>PlatformFileSystemShared</c>). Every other type reaches OS-divergent behavior through <c>IPlatformFileSystem</c>;
/// the OS-uniform filesystem members are DN0011's, not this rule's. The <c>FileInfo</c>/<c>DirectoryInfo</c>/
/// <c>FileSystemInfo</c> construction and their instance members (<c>LinkTarget</c>, <c>UnixFileMode</c>) are NO
/// LONGER this rule's: the <c>*Info</c> types are owned wholesale by the wrapper interfaces under DN0011
/// (fileinfo-abstraction-stays-in-ag0011). This is the member-level, OS-divergent counterpart of DN0011, and the
/// <c>0101</c> series is where further OS-divergent rules are added.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class OsDivergentFilesystemOnlyInCrossPlatformAnalyzer : DiagnosticAnalyzer
{
    /// <summary>
    /// The diagnostic identifier reported by this analyzer.
    /// </summary>
    public const string DiagnosticId = "DN0101";

    private const string Category = "Denice.Architecture";

    // The owning interface whose implementing class is the only place a raw OS-divergent filesystem call is allowed
    // (one-owner-class-per-primitive, ag0101-one-owner-per-os — no shared-helper carve-out). Matched structurally by
    // full name against the enclosing type's implemented interfaces, never by a class-name literal. The identity is
    // spelled once in ContractInterfaces because DN0020 shares it for the Path.DirectorySeparatorChar owner exemption.
    private static readonly ImmutableArray<(string Namespace, string Name)> OwningInterfaces =
        ContractInterfaces.PlatformFileSystem;

    // The OS half of the shared POSIX file system owner: the IPosixVariant implementer in the macOS or Linux library
    // (core-layering design, step 13). Matched structurally like the interface above, and gated on its own two assemblies.
    private static readonly ImmutableArray<(string Namespace, string Name)> PosixVariantInterfaces =
        ImmutableArray.Create((CrossPlatformBoundary.PosixName, CrossPlatformBoundary.PosixVariantName));

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "OS-divergent filesystem calls must live only in the per-OS class implementing IPlatformFileSystem",
        messageFormat: "OS-divergent filesystem call '{0}' is outside the one per-OS class implementing IPlatformFileSystem; reach OS-divergent behavior through IPlatformFileSystem",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "An OS-divergent filesystem call — a Unix-mode or symlink member, Marshal, or a native P/Invoke call site — is allowed only in the one per-OS class that implements Denice.Abstractions.Contracts.IPlatformFileSystem, compiled into one of the per-OS implementation libraries (Denice.CrossPlatform.MacOS/.Linux/.Windows, or the shared Denice.CrossPlatform.Posix), or in its OS half, the class implementing Denice.CrossPlatform.Posix.IPosixVariant in the macOS or Linux library — not the core Denice.CrossPlatform contract assembly, not merely somewhere in a platform assembly, and NOT in the shared helper PlatformFileSystemShared (ag0101-one-owner-per-os), which must make zero raw divergent calls. The one per-OS class that implements Denice.Abstractions.Contracts.IPlatformSystem, under the same assembly gate, owns its own native calls (P/Invoke and Marshal) for system information, and nothing else. Every other type reaches OS-divergent behavior through IPlatformFileSystem or IPlatformSystem; the OS-uniform filesystem members are governed by DN0011.");

    // The native owner table's diagnostic (core-layering design §2), reported under the same id wherever
    // NativeOwnerRollout enforces the table in place of DesktopNativeInterop.
    private static readonly DiagnosticDescriptor NativeOwnerDescriptor = new(
        id: DiagnosticId,
        title: "Native code must live only in its library's owner class",
        messageFormat: "Native use '{0}' is outside {1}; each native library has one owner interface in one assembly, and only that owner class may use it",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Each native library (or, for an umbrella OS library, each symbol family) maps to one owner interface in one assembly in the native owner table, and only the class implementing that interface, compiled into that assembly, may use it. Six shapes are confined: a P/Invoke declaration or call (to the owner of its library and entry point), a Marshal member, any NativeLibrary member (a Load must name the owner's own library as a constant unless the owner's row loads a packaged library), a function-pointer invocation, the address of an [UnmanagedCallersOnly] method, and a ComWrappers creation (each inside a native owner class).");

    private static readonly ImmutableArray<DiagnosticDescriptor> SupportedRules = ImmutableArray.Create(Rule, NativeOwnerDescriptor);

    private readonly NativeOwnerRule nativeOwners;

    /// <summary>Initializes a new instance of the <see cref="OsDivergentFilesystemOnlyInCrossPlatformAnalyzer"/> class
    /// over the production native owner table.</summary>
    public OsDivergentFilesystemOnlyInCrossPlatformAnalyzer()
        : this(NativeOwners.Table)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="OsDivergentFilesystemOnlyInCrossPlatformAnalyzer"/> class
    /// over <paramref name="table"/>, so the native owner policy can be exercised against a fixture table.</summary>
    /// <param name="table">The native owner table.</param>
    internal OsDivergentFilesystemOnlyInCrossPlatformAnalyzer(NativeOwnerTable table)
    {
        nativeOwners = new NativeOwnerRule(table, NativeOwnerDescriptor);
    }

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => SupportedRules;

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        // Generated code is analyzed only so the native owner table sees a [LibraryImport] declaration, whose partial
        // method the generator marks as generated; every operation callback skips generated code itself, exactly as
        // GeneratedCodeAnalysisFlags.None did.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(OnCompilationStart);
    }

    private static void Inspect(OperationAnalysisContext context, ISymbol member, INamedTypeSymbol type)
    {
        // The one per-OS class implementing IPlatformFileSystem (resolved structurally) is exempt for EVERY
        // OS-divergent call it makes — the native-interop half AND the File/Directory-divergent members
        // (one-owner-class-per-primitive, ag0101-one-owner-per-os). There is no shared-helper carve-out —
        // PlatformFileSystemShared is NOT exempt — so a raw divergent call anywhere else, including a sibling class in
        // the same platform assembly, is RED.
        if (context.IsGeneratedCode || IsFilesystemOwnerClass(context))
        {
            return;
        }

        // The NATIVE-interop family — a P/Invoke call site or a Marshal use — recognized through the one
        // NativeInteropUse detector. It is the raw syscall site (DN0008 catches only the
        // declaration; this confines the native case-sensitivity query too) plus any Marshal use. Banned outside the
        // filesystem owner, except bounded desktop media interop recognized independently below.
        if (NativeInteropUse.IsNativeUse(member, type) && !DesktopNativeInterop.IsAllowed(context, member, type) && !IsSystemOwnerClass(context))
        {
            Report(context, member, type);
            return;
        }

        ReportDivergentMember(context, member, type);
    }

    // The File/Directory half alone, for a compilation where the native owner table governs every native use.
    private static void InspectDivergentMember(OperationAnalysisContext context, ISymbol member, INamedTypeSymbol type)
    {
        if (context.IsGeneratedCode || IsFilesystemOwnerClass(context))
        {
            return;
        }

        ReportDivergentMember(context, member, type);
    }

    private static void ReportDivergentMember(OperationAnalysisContext context, ISymbol member, INamedTypeSymbol type)
    {
        // The OS-divergent STATIC symlink and Unix-mode members on File/Directory (CreateSymbolicLink,
        // ResolveLinkTarget, Get/SetUnixFileMode). This ban is FILESYSTEM-owner-only. The *Info construction and the *Info instance members (LinkTarget, UnixFileMode) are no longer this
        // rule's: they are owned wholesale by the wrapper interfaces under DN0011 (fileinfo-abstraction-stays-in-ag0011).
        if (WellKnownType.IsAnyOf(type, FilesystemMembers.FileAndDirectory)
            && FilesystemMembers.IsOsDivergentMember(member))
        {
            Report(context, member, type);
        }
    }

    private static bool IsFilesystemOwnerClass(OperationAnalysisContext context)
    {
        // The conjunction (owners-live-at-lowest-consumer): the operation is exempt only when it compiles into one of
        // the per-OS implementation libraries (Denice.CrossPlatform.MacOS/.Linux/.Windows/.Posix) AND the enclosing
        // type implements IPlatformFileSystem (the PosixFileSystem/WindowsFileSystem), or when it compiles into the
        // macOS or Linux library AND the enclosing type implements IPosixVariant (the shared PosixFileSystem's OS half).
        // Requiring both halves blocks the self-grant: a class implementing either interface in any other assembly —
        // including the core Denice.CrossPlatform contract assembly that holds PlatformFileSystemShared — is not exempt.
        // There is no shared-helper additional owner (ag0101-one-owner-per-os).
        return OwnerClass.IsOwner(context, OwningInterfaces, CrossPlatformBoundary.IsAnyPerOsImplementationLibrary)
            || OwnerClass.IsOwner(context, PosixVariantInterfaces, CrossPlatformBoundary.IsPosixVariantLibrary);
    }

    private static bool IsSystemOwnerClass(OperationAnalysisContext context)
    {
        // The per-OS class implementing IPlatformSystem owns its own native system calls (the machine-model read), under
        // the same conjunction as the filesystem owner: compiled into a per-OS implementation library AND implementing the
        // interface. It owns only the native-interop half; the File/Directory-divergent members stay the filesystem owner's.
        return OwnerClass.IsOwner(context, ContractInterfaces.PlatformSystem, CrossPlatformBoundary.IsAnyPerOsImplementationLibrary);
    }

    private static void Report(OperationAnalysisContext context, ISymbol member, INamedTypeSymbol type)
    {
        context.ReportDiagnostic(Diagnostic.Create(
            Rule, context.Operation.Syntax.GetLocation(), MemberUseScanner.Describe(member, type)));
    }

    private void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        // Where the native owner table is enforced, it governs every native use and this rule keeps only its
        // File/Directory half; elsewhere the native half stays the filesystem owner plus DesktopNativeInterop.
        if (NativeOwnerRollout.IsEnforcedIn(context.Compilation))
        {
            MemberUseScanner.Register(context, InspectDivergentMember);
            nativeOwners.Register(context);
            return;
        }

        MemberUseScanner.Register(context, Inspect);
    }
}
