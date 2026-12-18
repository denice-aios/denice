// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Frames;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The macOS latency-critical activity (<see cref="ILatencyCriticalActivity"/>) against the real <c>NSProcessInfo</c>: it
/// begins once, a second begin while it lasts changes nothing, and it ends. No window, display or GPU is needed, so it runs
/// on every Mac leg.
/// </summary>
public sealed class MacLatencyCriticalActivityTests
{
    [Fact]
    public void TheActivityBeginsOnceAndEnds()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        ILatencyCriticalActivity activity = ServiceLookup.Get<ILatencyCriticalActivity>();

        activity.Begin().Should().Be("NSProcessInfo activity, latency-critical and user-initiated");
        activity.Begin().Should().Be("NSProcessInfo activity, latency-critical and user-initiated", "a second begin keeps the one under way");
        activity.Finish();
        activity.Finish();
    }
}
