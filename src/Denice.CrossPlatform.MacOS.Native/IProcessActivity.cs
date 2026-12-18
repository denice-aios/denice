// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The process's activity as macOS schedules it: an <c>NSProcessInfo</c> activity that declares the process's work
/// latency-critical and user-initiated, which keeps macOS from napping the process (App Nap) and from coalescing its
/// timers while it lasts. The one owner of Foundation's <c>NSProcessInfo</c> activity in the process; Objective-C messages
/// go through <see cref="IObjectiveCRuntime"/>.
/// </summary>
public interface IProcessActivity
{
    /// <summary>
    /// Begins the activity (<c>beginActivityWithOptions:reason:</c> with <c>NSActivityLatencyCritical</c> and
    /// <c>NSActivityUserInitiated</c>); does nothing while one is under way.
    /// </summary>
    /// <param name="reason">Why, as macOS records it.</param>
    /// <returns><see langword="true"/> when an activity is under way.</returns>
    bool BeginLatencyCritical(string reason);

    /// <summary>Ends the activity (<c>endActivity:</c>), if one is under way.</summary>
    void Finish();
}
