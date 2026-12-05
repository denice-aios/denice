// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Engine;

/// <summary>
/// Makes the application session of one desktop run: a supervisor that has not started. Registered in the lookup, so code
/// calls <c>ServiceLookup.Get&lt;ApplicationSessionMaker&gt;()(ready, note)</c> and a test swaps what it makes.
/// </summary>
/// <param name="ready">Called with each newly ready address, on a worker thread; null for none.</param>
/// <param name="note">Called with each missed health probe's explanation, on a worker thread; null for none.</param>
/// <returns>A session that has not started.</returns>
public delegate IApplicationSession ApplicationSessionMaker(Action<Uri>? ready, Action<string>? note);
