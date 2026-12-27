// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// Identifies the per-OS platform implementation libraries — the <c>Denice.CrossPlatform</c> assembly, its
/// <c>.MacOS</c>/<c>.Linux</c>/<c>.Windows</c> siblings, and the shared <c>.Posix</c> implementation that macOS and Linux
/// both reference — which are the only place native interop and platform-specific code are allowed to live. Every
/// other assembly is OS-agnostic and must stay free of both.
/// </summary>
internal static class CrossPlatformBoundary
{
    /// <summary>
    /// The root name shared by the platform libraries and the platform namespace — <c>Denice.CrossPlatform</c>.
    /// The single owner of this value; the factory analyzer references it so a rename touches one place.
    /// </summary>
    internal const string RootName = "Denice.CrossPlatform";

    /// <summary>The exact assembly name of the macOS per-OS implementation library — <c>Denice.CrossPlatform.MacOS</c>.
    /// The single owner of this name so the <c>.MacOS</c> suffix is spelled once (LESSON 1, DRY).</summary>
    internal const string MacOsName = RootName + ".MacOS";

    /// <summary>The exact assembly name of the Linux per-OS implementation library — <c>Denice.CrossPlatform.Linux</c>.
    /// The single owner of this name so the <c>.Linux</c> suffix is spelled once (LESSON 1, DRY).</summary>
    internal const string LinuxName = RootName + ".Linux";

    /// <summary>The exact assembly name of the Windows per-OS implementation library — <c>Denice.CrossPlatform.Windows</c>.
    /// The single owner of this name so the <c>.Windows</c> suffix is spelled once (LESSON 1, DRY).</summary>
    internal const string WindowsName = RootName + ".Windows";

    /// <summary>The exact assembly name of the shared desktop core — <c>Denice.Desktop</c> — that each per-OS library
    /// references: the one desktop run, its frames, recording pipeline, browser mixer and CEF browser. Spelled once here.</summary>
    internal const string DesktopName = "Denice.Desktop";

    /// <summary>The exact assembly name of the shared POSIX implementation library — <c>Denice.CrossPlatform.Posix</c> —
    /// which holds the one <c>PosixFileSystem</c> the macOS and Linux libraries both reference (core-layering design,
    /// step 13). It is also the namespace of <c>IPosixVariant</c>. Spelled once here.</summary>
    internal const string PosixName = RootName + ".Posix";

    /// <summary>The simple name of the strategy interface each POSIX per-OS library implements for the shared
    /// <c>PosixFileSystem</c> — <c>IPosixVariant</c>, declared in the <see cref="PosixName"/> namespace.</summary>
    internal const string PosixVariantName = "IPosixVariant";

    /// <summary>The suffix of a per-OS hardware namespace — <c>Denice.CrossPlatform.&lt;OS&gt;.Native.Hardware</c>, inside the OS's
    /// <c>.Native</c> assembly — where that OS's GPU, GPU-window and video-encode owners live (DN0104). Spelled once
    /// here.</summary>
    internal const string HardwareSuffix = ".Hardware";

    /// <summary>The suffix of a <c>*.Native</c> assembly — the only kind of assembly where unsafe code may live, and only
    /// inside a native owner class the <see cref="NativeOwners"/> table names (DN0105). Spelled once here.</summary>
    internal const string NativeSuffix = ".Native";

    /// <summary>The exact assembly name of the macOS native-owner assembly — <c>Denice.CrossPlatform.MacOS.Native</c>: the
    /// Objective-C runtime, Core Foundation and native-buffer owners and the GPU, GPU-window and video-encode owners, the
    /// only macOS home of GPU/media native code (DN0104) and of unsafe code (DN0105).</summary>
    internal const string MacOsNativeName = MacOsName + NativeSuffix;

    /// <summary>The exact assembly name of the Windows native-owner assembly — <c>Denice.CrossPlatform.Windows.Native</c>: the
    /// Win32 window owner (user32, shcore) and the GPU, graphics and video-encode owners, the only Windows home of GPU/media
    /// native code (DN0104) and of unsafe code (DN0105).</summary>
    internal const string WindowsNativeName = WindowsName + NativeSuffix;

    /// <summary>The exact assembly name of the Linux native-owner assembly — <c>Denice.CrossPlatform.Linux.Native</c>: the
    /// X11 display, PulseAudio client and ALSA PCM owners and the EGL/GLES, CUDA and GStreamer owners, the only Linux home
    /// of GPU/media native code (DN0104) and of unsafe code (DN0105).</summary>
    internal const string LinuxNativeName = LinuxName + NativeSuffix;

    /// <summary>The exact assembly name of the shared POSIX native-owner assembly — <c>Denice.CrossPlatform.Posix.Native</c>:
    /// the libc file calls the shared <c>PosixFileSystem</c> makes on macOS and Linux (rename, open, flock), the native half
    /// of <see cref="PosixName"/>.</summary>
    internal const string PosixNativeName = PosixName + NativeSuffix;

    /// <summary>The exact assembly name of the shared desktop core's native-owner assembly — <c>Denice.Desktop.Native</c>:
    /// the CEF library's owner (the libcef load and the memory CEF lends its render and audio handlers), the native half of
    /// <see cref="DesktopName"/>, the same on every OS. It is also the owner's namespace.</summary>
    internal const string DesktopNativeName = DesktopName + NativeSuffix;

    /// <summary>The namespace of the macOS hardware code — <c>Denice.CrossPlatform.MacOS.Native.Hardware</c>, a child of the
    /// native namespace.</summary>
    internal const string MacOsHardwareNamespace = MacOsNativeName + HardwareSuffix;

    /// <summary>The namespace of the Linux hardware code — <c>Denice.CrossPlatform.Linux.Native.Hardware</c>, a child of the
    /// native namespace.</summary>
    internal const string LinuxHardwareNamespace = LinuxNativeName + HardwareSuffix;

    /// <summary>The namespace of the Windows hardware code — <c>Denice.CrossPlatform.Windows.Native.Hardware</c>, a child of
    /// the native namespace.</summary>
    internal const string WindowsHardwareNamespace = WindowsNativeName + HardwareSuffix;

    /// <summary>
    /// The cached <c>Compilation</c>-level gate for the three per-OS implementation libraries — the single adapter
    /// that pulls a compilation's assembly name and calls <see cref="IsPerOsImplementationAssembly"/>. Owned here,
    /// next to the string check it wraps, so the per-OS-owner rule that uses it as an
    /// <see cref="OwnerClass.IsOwner"/> assembly gate — DN0101 (OsDivergentFilesystemOnlyInCrossPlatformAnalyzer, the
    /// OS-divergent filesystem owner) — does not re-wrap the call, mirroring the caching pattern
    /// <see cref="OwnerClass.InAssembly"/> establishes. Cached in a static field so no delegate is allocated per
    /// analyzed operation.
    /// </summary>
    internal static readonly Func<Compilation, bool> IsAnyPerOsImplementationLibrary =
        compilation => IsPerOsImplementationAssembly(compilation.AssemblyName);

    /// <summary>
    /// The cached <c>Compilation</c>-level gate for the two POSIX per-OS libraries — <c>.MacOS</c> and <c>.Linux</c> —
    /// the only assemblies where an <c>IPosixVariant</c> implementer is the macOS or Linux half of the file system's
    /// native owner (DN0101). Not the shared <c>.Posix</c> library itself, and not Windows.
    /// </summary>
    internal static readonly Func<Compilation, bool> IsPosixVariantLibrary =
        compilation => compilation.AssemblyName is MacOsName or LinuxName;

    /// <summary>
    /// The exact assembly names of the per-OS implementation libraries themselves — <c>.MacOS</c>, <c>.Linux</c>,
    /// <c>.Windows</c> and the shared <c>.Posix</c> implementation macOS and Linux reference — without the per-OS
    /// <c>.Native</c> assemblies.
    /// </summary>
    private static readonly ImmutableHashSet<string> OsLibraryNames = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        MacOsName,
        LinuxName,
        WindowsName,
        PosixName);

    /// <summary>
    /// The exact assembly names of the per-OS <c>.Native</c> assemblies (the native owners, among them the GPU, GPU-window
    /// and video-encode owners, DN0104; with the shared ones, the only home of unsafe code, DN0105). Each is part of its OS's
    /// implementation, so DN0008 and DN0037 treat it as a per-OS platform assembly; what native code it may hold is the
    /// native owner table's decision, not an inherited list.
    /// </summary>
    private static readonly ImmutableHashSet<string> OwnerAssemblyNames = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        MacOsNativeName,
        WindowsNativeName,
        LinuxNativeName);

    /// <summary>
    /// The exact assembly names of the shared <c>.Native</c> assemblies — the native halves of code that compiles for more
    /// than one OS: <see cref="PosixNativeName"/> (macOS and Linux) and <see cref="DesktopNativeName"/> (every OS). DN0008
    /// lets them declare the native calls their owners make, but they are NOT per-OS: they keep the cross-platform rules,
    /// so DN0009 bans OS branching in them as in any OS-agnostic assembly, and they are no IPlatformFileSystem owner's
    /// assembly (DN0101, DN0020). DN0029 still reports every reach into them from Boundaries or Engine, as into a per-OS
    /// <c>.Native</c> assembly, since they have no PlatformServices door. This is the one place that tells a shared
    /// <c>.Native</c> assembly from a per-OS one.
    /// </summary>
    private static readonly ImmutableHashSet<string> SharedNativeAssemblyNames = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        PosixNativeName,
        DesktopNativeName);

    /// <summary>
    /// The exact assembly names of the platform libraries where native interop is permitted (DN0008): the
    /// <c>Denice.CrossPlatform</c> contract assembly, its per-OS <c>.MacOS</c>, <c>.Linux</c>, and <c>.Windows</c>
    /// implementations, the shared <c>.Posix</c> implementation, each OS's <c>.Native</c> assembly and the shared
    /// <c>.Native</c> ones. Platform-specific code (OS branching) is permitted in all of them except the shared <c>.Native</c>
    /// ones, where DN0009 bans it (<see cref="IsSharedNativeAssembly"/>). The set is matched exactly — a sibling such as
    /// <c>Denice.CrossPlatform.Tests</c> is deliberately NOT a member and stays subject to the rules.
    /// </summary>
    private static readonly ImmutableHashSet<string> PlatformAssemblyNames = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        RootName).Union(OsLibraryNames).Union(OwnerAssemblyNames).Union(SharedNativeAssemblyNames);

    /// <summary>
    /// The exact assembly names of the per-OS implementation libraries — <c>.MacOS</c>, <c>.Linux</c>, and
    /// <c>.Windows</c>, each with its <c>.Native</c> assembly, and the shared <c>.Posix</c>
    /// implementation macOS and Linux reference — WITHOUT the core <c>Denice.CrossPlatform</c> contract assembly. A
    /// native-owner assembly has no <c>PlatformServices</c>, so DN0029 bans every reach into it. DN0029 uses this to gate
    /// a call from <c>Denice.Boundaries</c> into a per-OS assembly (allowed only as <c>PlatformServices.Register</c>),
    /// which is a different door from DN0023's call into the core assembly; DN0101 and DN0020 use it as the
    /// <c>IPlatformFileSystem</c> owner's assembly gate, which is where the shared <c>PosixFileSystem</c> lives. Derived from
    /// <see cref="PlatformAssemblyNames"/> by removing the core assembly and the shared <c>.Native</c> assemblies, which are
    /// not per-OS, so the per-OS suffixes are spelled once.
    /// </summary>
    private static readonly ImmutableHashSet<string> PerOsImplementationAssemblyNames =
        PlatformAssemblyNames.Remove(RootName).Except(SharedNativeAssemblyNames);

    /// <summary>
    /// Gets a value indicating whether <paramref name="compilation"/> is one of the <c>Denice.CrossPlatform</c>
    /// platform implementation libraries, where native interop and platform-specific code are permitted. The match is
    /// exact: only the contract assembly, its three per-OS siblings and the shared POSIX implementation qualify; any
    /// other assembly (including <c>Denice.CrossPlatform.Tests</c>) does not.
    /// </summary>
    /// <param name="compilation">The compilation under analysis.</param>
    /// <returns><see langword="true"/> when the assembly is exactly one of the <c>Denice.CrossPlatform</c> platform
    /// libraries; otherwise <see langword="false"/>.</returns>
    internal static bool IsCrossPlatformLibrary(Compilation compilation)
    {
        string? assemblyName = compilation.AssemblyName;
        return assemblyName is not null && PlatformAssemblyNames.Contains(assemblyName);
    }

    /// <summary>
    /// Gets a value indicating whether <paramref name="assemblyName"/> is one of the per-OS implementation libraries
    /// (<c>.MacOS</c>/<c>.Linux</c>/<c>.Windows</c>, or the shared <c>.Posix</c>), excluding the core
    /// <c>Denice.CrossPlatform</c> contract assembly. DN0029 uses this to identify a call from Boundaries into a per-OS
    /// assembly.
    /// </summary>
    /// <param name="assemblyName">The assembly name to test.</param>
    /// <returns><see langword="true"/> when the assembly is a per-OS implementation library.</returns>
    internal static bool IsPerOsImplementationAssembly(string? assemblyName)
    {
        return assemblyName is not null && PerOsImplementationAssemblyNames.Contains(assemblyName);
    }

    /// <summary>
    /// Gets a value indicating whether <paramref name="assemblyName"/> is one of the per-OS implementation libraries
    /// themselves (<c>.MacOS</c>/<c>.Linux</c>/<c>.Windows</c>, or the shared <c>.Posix</c>), excluding the per-OS
    /// <c>.Native</c> assemblies.
    /// </summary>
    /// <param name="assemblyName">The assembly name to test.</param>
    /// <returns><see langword="true"/> when the assembly is exactly one of the per-OS libraries or the shared POSIX one.</returns>
    internal static bool IsOsLibrary(string? assemblyName) =>
        assemblyName is not null && OsLibraryNames.Contains(assemblyName);

    /// <summary>
    /// Gets a value indicating whether <paramref name="assemblyName"/> is a shared <c>.Native</c> assembly
    /// (<see cref="SharedNativeAssemblyNames"/>): a platform assembly for its native calls, but OS-agnostic for every other
    /// rule.
    /// </summary>
    /// <param name="assemblyName">The assembly name to test.</param>
    /// <returns><see langword="true"/> when the assembly is a shared <c>.Native</c> assembly.</returns>
    internal static bool IsSharedNativeAssembly(string? assemblyName) =>
        assemblyName is not null && SharedNativeAssemblyNames.Contains(assemblyName);

    /// <summary>
    /// Gets a value indicating whether <paramref name="assemblyName"/> is a <c>*.Native</c> assembly — the only kind of
    /// assembly where DN0105 lets unsafe code live, and only inside a native owner class.
    /// </summary>
    /// <param name="assemblyName">The assembly name to test.</param>
    /// <returns><see langword="true"/> when the assembly name ends in <c>.Native</c>.</returns>
    internal static bool IsNativeAssembly(string? assemblyName) =>
        assemblyName is not null && assemblyName.EndsWith(NativeSuffix, StringComparison.Ordinal);

    /// <summary>
    /// Gets a value indicating whether <paramref name="assemblyName"/> is the CORE
    /// <c>Denice.CrossPlatform</c> contract assembly, excluding its three per-OS siblings — the exact complement
    /// of <see cref="IsPerOsImplementationAssembly"/> within the platform set. DN0023 gates its scope on it, and
    /// <see cref="IsSharedNamespaceDecoy"/> excludes it, so the one comparison against
    /// <see cref="RootName"/> as an ASSEMBLY name lives here once.
    /// </summary>
    /// <param name="assemblyName">The assembly name to test.</param>
    /// <returns><see langword="true"/> when the assembly is the core contract assembly.</returns>
    internal static bool IsCoreAssembly(string? assemblyName)
    {
        return string.Equals(assemblyName, RootName, StringComparison.Ordinal);
    }

    /// <summary>
    /// Gets a value indicating whether <paramref name="type"/> SQUATS the shared <see cref="RootName"/> namespace
    /// from an assembly that is neither the core contract assembly nor one of the three per-OS implementations — a
    /// type that wears the guarded namespace without being declared in any assembly the two one-door rules guard.
    /// <para>
    /// The <c>Denice.CrossPlatform</c> NAMESPACE is shared: the core assembly and all three per-OS
    /// implementations declare into it, and <c>PlatformServices</c> exists in each of the three. A type from any
    /// OTHER assembly that squats that namespace is a same-named decoy as far as BOTH rules are concerned, so each
    /// admits it into its own Engine-facing scope — DN0023 beside its core-assembly types and DN0029 beside its
    /// per-OS ones — and lets its own assembly-pinned door test reject it, rather than letting it fall out of scope
    /// and be silently accepted at the one site that may call the real door. Both rules reporting the same decoy is
    /// the intended overlap, not a partition: neither rule may be silent about an imitation of its own door.
    /// </para>
    /// <para>
    /// The exclusions are what keep each rule off the other's real territory. Excluding the per-OS assemblies keeps
    /// DN0023 silent about the legitimate <c>PlatformServices.Register</c> call, and excluding the core assembly
    /// keeps DN0029 silent about the legitimate CrossPlatform <c>Registration.Register</c> call, both of which
    /// Engine's <c>Registration.Register</c> makes.
    /// </para>
    /// </summary>
    /// <param name="type">The type to test.</param>
    /// <returns><see langword="true"/> when the type is in the shared namespace but in neither guarded assembly
    /// set.</returns>
    internal static bool IsSharedNamespaceDecoy(INamedTypeSymbol type)
    {
        string? assemblyName = type?.ContainingAssembly?.Name;
        return WellKnownType.IsInNamespace(type, RootName)
            && !IsCoreAssembly(assemblyName)
            && !IsPerOsImplementationAssembly(assemblyName);
    }
}
