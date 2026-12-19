// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Runtime;

/// <summary>
/// Production's end as Denice reports it (<see cref="ServiceLookup.Run"/>), on the services production still answers.
/// Each service whose Dispose threw is written to standard error, <c>DENICE could not dispose &lt;type&gt; at shutdown:
/// &lt;why&gt;</c>, and makes an exit code of 0 into 1; any other exit code stands, so a restart into a newer version is still
/// one. A diagnostics run (setting run.diagnosticsScript) also writes how long the disposal took, in the run's own line
/// shape: <c>shutdown disposed=&lt;services&gt; failed=&lt;failures&gt; duration-ms=&lt;ms&gt;</c>; no other command adds a line
/// to its output.
/// </summary>
internal sealed class ShutdownReport : IShutdownReport
{
    private long _disposing;

    /// <inheritdoc />
    public void Disposing() => _disposing = ServiceLookup.Get<TimeProvider>().GetTimestamp();

    /// <inheritdoc />
    public int Disposed(int exitCode, ServiceDisposal disposal)
    {
        ArgumentNullException.ThrowIfNull(disposal);
        long milliseconds = (long)ServiceLookup.Get<TimeProvider>().GetElapsedTime(_disposing).TotalMilliseconds;
        foreach (DisposeFailure failure in disposal.Failures)
        {
            ServiceLookup.Get<IConsole>().ErrorWriteLine($"DENICE could not dispose {failure.Service.Name} at shutdown: {failure.Error.Message}");
        }

        if (ServiceLookup.Get<ISettings>().Read(RunSettings.DiagnosticsScript) is not null)
        {
            ServiceLookup.Get<IConsole>().WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"shutdown disposed={disposal.Disposed} failed={disposal.Failures.Count} duration-ms={milliseconds}"));
        }

        return disposal.Failures.Count > 0 && exitCode == 0 ? 1 : exitCode;
    }
}
