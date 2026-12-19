// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using Denice.CrossPlatform.Windows.Native.Hardware.Recording;

namespace Denice.CrossPlatform.Tests;

/// <summary>Records what a native release keeper reports, in order, for a test to read.</summary>
internal sealed class FakeReleaseFailures : INativeReleaseFailures
{
    private readonly ConcurrentQueue<string> _reports = new();

    /// <summary>Gets the reports: "failed: {callback}: {exception type}" or "held: {callback}".</summary>
    internal IReadOnlyCollection<string> Reports => _reports;

    /// <inheritdoc />
    public bool CheckFailed(string callback, Exception failure)
    {
        _reports.Enqueue($"failed: {callback}: {failure.GetType().Name}");
        return true;
    }

    /// <inheritdoc />
    public void StillHeldAtShutdown(string callback) => _reports.Enqueue($"held: {callback}");
}
