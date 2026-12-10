// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Updates;

/// <summary>
/// The release channel Denice checks for updates (<see cref="UpdateSettings.Channel"/>, <c>updates.channel</c>).
/// </summary>
public enum UpdateChannel
{
    /// <summary>
    /// Stable releases only (<c>stable</c>), the releases from main: the default. Tim, 2026-12-09: "THE defualt must be the
    /// main line for anyone who has not changed it".
    /// </summary>
    Stable,

    /// <summary>Pre-release builds as well as stable ones (<c>pre-release</c>).</summary>
    PreRelease,

    /// <summary>
    /// Internal builds from the <c>fast</c> branch as well as pre-release and stable ones (<c>internal</c>). Tim, 2026-11-29:
    /// "All above fast does a release (fast, dev, main)". No other channel ever offers an internal build.
    /// </summary>
    Internal,
}
