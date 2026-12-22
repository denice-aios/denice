// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;

namespace Denice.Tests;

/// <summary>
/// The browser's page readiness as a test answers it (<see cref="TestPages"/>): each revision's page is ready only when the
/// test says so; a wait that is stopped first ends with the condition still missing as its message, as the browser's does.
/// </summary>
internal sealed class TestBrowserDiagnostics : IBrowserDiagnostics
{
    private readonly TestPages _pages;

    private TestBrowserDiagnostics(TestPages pages) => _pages = pages;

    /// <inheritdoc />
    public async Task<PageReadiness> WhenPageReadyAsync(long pageRevision, CancellationToken stopping)
    {
        _pages.Ask(pageRevision);
        var call = new TaskCompletionSource<PageReadiness>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (stopping.Register(() => call.TrySetCanceled(stopping)).ConfigureAwait(false))
        {
            _ = _pages.Page(pageRevision).ContinueWith(page => call.TrySetResult(page.Result), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            try
            {
                return await call.Task.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                _pages.Stop();
                throw new OperationCanceledException(string.Create(CultureInfo.InvariantCulture, $"the input-check reply of page revision {pageRevision}"), stopping);
            }
        }
    }

    /// <summary>Creates the browser over the test's pages.</summary>
    /// <param name="pages">The pages the test makes ready.</param>
    /// <returns>The browser.</returns>
    internal static IBrowserDiagnostics Create(TestPages pages) => new TestBrowserDiagnostics(pages);
}
