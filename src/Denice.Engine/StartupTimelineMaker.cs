// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Engine;

/// <summary>
/// Makes the startup timeline of one start and writes its <c>main</c> line at zero. Registered in the lookup, so code
/// calls <c>ServiceLookup.Get&lt;StartupTimelineMaker&gt;()(zero, write, showFinished)</c> and a test swaps what it makes.
/// </summary>
/// <param name="zero">The clock timestamp the start counts from: when .NET's <c>Main</c> ran.</param>
/// <param name="write">Writes one line of run output.</param>
/// <param name="showFinished">Called once, on the thread that records it, after the <c>show-finished</c> line is written.</param>
/// <returns>The timeline.</returns>
public delegate IStartupTimeline StartupTimelineMaker(long zero, Action<string> write, Action showFinished);
