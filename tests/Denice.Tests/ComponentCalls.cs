// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Tests;

/// <summary>
/// What a test's component (<see cref="TestComponentDiagnostics"/>) answers, and what was asked of it: the watches its
/// crashes returned and the watch each wait was given.
/// </summary>
/// <param name="clock">The test's clock, on which a wait without evidence waits out its timeout.</param>
internal sealed class ComponentCalls(TimeProvider clock)
{
    private readonly List<TestRecoveryWatch> _watches = [];
    private readonly List<RecoveryWatch?> _waitedAfter = [];

    /// <summary>Gets the test's clock.</summary>
    internal TimeProvider Clock => clock;

    /// <summary>Gets each watch a crash returned, in order.</summary>
    internal IReadOnlyList<TestRecoveryWatch> Watches => _watches;

    /// <summary>Gets the watch each wait was given, in order; <see langword="null"/> for a wait without a crash.</summary>
    internal IReadOnlyList<RecoveryWatch?> WaitedAfter => _waitedAfter;

    /// <summary>Gets or sets why a crash is refused, or <see langword="null"/> to accept it.</summary>
    internal string? Refusal { get; set; }

    /// <summary>Gets or sets the evidence a wait returns, or <see langword="null"/> for a wait that reaches its timeout.</summary>
    internal RecoveryEvidence? Recovered { get; set; }

    /// <summary>Gets or sets what the component does as a wait observes its recovery, before the wait returns its evidence.</summary>
    internal Action? Recovering { get; set; }

    /// <summary>Gets or sets the condition a wait that reaches its timeout names as still missing.</summary>
    internal string Missing { get; set; } = "a replacement";

    /// <summary>A crash was accepted: its new watch.</summary>
    /// <returns>The watch.</returns>
    internal RecoveryWatch Armed()
    {
        var watch = new TestRecoveryWatch(_watches.Count + 1);
        _watches.Add(watch);
        return watch;
    }

    /// <summary>A wait was asked, given a watch or none.</summary>
    /// <param name="after">The watch.</param>
    internal void Waited(RecoveryWatch? after) => _waitedAfter.Add(after);
}
