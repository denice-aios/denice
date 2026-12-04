// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Engine.Diagnostics;

/// <summary>
/// A maker's logo a card can show. The screen's logo table (components.js, BRANDS) holds each one's file, its required
/// caption and its maker's trademark line for the credits.
/// </summary>
public enum LogoBrand
{
    /// <summary>Apple: macOS, and Apple silicon.</summary>
    Apple,

    /// <summary>Microsoft Windows.</summary>
    Windows,

    /// <summary>Ubuntu.</summary>
    Ubuntu,

    /// <summary>Tux, for a Linux with no logo of its own here.</summary>
    Tux,

    /// <summary>Intel.</summary>
    Intel,

    /// <summary>AMD.</summary>
    Amd,

    /// <summary>Qualcomm.</summary>
    Qualcomm,

    /// <summary>Arm.</summary>
    Arm,
}
