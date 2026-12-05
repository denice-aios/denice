// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Engine.Diagnostics;

/// <summary>The facts every Diagnostics card draws.</summary>
/// <param name="Os">The OS card's facts.</param>
/// <param name="Cpu">The CPU card's facts.</param>
public sealed record DiagnosticsFacts(OsFacts Os, CpuFacts Cpu);
