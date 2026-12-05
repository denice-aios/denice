// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Engine;

/// <summary>
/// The one run control (<see cref="IRunControl"/>): a flag any thread may set once, which the desktop's frame loop reads
/// on every tick.
/// </summary>
public sealed class RunControl : IRunControl
{
    private volatile bool _endRequested;

    private RunControl()
    {
    }

    /// <inheritdoc />
    public bool EndRequested => _endRequested;

    /// <summary>Creates a run control that has not been asked to end.</summary>
    /// <returns>The run control.</returns>
    public static IRunControl Create() => new RunControl();

    /// <inheritdoc />
    public void RequestEnd() => _endRequested = true;
}
