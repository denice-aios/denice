// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;

namespace Denice.Desktop.Browser;

/// <summary>
/// One request of an execution to the page, waiting for the browser's thread (<see cref="PageModuleCalls"/>): a call of one
/// of the Diagnostics module's operations, or a press at a point of the page an earlier call answered on. Once submitted it
/// belongs to the page shown then (its count and its application-page revision). Its completion is set once, from any
/// thread: the module's answer, the press made, or why it failed.
/// </summary>
internal sealed class PageCall
{
    private readonly TaskCompletionSource<PageAnswer> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private PageCall(Guid execution, PageOperation? operation, JsonObject? arguments, long page, PagePoint point)
    {
        Execution = execution;
        Operation = operation;
        Arguments = arguments;
        Page = page;
        Point = point;
    }

    /// <summary>Gets the execution the request belongs to.</summary>
    internal Guid Execution { get; }

    /// <summary>Gets the module operation called, or <see langword="null"/> for a press.</summary>
    internal PageOperation? Operation { get; }

    /// <summary>Gets the operation's arguments, or <see langword="null"/> for a press.</summary>
    internal JsonObject? Arguments { get; }

    /// <summary>Gets the point a press presses.</summary>
    internal PagePoint Point { get; }

    /// <summary>
    /// Gets the page the request belongs to: for a press, the page whose answer gave its point; for a call, the page shown
    /// when it was submitted (0 before).
    /// </summary>
    internal long Page { get; private set; }

    /// <summary>Gets the application-page revision of the page a call was submitted to.</summary>
    internal long Revision { get; private set; }

    /// <summary>Gets the request's completion.</summary>
    internal Task<PageAnswer> Done => _done.Task;

    /// <summary>Gets a value indicating whether the request has ended: answered, failed or abandoned.</summary>
    internal bool Ended => _done.Task.IsCompleted;

    /// <summary>Makes a call of one of the module's operations.</summary>
    /// <param name="execution">The execution.</param>
    /// <param name="operation">The operation.</param>
    /// <param name="arguments">Its arguments, the execution among them.</param>
    /// <returns>The call.</returns>
    internal static PageCall Of(Guid execution, PageOperation operation, JsonObject arguments) => new(execution, operation, arguments, 0, default);

    /// <summary>Makes a press of the left button at a point of a page.</summary>
    /// <param name="execution">The execution.</param>
    /// <param name="page">The page whose answer gave the point.</param>
    /// <param name="point">The point.</param>
    /// <returns>The press.</returns>
    internal static PageCall Press(Guid execution, long page, PagePoint point) => new(execution, operation: null, arguments: null, page, point);

    /// <summary>The call was submitted to a page.</summary>
    /// <param name="page">The page's count.</param>
    /// <param name="revision">Its application-page revision.</param>
    internal void Submitted(long page, long revision)
    {
        Page = page;
        Revision = revision;
    }

    /// <summary>Ends the request with its answer.</summary>
    /// <param name="answer">The answer.</param>
    internal void Answer(JsonObject answer) => _done.TrySetResult(new PageAnswer(answer, Page));

    /// <summary>Ends the request with why it failed.</summary>
    /// <param name="reason">Why, as a sentence.</param>
    internal void Fail(string reason) => _done.TrySetException(new InvalidOperationException(reason));

    /// <summary>Ends the request because its caller stopped waiting for it.</summary>
    /// <param name="stopping">The caller's stop.</param>
    internal void Abandon(CancellationToken stopping) => _done.TrySetCanceled(stopping);
}
