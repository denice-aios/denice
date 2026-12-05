// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Engine;

/// <summary>
/// The one run control (<see cref="IRunControl"/>): a flag any thread may set once, which the desktop's frame loop reads
/// on every tick. One per process: registered in the assembly's Register method and reached through the lookup.
/// </summary>
public sealed class RunControl : IRunControl
{
    private volatile bool _endRequested;

    /// <summary>Initializes a new instance of the <see cref="RunControl"/> class that has not been asked to end. Made only in the assembly's Register method.</summary>
    internal RunControl()
    {
    }

    /// <inheritdoc />
    public bool EndRequested => _endRequested;

    /// <inheritdoc />
    public void RequestEnd() => _endRequested = true;
}
