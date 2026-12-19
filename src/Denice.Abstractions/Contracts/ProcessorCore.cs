// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.Abstractions.Contracts;

/// <summary>One physical core, as the system describes it: its kind and how many logical processors it runs.</summary>
/// <param name="Class">The core's kind: a higher number is a higher-performance kind (the Windows
/// <c>EfficiencyClass</c>, the Linux <c>cpu_capacity</c> or hybrid membership).</param>
/// <param name="Threads">The core's logical processors.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct ProcessorCore(int Class, int Threads);
