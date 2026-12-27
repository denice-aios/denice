// Copyright (c) Denice.ai. All rights reserved.

using System;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Scripting.Run;

namespace Denice.Scripting.Actions;

/// <summary>
/// What an execution owns of the browser's operations, as its run holds it (<see cref="ScriptRun.OwnBrowser"/>): disposing
/// it releases the execution in the browser (<see cref="IBrowserDiagnostics.ReleaseAsync"/>), its sources stopped and its
/// contexts closed, whether the run passed, failed or was stopped. Releasing is idempotent.
/// </summary>
internal sealed class BrowserRelease : IDisposable
{
    private readonly Guid _execution;

    /// <summary>Initializes a new instance of the <see cref="BrowserRelease"/> class.</summary>
    /// <param name="execution">The execution it releases.</param>
    internal BrowserRelease(Guid execution) => _execution = execution;

    /// <inheritdoc />
    public void Dispose() => ServiceLookup.Get<IBrowserDiagnostics>().ReleaseAsync(_execution).GetAwaiter().GetResult();
}
