// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Engine.Diagnostics;

/// <summary>
/// The OS card's facts. Line 1 is the OS and its major version, with the release name as its subscript; line 2 the full
/// version; Golden adds line 3, the kernel, which is also in line 2's tooltip.
/// </summary>
/// <param name="Name">The OS and its major version, such as "macOS 26".</param>
/// <param name="Version">The full version, such as "26.6.2 (25G83)".</param>
/// <param name="Kernel">The kernel and its release, such as "Darwin 25.6.0".</param>
/// <param name="Brand">The logo, or null for none.</param>
/// <param name="Release">The release name, such as "Tahoe"; null when the OS has none.</param>
/// <param name="UpdateRevision">Windows only: the update revision (UBR). The card draws it only when it could not be
/// read (Unknown with its reason), since a read one is already the version's last number; null elsewhere.</param>
public sealed record OsFacts(CardFact Name, CardFact Version, CardFact Kernel, LogoBrand? Brand = null, CardFact? Release = null, CardFact? UpdateRevision = null);
