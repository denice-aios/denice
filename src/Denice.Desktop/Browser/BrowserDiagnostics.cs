// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Browser;

/// <summary>
/// The current browser's Diagnostics operations (<see cref="IBrowserDiagnostics"/>): the application page's readiness the
/// browser's watch observes (<see cref="ApplicationPageWatch"/>). Made only in the assembly's Register method.
/// </summary>
internal sealed class BrowserDiagnostics : IBrowserDiagnostics
{
    /// <summary>
    /// Initializes a new instance of the <see cref="BrowserDiagnostics"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal BrowserDiagnostics()
    {
    }

    /// <inheritdoc />
    public Task<PageReadiness> WhenPageReadyAsync(long pageRevision, CancellationToken stopping) =>
        ServiceLookup.Get<ApplicationPageWatch>().WhenReadyAsync(pageRevision, stopping);
}
