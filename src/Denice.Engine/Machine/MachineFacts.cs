// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;

namespace Denice.Engine.Machine;

/// <summary>
/// The one <see cref="IMachineFacts"/>: each group of facts is read once, the first time it is asked for, from the
/// platform's system readings, and turned into facts by the one table of formulas (<see cref="FactFormulas"/>). It is
/// <c>internal</c> with a <c>private</c> constructor and handed out only as its interface. Its readers arrive as
/// delegates, so the container's one composition point passes the platform's own reads without handing a service to a
/// method (DN0031).
/// </summary>
internal sealed class MachineFacts : IMachineFacts
{
    private readonly Lazy<OperatingSystemReading> _operatingSystemReading;
    private readonly Lazy<OperatingSystemFacts> _operatingSystem;
    private readonly Lazy<ProcessorFacts> _processor;
    private readonly Lazy<MachineFact<string>> _modelId;

    // Private constructor (Wall 1): only this class's own factory constructs it.
    private MachineFacts(
        Func<OperatingSystemReading> readOperatingSystem,
        Func<ProcessorReading> readProcessor,
        Func<string?> readModel,
        Func<Architecture> readDeniceArchitecture)
    {
        _operatingSystemReading = new Lazy<OperatingSystemReading>(readOperatingSystem);
        _operatingSystem = new Lazy<OperatingSystemFacts>(() => FactFormulas.OperatingSystem(_operatingSystemReading.Value));
        _processor = new Lazy<ProcessorFacts>(() =>
            FactFormulas.Processor(_operatingSystemReading.Value.Type, readProcessor(), readDeniceArchitecture()));
        _modelId = new Lazy<MachineFact<string>>(() => readModel() is { Length: > 0 } model
            ? new MachineFact<string>(model)
            : new MachineFact<string>(MachineFactState.Unknown, "The system reports no machine model."));
    }

    /// <inheritdoc />
    public OperatingSystemFacts OperatingSystem => _operatingSystem.Value;

    /// <inheritdoc />
    public ProcessorFacts Processor => _processor.Value;

    /// <inheritdoc />
    public MachineFact<string> ModelId => _modelId.Value;

    /// <summary>Creates the machine facts over the platform's system readings and Denice's own architecture.</summary>
    /// <param name="readOperatingSystem">Reads the operating system values (<see cref="IPlatformSystem.ReadOperatingSystem"/>).</param>
    /// <param name="readProcessor">Reads the processor values (<see cref="IPlatformSystem.ReadProcessor"/>).</param>
    /// <param name="readModel">Reads the machine model (<see cref="IPlatformSystem.GetMachineModel"/>).</param>
    /// <param name="readDeniceArchitecture">Reads the architecture Denice runs as
    /// (<see cref="IEnvironment.GetProcessArchitecture"/>).</param>
    /// <returns>The machine facts, as their interface.</returns>
    internal static IMachineFacts Create(
        Func<OperatingSystemReading> readOperatingSystem,
        Func<ProcessorReading> readProcessor,
        Func<string?> readModel,
        Func<Architecture> readDeniceArchitecture)
    {
        ArgumentNullException.ThrowIfNull(readOperatingSystem);
        ArgumentNullException.ThrowIfNull(readProcessor);
        ArgumentNullException.ThrowIfNull(readModel);
        ArgumentNullException.ThrowIfNull(readDeniceArchitecture);
        return new MachineFacts(readOperatingSystem, readProcessor, readModel, readDeniceArchitecture);
    }
}
