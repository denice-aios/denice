// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Tests;

/// <summary>The Linux browser-audio redirection's process-wide state is shared, so its tests run one at a time.</summary>
internal static class LinuxAudioRedirectionCollection
{
    /// <summary>The collection name.</summary>
    internal const string Name = "Linux browser audio redirection";
}
