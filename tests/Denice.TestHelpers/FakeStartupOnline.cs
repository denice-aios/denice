// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;

namespace Denice.TestHelpers;

/// <summary>
/// The start's transition to Online that a test binds in its layer in place of the desktop's
/// (<c>Use(FakeStartupOnline.Create(online))</c>): a timeline made in that layer writes its ready and thump only when the
/// test's <see cref="StartupOnlineSwitch"/> goes Online.
/// </summary>
public sealed class FakeStartupOnline : IStartupOnline
{
    private readonly StartupOnlineSwitch _online;

    private FakeStartupOnline(StartupOnlineSwitch online) => _online = online;

    /// <summary>Creates the source a test binds, told by <paramref name="online"/>.</summary>
    /// <param name="online">The test's control.</param>
    /// <returns>The source.</returns>
    public static IStartupOnline Create(StartupOnlineSwitch online)
    {
        ArgumentNullException.ThrowIfNull(online);
        return new FakeStartupOnline(online);
    }

    /// <inheritdoc />
    public void WhenOnline(Action<long> online) => _online.Follow(online);
}
