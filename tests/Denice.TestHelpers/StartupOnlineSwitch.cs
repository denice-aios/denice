// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using Denice.Composition;

namespace Denice.TestHelpers;

/// <summary>
/// A test's own control over the start's transition to Online, where no desktop runs: the source it binds in its layer
/// (<see cref="FakeStartupOnline.Create"/>) tells its followers only when the test calls <see cref="GoOnline()"/>.
/// </summary>
public sealed class StartupOnlineSwitch
{
    private readonly List<Action<long>> _waiting = [];
    private long? _at;

    /// <summary>Tells <paramref name="online"/> the moment once the test goes Online; at once when it already has.</summary>
    /// <param name="online">Told the moment the start went Online.</param>
    public void Follow(Action<long> online)
    {
        ArgumentNullException.ThrowIfNull(online);
        if (_at is { } at)
        {
            online(at);
            return;
        }

        _waiting.Add(online);
    }

    /// <summary>Goes Online now on the run's clock, once: every follower is told, in order.</summary>
    public void GoOnline()
    {
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        GoOnline(checked((long)((Int128)clock.GetTimestamp() * 1_000_000_000 / clock.TimestampFrequency)));
    }

    /// <summary>Goes Online, once: every follower is told, in order.</summary>
    /// <param name="atNanoseconds">The moment it went Online, in host nanoseconds of the run's clock.</param>
    public void GoOnline(long atNanoseconds)
    {
        if (_at is not null)
        {
            return;
        }

        _at = atNanoseconds;
        Action<long>[] waiting = [.. _waiting];
        _waiting.Clear();
        foreach (Action<long> online in waiting)
        {
            online(atNanoseconds);
        }
    }
}
