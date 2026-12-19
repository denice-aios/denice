// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>A redirected client's clock reading (<see cref="IRedirectedRenderClient.Position"/>).</summary>
/// <param name="Frames">The frames mixed since the last reset.</param>
/// <param name="Counter">The QPC time of the latest mixed cycle, in 100 ns units.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct ClientPosition(long Frames, long Counter);
