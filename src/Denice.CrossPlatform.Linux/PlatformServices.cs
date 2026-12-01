// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Linux.Posix;
using Denice.CrossPlatform.Posix;
using Denice.Desktop;

namespace Denice.CrossPlatform;

/// <summary>
/// The single concrete <see cref="IPlatformServices"/> container for Linux AND the one composition factory that builds
/// it (container-is-one-class-with-its-own-create): one <c>internal sealed class</c> that implements its contract
/// interface, has a <c>private</c> constructor (Wall 1), and exposes its own parameterless
/// <c>public static IPlatformServices Create()</c> build point — the same self-building shape as
/// <c>SystemServices.Create()</c>. It lives in the per-OS impl assembly, so it builds the shared
/// <see cref="PosixFileSystem"/> with the Linux <see cref="LinuxPosixVariant"/> and the Linux desktop, with no separate
/// <c>Platform</c> factory and no passed-in service. <c>Denice.Engine</c> reaches exactly this one door (DN0029, DN0010
/// pins the <see cref="IPlatformServices"/> return), so the type is <c>internal</c> with an <c>InternalsVisibleTo</c>
/// grant. The macOS and Windows impls ship their own <c>PlatformServices.Create()</c>.
/// </summary>
internal sealed class PlatformServices : IPlatformServices
{
    // Private constructor (DN0003, Wall 1): the built OS-divergent file system and desktop arrive by constructor
    // injection; only this class's own Create() builds them, so no second container can be assembled to bypass the one
    // door.
    private PlatformServices(IPlatformFileSystem fileSystem, IPlatformSystem system, IPlatformDesktop desktop)
    {
        FileSystem = fileSystem;
        System = system;
        Desktop = desktop;
    }

    /// <inheritdoc />
    public IPlatformFileSystem FileSystem { get; }

    /// <inheritdoc />
    public IPlatformSystem System { get; }

    /// <inheritdoc />
    public IPlatformDesktop Desktop { get; }

    /// <summary>
    /// Builds the platform-capability container for Linux. It obtains the OS-uniform owned adapters from the one
    /// <see cref="CrossPlatformAdapters"/> factory, wraps them in the shared OS-uniform helper, injects that helper, the
    /// wrapper factory (the shared base reads the OS-uniform symlink target through it) and the Linux variant into the
    /// shared <see cref="PosixFileSystem"/>, and assembles the container with the system information and the one shared
    /// desktop run over the Linux desktop host.
    /// </summary>
    /// <returns>The platform services container, as its interface.</returns>
    public static IPlatformServices Create()
    {
        PlatformFileSystemParts parts = PlatformFileSystemComposition.Create();
        return new PlatformServices(
            PosixFileSystem.Create(parts.Shared, parts.Factory, LinuxPosixVariant.Create()),
            LinuxSystem.Create(),
            DesktopRun.Create(Linux.Desktop.LinuxDesktopHost.Create(CrossPlatformAdapters.Create().Environment.GetBaseDirectory())));
    }
}
