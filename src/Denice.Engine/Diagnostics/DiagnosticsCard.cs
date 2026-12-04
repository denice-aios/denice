// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Serialization;

namespace Denice.Engine.Diagnostics;

/// <summary>A card the Diagnostics display shows.</summary>
public enum DiagnosticsCard
{
    /// <summary>The OS card: the operating system.</summary>
    [JsonStringEnumMemberName("os")]
    Os,

    /// <summary>The CPU card: the processor.</summary>
    [JsonStringEnumMemberName("cpu")]
    Cpu,
}
