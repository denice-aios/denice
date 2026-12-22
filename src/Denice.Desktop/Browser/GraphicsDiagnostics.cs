// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Browser;

/// <summary>
/// The web engine's graphics Diagnostics (<see cref="IGraphicsDiagnostics"/>) over the existing owners. A crash reads the
/// live graphics process that announced itself (<see cref="GraphicsProcessReporter.Target"/>), arms its watch on that
/// process, then asks for the crash through the existing request (<see cref="IGraphicsCrashTrigger.Request"/>, request-only
/// as before); with no live process it is refused and nothing is asked. A wait after a crash first observes that process's
/// end (its moment is the evidence's FailedAt), then the existing Up definition and the page-input check after it: the
/// application page shown is ready from a check that answered after the latest graphics end
/// (<see cref="ApplicationPageWatch.WhenReadyAfterAsync"/>), and that readiness needs the graphics Up before its check runs
/// (<see cref="GraphicsStatusWatch"/>), so an Up from before the crash never completes it, and a recovery finished before the
/// wait began still does. A wait without a crash observes the same checks on what is shown now. Its timeout covers every
/// check and names the condition still missing; stopping the run stops it. It does not redefine the graphics status. Made
/// only in the assembly's Register method.
/// </summary>
internal sealed class GraphicsDiagnostics : IGraphicsDiagnostics
{
    /// <summary>
    /// Initializes a new instance of the <see cref="GraphicsDiagnostics"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal GraphicsDiagnostics()
    {
    }

    /// <inheritdoc />
    public RecoveryWatch Crash(CancellationToken stopping)
    {
        stopping.ThrowIfCancellationRequested();
        var watch = new Watch(ServiceLookup.Get<GraphicsProcessReporter>().Target()
            ?? throw new InvalidOperationException("There is no live graphics process of the web engine to fail."));
        try
        {
            ServiceLookup.Get<IGraphicsCrashTrigger>().Request();
        }
        catch
        {
            watch.Dispose();
            throw;
        }

        return watch;
    }

    /// <inheritdoc />
    public async Task<RecoveryEvidence> WaitAsync(RecoveryWatch? after, TimeSpan timeout, CancellationToken stopping)
    {
        Watch? watch = after is null ? null : after as Watch ?? throw new ArgumentException("The watch is not one of the web engine's graphics.", nameof(after));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        GraphicsProcessReporter reporter = ServiceLookup.Get<GraphicsProcessReporter>();
        using var deadline = new CancellationTokenSource(timeout, ServiceLookup.Get<TimeProvider>());
        using var both = CancellationTokenSource.CreateLinkedTokenSource(stopping, deadline.Token);
        long? failedAt = null;
        try
        {
            if (watch is not null)
            {
                await reporter.WhenLostAsync(watch.Target.Losses, both.Token).ConfigureAwait(false);
                failedAt = reporter.LostAt(watch.Target.Losses + 1);
            }

            PageReadiness page = await ServiceLookup.Get<ApplicationPageWatch>().WhenReadyAfterAsync(reporter.LastLostAt ?? long.MinValue, both.Token).ConfigureAwait(false);
            return new RecoveryEvidence(IStatus.WebEngineGraphics, failedAt, page.ReadyAt, page.PageRevision);
        }
        catch (OperationCanceledException late) when (deadline.IsCancellationRequested && !stopping.IsCancellationRequested)
        {
            throw new TimeoutException(Missing(watch, failedAt, reporter, late), late);
        }
    }

    // The condition still missing at the timeout: the watched process's end, a live graphics process, or what the page
    // shown still needs.
    private static string Missing(Watch? watch, long? failedAt, GraphicsProcessReporter reporter, OperationCanceledException late)
    {
        if (watch is not null && failedAt is null)
        {
            return string.Create(CultureInfo.InvariantCulture, $"the loss of gpu process {watch.Target.Process} it asked to fail");
        }

        return reporter.Announcements > 0 && reporter.Current == 0 ? "a live graphics process" : late.Message;
    }

    /// <summary>A crash's watch: the graphics process it asked to fail. It holds no resource.</summary>
    /// <param name="target">The process, with the ends seen before it.</param>
    private sealed class Watch(GraphicsTarget target) : RecoveryWatch
    {
        /// <summary>Gets the process the crash asked to fail.</summary>
        internal GraphicsTarget Target => target;

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
        }
    }
}
