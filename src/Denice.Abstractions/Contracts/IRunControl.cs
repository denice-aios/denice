// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>
/// Ends a desktop run from code, besides the window closing, the browser closing or <c>--run.duration</c>. A diagnostics
/// script's <c>end</c> uses it (Tim: "THEn at the end of the language will be an end comand that ends the execution and
/// the recording will be instructed to stop."): the run's frame loop sees the request on its next tick and leaves
/// through its normal stop, which stops the recording's intake and finishes the recording. Thread-safe.
/// </summary>
public interface IRunControl
{
    /// <summary>Gets a value indicating whether the run has been asked to end.</summary>
    bool EndRequested { get; }

    /// <summary>Asks the run to end; idempotent, and nonblocking: the run ends on its own thread.</summary>
    void RequestEnd();
}
