// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>What setting a thread's priority did (<see cref="IThreadScheduling"/>).</summary>
/// <param name="Failed">The call that failed, or <see langword="null"/> when the priority was set.</param>
/// <param name="Error">The failed call's errno value; 0 when none failed.</param>
/// <param name="Was">The thread's priority before; 0 when it could not be read.</param>
/// <param name="Now">The thread's priority after.</param>
public readonly record struct ThreadPriorityChange(string? Failed, int Error, int Was, int Now);
