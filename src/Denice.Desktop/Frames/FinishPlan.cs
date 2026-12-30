// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.Desktop.Frames;

/// <summary>
/// The start's planned finish (<see cref="DesktopFrames.PlanFinish"/>): when the warm-up's lead is due and when the jitter,
/// the thump, lands, on the frame clock and on the host clock the mixer follows.
/// </summary>
/// <param name="LeadAt">When the lead, the static and hum, is due on the frame clock, in seconds.</param>
/// <param name="JitterAt">When the jitter lands on the frame clock, in seconds.</param>
/// <param name="LeadAtNanoseconds">When the lead is due on the host clock.</param>
/// <param name="JitterAtNanoseconds">When the jitter lands on the host clock: the start's boundary.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct FinishPlan(double LeadAt, double JitterAt, long LeadAtNanoseconds, long JitterAtNanoseconds);
