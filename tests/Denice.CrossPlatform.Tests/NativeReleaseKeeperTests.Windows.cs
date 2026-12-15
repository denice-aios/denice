// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Windows.Native.Hardware.Recording;
using Denice.TestHelpers;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The native release keeper: it holds each callback until native code lets go of it, then disposes it, on one timer on
/// the lookup's clock; a failed check and a callback still held at shutdown are reported, never lost.
/// </summary>
public sealed class NativeReleaseKeeperTests
{
    private static readonly TimeSpan Period = TimeSpan.FromMilliseconds(100);

    private readonly FakeTimeProvider _clock = new();
    private readonly FakeReleaseFailures _failures = new();

    [Fact]
    public void ACallback_IsDisposedOnlyAfterNativeCodeLetsGo()
    {
        using TestLayer t = Begin();
        using var keeper = new NativeReleaseKeeper();
        var callback = new KeptCallback();
        _ = callback.AddRef();
        keeper.Keep(callback);

        _clock.Advance(Period * 3);
        Assert.False(callback.WasDisposed);
        Assert.Equal(1u, callback.Release());
        _clock.Advance(Period);

        Assert.True(callback.WasDisposed);
        Assert.Empty(_failures.Reports);
    }

    [Fact]
    public void ACallbackStillHeldAtShutdown_IsReported_AndDisposedOnceNativeCodeLetsGo()
    {
        using TestLayer t = Begin();
        var keeper = new NativeReleaseKeeper();
        var callback = new KeptCallback();
        _ = callback.AddRef();
        keeper.Keep(callback);

        keeper.Dispose();
        Assert.Equal(["held: KeptCallback"], _failures.Reports);
        Assert.False(callback.WasDisposed);
        Assert.Equal(1u, callback.Release());
        _clock.Advance(Period);

        Assert.True(callback.WasDisposed);
    }

    [Fact]
    public void AFailedCheck_IsReported()
    {
        using TestLayer t = Begin();
        using var keeper = new NativeReleaseKeeper();
        keeper.Keep(new KeptCallback(failsDisposal: true));

        _clock.Advance(Period);

        Assert.Equal(["failed: KeptCallback: InvalidOperationException"], _failures.Reports);
    }

    private TestLayer Begin() => TestLookup.Begin(Unfaked.Fail).Use<TimeProvider>(_clock).Use<INativeReleaseFailures>(_failures);
}
