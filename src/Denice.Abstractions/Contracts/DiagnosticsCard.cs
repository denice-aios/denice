// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// A card the Diagnostics screen shows. Tim: "WE'll have 2 "actions" one to show the OS and one for the Chip." Both are
/// one card component; once shown, a card stays.
/// </summary>
public enum DiagnosticsCard
{
    /// <summary>The operating system card.</summary>
    Os,

    /// <summary>The CPU card: the chip, its cores and threads.</summary>
    Cpu,
}
