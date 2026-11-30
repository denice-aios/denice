// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Desktop;

namespace Denice.CrossPlatform;

/// <summary>Wires the macOS desktop into the platform container: the owners, then the host, then the one shared desktop run.</summary>
internal sealed partial class PlatformServices
{
    private static partial IPlatformDesktop? CreateDesktop() => DesktopRun.Create(MacOS.Desktop.MacDesktopHost.Create());
}
