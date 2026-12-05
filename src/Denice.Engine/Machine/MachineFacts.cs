// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Engine.Machine;

/// <summary>
/// The one <see cref="IMachineFacts"/>: each group of facts is read once, the first time it is asked for, from the
/// platform's system readings, and turned into facts by the one table of formulas (<see cref="FactFormulas"/>). It is
/// made only in the assembly's Register method and handed out only as its interface.
/// </summary>
internal sealed class MachineFacts : IMachineFacts
{
    private readonly Lazy<OperatingSystemReading> _operatingSystemReading;
    private readonly Lazy<OperatingSystemFacts> _operatingSystem;
    private readonly Lazy<ProcessorFacts> _processor;
    private readonly Lazy<MachineFact<string>> _modelId;

    /// <summary>
    /// Initializes a new instance of the <see cref="MachineFacts"/> class. Made only in the assembly's Register method.
    /// Each group is read the first time it is asked for, from the platform's system readings and the architecture
    /// Denice runs as, each got from the lookup at that moment.
    /// </summary>
    internal MachineFacts()
    {
        _operatingSystemReading = new Lazy<OperatingSystemReading>(() => ServiceLookup.Get<IPlatformSystem>().ReadOperatingSystem());
        _operatingSystem = new Lazy<OperatingSystemFacts>(() => FactFormulas.OperatingSystem(_operatingSystemReading.Value));
        _processor = new Lazy<ProcessorFacts>(() => FactFormulas.Processor(
            _operatingSystemReading.Value.Type,
            ServiceLookup.Get<IPlatformSystem>().ReadProcessor(),
            ServiceLookup.Get<IEnvironment>().GetProcessArchitecture()));
        _modelId = new Lazy<MachineFact<string>>(() => ServiceLookup.Get<IPlatformSystem>().GetMachineModel() is { Length: > 0 } model
            ? new MachineFact<string>(model)
            : new MachineFact<string>(MachineFactState.Unknown, "The system reports no machine model."));
    }

    /// <inheritdoc />
    public OperatingSystemFacts OperatingSystem => _operatingSystem.Value;

    /// <inheritdoc />
    public ProcessorFacts Processor => _processor.Value;

    /// <inheritdoc />
    public MachineFact<string> ModelId => _modelId.Value;
}
