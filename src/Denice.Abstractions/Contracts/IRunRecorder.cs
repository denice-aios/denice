// Copyright (c) Denice.ai. All rights reserved.

using System.Threading.Tasks;

namespace Denice.Abstractions.Contracts;

/// <summary>
/// The recording of a diagnostics run, as the script ends it. Tim: "THEn at the end of the language will be an end
/// comand that ends the execution and the recording will be instructed to stop." A run that fails or is stopped stops it
/// too: "A failed or stopped run: does the recording still stop?: Always (a finally around the run)". When the run is
/// not recorded, stopping does nothing.
/// </summary>
public interface IRunRecorder
{
    /// <summary>Stops the recording, once; a second call does nothing.</summary>
    /// <returns>A task that completes when the recording has stopped and is finished.</returns>
    Task StopAsync();
}
