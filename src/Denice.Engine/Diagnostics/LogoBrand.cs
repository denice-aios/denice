// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Serialization;

namespace Denice.Engine.Diagnostics;

/// <summary>
/// A maker's logo a card can show. The screen's logo table (components.js, BRANDS) holds each one's file, its required
/// caption and its maker's trademark line for the credits.
/// </summary>
public enum LogoBrand
{
    /// <summary>Apple: macOS, and Apple silicon.</summary>
    [JsonStringEnumMemberName("apple")]
    Apple,

    /// <summary>Microsoft Windows.</summary>
    [JsonStringEnumMemberName("windows")]
    Windows,

    /// <summary>Ubuntu.</summary>
    [JsonStringEnumMemberName("ubuntu")]
    Ubuntu,

    /// <summary>Tux, for a Linux with no logo of its own here.</summary>
    [JsonStringEnumMemberName("tux")]
    Tux,

    /// <summary>Intel.</summary>
    [JsonStringEnumMemberName("intel")]
    Intel,

    /// <summary>AMD.</summary>
    [JsonStringEnumMemberName("amd")]
    Amd,

    /// <summary>Qualcomm.</summary>
    [JsonStringEnumMemberName("qualcomm")]
    Qualcomm,

    /// <summary>Arm.</summary>
    [JsonStringEnumMemberName("arm")]
    Arm,
}
