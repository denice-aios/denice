// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.Desktop.Startup;

/// <summary>
/// The start's one transition to online, the THUMP: the attempt whose
/// evidence released it, the moment it was committed on the host clock the mixer's cycles are stamped with, and the
/// required steps whose current evidence it used. The cue's hit, the first online frame and diagnostics all consume this
/// one event.
/// </summary>
/// <param name="Run">The run whose start it is: the owner's execution identity.</param>
/// <param name="Attempt">The attempt whose evidence released the transition.</param>
/// <param name="AtNanoseconds">The moment it was committed, in host nanoseconds of the mixer's cycles.</param>
/// <param name="Steps">The required steps, each with current evidence from that attempt.</param>
/// <param name="Evidence">For each step, in the same order, the identity of the evidence that proved it (<see cref="IStartupStep.Proof"/>).</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct OnlineEvent(Guid Run, int Attempt, long AtNanoseconds, IReadOnlyList<string> Steps, IReadOnlyList<string> Evidence);
