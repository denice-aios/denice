// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.TestHelpers;

/// <summary>Machine facts whose every read throws, as a platform read that the facts' cache rethrows would.</summary>
public sealed class UnreadableMachineFacts : IMachineFacts
{
    private readonly string _reason;

    private UnreadableMachineFacts(string reason) => _reason = reason;

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">Always, with the chosen reason.</exception>
    public OperatingSystemFacts OperatingSystem => throw new InvalidOperationException(_reason);

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">Always, with the chosen reason.</exception>
    public ProcessorFacts Processor => throw new InvalidOperationException(_reason);

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">Always, with the chosen reason.</exception>
    public MachineFact<string> ModelId => throw new InvalidOperationException(_reason);

    /// <summary>Creates machine facts whose every read throws.</summary>
    /// <param name="reason">The message every read throws with.</param>
    /// <returns>The unreadable machine facts.</returns>
    public static IMachineFacts Create(string reason)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        return new UnreadableMachineFacts(reason);
    }
}
