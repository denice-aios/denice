// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using Denice.Scripting.Run;

namespace Denice.Scripting.Actions;

/// <summary>A <c>call</c> that passed gate 3: its action, the values it is called with, and its stage lines.</summary>
/// <param name="Action">The action.</param>
/// <param name="Arguments">The values, one per parameter, in the parameters' order; null for a parameter that goes only with a word the call does not have. For an action whose parameters make one request record, that record alone.</param>
/// <param name="Words">The step's stage lines for these values.</param>
internal sealed record BoundCall(ScriptAction Action, IReadOnlyList<object?> Arguments, StepWords Words);
