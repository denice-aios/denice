// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Denice.Analyzers;

/// <summary>
/// One operating system's GPU/media native surface for DN0104: the native libraries whose P/Invoke declarations and calls,
/// the managed GPU types, and the export resolvers that belong only in that OS's <c>Denice.CrossPlatform.&lt;OS&gt;.Native</c>
/// assembly (its hardware owners, under <c>Denice.CrossPlatform.&lt;OS&gt;.Native.Hardware</c>, which the native owner table
/// names). Each OS is one profile, so a new OS's native assembly is switched on by setting its profile's
/// <see cref="IsEnforced"/>, never by editing the rule.
/// </summary>
internal sealed class HardwareInteropProfile
{
    private const string SkiaSharp = "SkiaSharp";

    // Every SkiaSharp type named GR* is the Skia GPU API: GRContext, GRGlInterface, GRBackendTexture,
    // GRBackendRenderTarget, GRMtl*, GRGl*, GRVk*, GRSurfaceOrigin. The CPU drawing API (SK*) stays usable everywhere.
    private static readonly (string Namespace, string NamePrefix) SkiaGpuTypes = (SkiaSharp, "GR");

    private HardwareInteropProfile(
        string operatingSystemAssembly,
        string hardwareAssembly,
        bool isEnforced,
        ImmutableHashSet<string> libraries,
        ImmutableArray<(string Namespace, string NamePrefix)> gpuTypes,
        ImmutableArray<(string Namespace, string TypeName, string MemberName)> exportResolvers)
    {
        OperatingSystemAssembly = operatingSystemAssembly;
        HardwareAssembly = hardwareAssembly;
        IsEnforced = isEnforced;
        Libraries = libraries;
        GpuTypes = gpuTypes;
        ExportResolvers = exportResolvers;
    }

    /// <summary>
    /// Gets every OS profile. macOS (step 1 of Option A), Linux (step 2) and Windows (step 3) are enforced.
    /// </summary>
    internal static ImmutableArray<HardwareInteropProfile> All { get; } = ImmutableArray.Create(
        new HardwareInteropProfile(
            CrossPlatformBoundary.MacOsName,
            CrossPlatformBoundary.MacOsNativeName,
            isEnforced: true,
            ImmutableHashSet.Create(
                StringComparer.Ordinal,
                "/System/Library/Frameworks/Metal.framework/Metal",
                "/System/Library/Frameworks/QuartzCore.framework/QuartzCore",
                "/System/Library/Frameworks/IOSurface.framework/IOSurface",
                "/System/Library/Frameworks/CoreVideo.framework/CoreVideo",
                "/System/Library/Frameworks/AVFoundation.framework/AVFoundation"),
            ImmutableArray.Create(SkiaGpuTypes),
            ImmutableArray<(string, string, string)>.Empty),
        new HardwareInteropProfile(
            CrossPlatformBoundary.WindowsName,
            CrossPlatformBoundary.WindowsNativeName,
            isEnforced: true,
            ImmutableHashSet.Create(StringComparer.Ordinal, "av_libglesv2"),
            ImmutableArray.Create(
                SkiaGpuTypes,
                ("Vortice.Direct3D11", string.Empty),
                ("Vortice.DXGI", string.Empty),
                ("Vortice.MediaFoundation", string.Empty)),
            ImmutableArray<(string, string, string)>.Empty),
        new HardwareInteropProfile(
            CrossPlatformBoundary.LinuxName,
            CrossPlatformBoundary.LinuxNativeName,
            isEnforced: true,
            ImmutableHashSet.Create(
                StringComparer.Ordinal,
                "libEGL.so.1",
                "libGLESv2.so.2",
                "libcuda.so.1",
                "libgstcuda-1.0.so.0",
                "libgstgl-1.0.so.0",
                "libgstvideo-1.0.so.0",
                "libgstapp-1.0.so.0",
                "libgstreamer-1.0.so.0",
                "libgobject-2.0.so.0",
                "libglib-2.0.so.0"),
            ImmutableArray.Create(SkiaGpuTypes),
            ImmutableArray.Create(
                (KnownNamespaces.SystemRuntimeInteropServices, "NativeLibrary", "GetExport"),
                (KnownNamespaces.SystemRuntimeInteropServices, "NativeLibrary", "TryGetExport"))));

    /// <summary>Gets the per-OS implementation library this profile's OS is built around.</summary>
    internal string OperatingSystemAssembly { get; }

    /// <summary>Gets the one assembly where this OS's GPU/media native code may live: the OS's native assembly.</summary>
    internal string HardwareAssembly { get; }

    /// <summary>Gets a value indicating whether DN0104 enforces this profile now.</summary>
    internal bool IsEnforced { get; }

    /// <summary>Gets the GPU, graphics and video-encode native libraries, as P/Invoke declarations name them.</summary>
    internal ImmutableHashSet<string> Libraries { get; }

    /// <summary>Gets the managed GPU types, as (namespace, type-name prefix); an empty prefix covers the whole namespace.</summary>
    internal ImmutableArray<(string Namespace, string NamePrefix)> GpuTypes { get; }

    /// <summary>Gets the members that resolve native GPU entry points as function pointers.</summary>
    internal ImmutableArray<(string Namespace, string TypeName, string MemberName)> ExportResolvers { get; }

    /// <summary>Gets a value indicating whether <paramref name="compilation"/> may hold this OS's GPU/media native code.</summary>
    /// <param name="compilation">The compilation under analysis.</param>
    /// <returns>Whether the compilation is the assembly this profile's GPU/media native code lives in.</returns>
    internal bool IsHardwareAssembly(Compilation compilation) =>
        string.Equals(compilation.AssemblyName, HardwareAssembly, StringComparison.Ordinal);

    /// <summary>
    /// Gets a value indicating whether <paramref name="compilation"/> is built for this profile's OS: the per-OS library
    /// itself, or any assembly that references it (the engine, the runtime, and the tests of that OS's build). The managed
    /// GPU types are shared across OSes, so they are confined only within the OS whose profile owns them.
    /// </summary>
    /// <param name="compilation">The compilation under analysis.</param>
    /// <returns>Whether the compilation belongs to this OS's build.</returns>
    internal bool IsBuiltFor(Compilation compilation)
    {
        return string.Equals(compilation.AssemblyName, OperatingSystemAssembly, StringComparison.Ordinal)
            || compilation.ReferencedAssemblyNames.Any(reference => string.Equals(reference.Name, OperatingSystemAssembly, StringComparison.Ordinal));
    }

    /// <summary>Gets a value indicating whether <paramref name="type"/> is one of this OS's managed GPU types.</summary>
    /// <param name="type">The type to test.</param>
    /// <returns>Whether the type is confined to the OS's native assembly.</returns>
    internal bool IsGpuType(INamedTypeSymbol? type)
    {
        if (type is null)
        {
            return false;
        }

        string containingNamespace = type.ContainingNamespace?.ToDisplayString() ?? string.Empty;
        foreach ((string ns, string prefix) in GpuTypes)
        {
            if (string.Equals(containingNamespace, ns, StringComparison.Ordinal) && type.Name.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Gets a value indicating whether a member use resolves native GPU entry points.</summary>
    /// <param name="member">The referenced member.</param>
    /// <param name="type">The member's declaring type.</param>
    /// <returns>Whether the member is one of this OS's export resolvers.</returns>
    internal bool IsExportResolver(ISymbol member, INamedTypeSymbol type)
    {
        foreach ((string ns, string typeName, string memberName) in ExportResolvers)
        {
            if (WellKnownType.Is(type, ns, typeName) && string.Equals(member.Name, memberName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
