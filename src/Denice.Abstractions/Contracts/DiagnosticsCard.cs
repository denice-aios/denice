// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// A card the Diagnostics screen shows. Tim: "WE'll have 2 "actions" one to show the OS and one for the Chip." Both are
/// one card component; once shown, a card stays. The message card shows one message from the script (Tim, 2026-12-06:
/// "We need a dignostics.show: { card: message, message: "Display Graphics System Crash" }"); each one the script shows is
/// a card of its own.
/// </summary>
public enum DiagnosticsCard
{
    /// <summary>The operating system card.</summary>
    Os,

    /// <summary>The CPU card: the chip, its cores and threads.</summary>
    Cpu,

    /// <summary>A message card: the script's message, exactly as written.</summary>
    Message,
}
