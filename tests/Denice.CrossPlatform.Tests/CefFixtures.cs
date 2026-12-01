// Copyright (c) Denice.ai. All rights reserved.

using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The CEF fixture classes (DesktopExecutionTests on macOS, DesktopGpuTests on Linux and Windows), whose child processes
/// run real Chromium, on software graphics where the runner has no GPU. They run alone, after the parallel tests, so a
/// CPU-heavy Chromium run never competes with the timing-sensitive tests, nor they with it.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public static class CefFixtures
{
    /// <summary>The collection name.</summary>
    public const string Name = "CEF fixtures";
}
