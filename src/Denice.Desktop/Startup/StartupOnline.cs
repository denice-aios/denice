// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Startup;

/// <summary>
/// The start's one transition to Online, as the composition binds it (<see cref="IStartupOnline"/>): it tells what the
/// start owner's coordinator published from its committed boundary, and nothing else. It holds nothing and accepts no
/// moment; it only asks the owner at use.
/// </summary>
internal sealed class StartupOnline : IStartupOnline
{
    /// <summary>Initializes a new instance of the <see cref="StartupOnline"/> class. Made only by the registration.</summary>
    internal StartupOnline()
    {
    }

    /// <inheritdoc />
    public void WhenOnline(Action<long> online) => ServiceLookup.Get<StartupOwner>().Follow(online);
}
