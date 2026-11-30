// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform;

/// <summary>Creates the Linux system information and native desktop capabilities.</summary>
internal sealed partial class PlatformServices
{
    private static partial IPlatformSystem CreateSystem() => Posix.LinuxSystem.Create();

    private static partial IPlatformDesktop? CreateDesktop() => Linux.Desktop.LinuxDesktop.Create(CrossPlatformAdapters.Create().Environment.GetBaseDirectory());
}
