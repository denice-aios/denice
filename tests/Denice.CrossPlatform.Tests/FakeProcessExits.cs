// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Concurrent;
using Denice.Desktop.Browser;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The OS's exit signal with no process behind it: a wait on a process id blocks until the test ends that process
/// (<see cref="Exit"/>) with the exit code the OS would give, or until the test makes the OS refuse to watch it
/// (<see cref="Refuse"/>). Thread-safe.
/// </summary>
internal sealed class FakeProcessExits : IProcessExits
{
    private readonly ConcurrentDictionary<int, TaskCompletionSource<uint?>> _ends = new();

    /// <inheritdoc />
    public uint? WaitForExit(int processId) => End(processId).Task.GetAwaiter().GetResult();

    /// <summary>Ends the process: its waiter returns the exit code.</summary>
    /// <param name="processId">The process id.</param>
    /// <param name="exitCode">The exit code the OS gives, or <see langword="null"/> for none.</param>
    internal void Exit(int processId, uint? exitCode) => End(processId).SetResult(exitCode);

    /// <summary>Makes the OS refuse to watch the process: its waiter throws as the per-OS watchers do.</summary>
    /// <param name="processId">The process id.</param>
    internal void Refuse(int processId) => End(processId).SetException(new InvalidOperationException("kevent failed with errno 1."));

    private TaskCompletionSource<uint?> End(int processId) =>
        _ends.GetOrAdd(processId, _ => new TaskCompletionSource<uint?>(TaskCreationOptions.RunContinuationsAsynchronously));
}
