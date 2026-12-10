// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.TestHelpers;

namespace Denice.CrossPlatform.Tests;

/// <summary>Fake machine facts that know only the machine's logical processors: every other fact is Unknown.</summary>
internal static class ThreadsOnlyMachine
{
    private const string NotRead = "not read in this test";

    /// <summary>Creates fake machine facts with the chosen logical processors.</summary>
    /// <param name="logicalThreads">The machine's logical processors, or Unknown.</param>
    /// <returns>The fake machine facts.</returns>
    internal static IMachineFacts Create(MachineFact<int> logicalThreads)
    {
        var text = new MachineFact<string>(MachineFactState.Unknown, NotRead);
        var number = new MachineFact<int>(MachineFactState.Unknown, NotRead);
        var architecture = new MachineFact<System.Runtime.InteropServices.Architecture>(MachineFactState.Unknown, NotRead);
        var os = new OperatingSystemFacts(new MachineFact<OperatingSystemType>(MachineFactState.Unknown, NotRead), text, text, text, text, number, text);
        var processor = new ProcessorFacts(architecture, architecture, text, text, text, text, number, logicalThreads, number, number);
        return FakeMachineFacts.Create(os, processor, text);
    }
}
