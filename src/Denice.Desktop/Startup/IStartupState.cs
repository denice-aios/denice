// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Startup;

/// <summary>The start's state, read-only, for what follows it: diagnostics, application work and the display.</summary>
internal interface IStartupState
{
    /// <summary>Gets the one transition to online once it is published; every observer, however late, receives the same one.</summary>
    Task<OnlineEvent> WhenOnline { get; }

    /// <summary>Gets what the start still waits for; <see langword="null"/> once online.</summary>
    string? WaitingFor { get; }
}
