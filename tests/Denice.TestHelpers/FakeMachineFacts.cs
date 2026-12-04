// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.TestHelpers;

/// <summary>Machine facts with no machine behind them: they report the facts the test chose.</summary>
public sealed class FakeMachineFacts : IMachineFacts
{
    private FakeMachineFacts(OperatingSystemFacts operatingSystem, ProcessorFacts processor, MachineFact<string> modelId)
    {
        OperatingSystem = operatingSystem;
        Processor = processor;
        ModelId = modelId;
    }

    /// <inheritdoc />
    public OperatingSystemFacts OperatingSystem { get; }

    /// <inheritdoc />
    public ProcessorFacts Processor { get; }

    /// <inheritdoc />
    public MachineFact<string> ModelId { get; }

    /// <summary>Creates machine facts that report chosen facts.</summary>
    /// <param name="operatingSystem">The operating system facts.</param>
    /// <param name="processor">The processor facts.</param>
    /// <param name="modelId">The model ID.</param>
    /// <returns>The fake machine facts.</returns>
    public static IMachineFacts Create(OperatingSystemFacts operatingSystem, ProcessorFacts processor, MachineFact<string> modelId)
    {
        ArgumentNullException.ThrowIfNull(operatingSystem);
        ArgumentNullException.ThrowIfNull(processor);
        ArgumentNullException.ThrowIfNull(modelId);
        return new FakeMachineFacts(operatingSystem, processor, modelId);
    }
}
