// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The one place Denice answers questions about the machine it runs on. Each OS's one owner of the system calls
/// (<see cref="IPlatformSystem"/>) reads the raw values; the formulas turn them into facts (a release name from the
/// macOS major version, a Windows brand from the product type and the build, a short chip name from the brand string).
/// A fact with no value is Unknown with the reason, never a guess; a fact that doesn't apply isn't shown. Each group is
/// read once, the first time it is asked for.
/// </summary>
public interface IMachineFacts
{
    /// <summary>Gets the operating system facts.</summary>
    OperatingSystemFacts OperatingSystem { get; }

    /// <summary>Gets the processor facts.</summary>
    ProcessorFacts Processor { get; }

    /// <summary>Gets the machine's model ID, such as <c>MacBookPro16,1</c>.</summary>
    MachineFact<string> ModelId { get; }
}
