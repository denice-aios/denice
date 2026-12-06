// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Failures;
using Denice.TestHelpers;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The one way a test layer that fails what it does not fake takes the real callback-failure recorder: every owner's
/// <see cref="CallbackFailures"/> records, rethrows and resets through the registered <see cref="ICallbackFailures"/>, so
/// a test of a run, a mixer or a bridge that records a callback failure registers it.
/// </summary>
internal static class CallbackFailureLayer
{
    /// <summary>Registers the real callback-failure recorder on <paramref name="layer"/>.</summary>
    /// <param name="layer">The test's layer.</param>
    /// <returns>The same layer.</returns>
    internal static TestLayer RecordsCallbackFailures(this TestLayer layer) =>
        layer.Shared<ICallbackFailures>(_ => new CallbackFailureRecorder());
}
