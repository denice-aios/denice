// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Startup;

namespace Denice.Desktop.Browser;

/// <summary>
/// The browser's side of the Diagnostics module's calls: requests made on any thread (<see cref="CallAsync"/>,
/// <see cref="PressAsync"/>) wait here for the browser's thread, the CEF UI thread, which submits them in its pump
/// (<see cref="Pump"/>) through the browser's in-process DevTools (<see cref="IBrowserView.Evaluate"/>) and observes their
/// results with the observer it registers on that browser and closes with it. A call waits while no page is loaded; it
/// then belongs to the page shown, counted from the browser and its documents (<see cref="BrowserState.Documents"/>), and
/// to that page's application-page revision. Its answer counts only when it is the result of that very submission (its
/// callback identifier), from the same execution, on the same page and revision still shown. Refused: a submission DevTools
/// did not accept (identifier 0), a result with an exception or an error, and a call on a page that was replaced or lost
/// before it answered; the replaced page's objects went with it. Releasing an execution (<see cref="Release"/>) fails what
/// it still waits for and has the page stop its sources and close its contexts. Thread-safe.
/// One per process, as the browser is, made only in the assembly's Register method.
/// </summary>
internal sealed class PageModuleCalls
{
    private readonly Lock _gate = new();
    private readonly Queue<PageCall> _asked = new();
    private readonly List<PageCall> _live = [];
    private readonly HashSet<Guid> _executions = [];
    private readonly HashSet<Guid> _released = [];

    // The browser's thread's own: the calls submitted, by their callback identifier, and the page they went to.
    private readonly Dictionary<int, PageCall> _submitted = [];
    private BrowserHandle? _observed;
    private IDisposable? _observation;
    private int _documents;
    private long _page;

    /// <summary>
    /// Initializes a new instance of the <see cref="PageModuleCalls"/> class: no page yet. Made only in the assembly's
    /// Register method.
    /// </summary>
    internal PageModuleCalls()
    {
    }

    /// <summary>Calls one of the module's operations in the page, once a page is loaded.</summary>
    /// <param name="execution">The execution the call belongs to.</param>
    /// <param name="operation">The operation.</param>
    /// <param name="arguments">Its arguments; the execution is added to them.</param>
    /// <param name="stopping">Abandons the call.</param>
    /// <returns>The module's answer.</returns>
    internal Task<PageAnswer> CallAsync(Guid execution, PageOperation operation, JsonObject arguments, CancellationToken stopping)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        arguments["execution"] = execution.ToString();
        return Ask(PageCall.Of(execution, operation, arguments), stopping);
    }

    /// <summary>
    /// Presses the left button at a point of a page, with the pointer moved there first, as a person's press arrives: only
    /// while that page is still the one shown.
    /// </summary>
    /// <param name="execution">The execution the press belongs to.</param>
    /// <param name="page">The page whose answer gave the point (<see cref="PageAnswer.Page"/>).</param>
    /// <param name="point">The point.</param>
    /// <param name="stopping">Abandons the press.</param>
    /// <returns>A task that completes once the press was delivered.</returns>
    internal Task PressAsync(Guid execution, long page, PagePoint point, CancellationToken stopping) =>
        Ask(PageCall.Press(execution, page, point), stopping);

    /// <summary>
    /// Releases an execution: every request of it still waiting fails, and, when it called the page at all, the page stops
    /// its sources and closes its contexts. Releasing again does nothing.
    /// </summary>
    /// <param name="execution">The execution.</param>
    internal void Release(Guid execution)
    {
        List<PageCall> waiting;
        lock (_gate)
        {
            // Released for good: a call of this execution asked later, even one that passed its cancellation check before
            // this release took the lock, is refused, so a released execution is never reopened in the page.
            _ = _released.Add(execution);
            if (!_executions.Remove(execution))
            {
                return;
            }

            waiting = [.. _live.Where(call => call.Execution == execution)];
            _ = _live.RemoveAll(call => call.Execution == execution);
            PageCall release = PageCall.Of(execution, PageOperation.Release, new JsonObject { ["execution"] = execution.ToString() });

            // Nobody waits for the page's release; a release the closing browser never ran is not a failure to report.
            _ = release.Done.ContinueWith(static done => done.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            _asked.Enqueue(release);
        }

        foreach (PageCall call in waiting)
        {
            call.Fail("The execution was released before the page answered.");
        }
    }

    /// <summary>
    /// The browser's thread's turn: follows the page shown, ending every call the page shown before had not answered and
    /// moving the DevTools observer to a new browser; then submits the waiting requests while a page is loaded, or fails them
    /// while the browser closes.
    /// </summary>
    /// <param name="state">The browser's state.</param>
    /// <param name="live">Whether the browser is live: not closing and not being replaced.</param>
    internal void Pump(BrowserState state, bool live)
    {
        ArgumentNullException.ThrowIfNull(state);
        Follow(state, live ? state.Browser : null);
        while (Next(state) is { } call)
        {
            Submit(state, call);
        }
    }

    /// <summary>The browser has closed for good: the observer is closed and every request fails.</summary>
    internal void Close()
    {
        Follow(state: null, browser: null);
        List<PageCall> waiting;
        lock (_gate)
        {
            waiting = [.. _live, .. _asked];
            _live.Clear();
            _asked.Clear();
            _executions.Clear();
        }

        foreach (PageCall call in waiting)
        {
            call.Fail("The browser closed before the page answered.");
        }
    }

    /// <summary>One DevTools result, on the browser's thread: the answer of the call submitted under its identifier.</summary>
    /// <param name="state">The browser's state.</param>
    /// <param name="id">The call's callback identifier.</param>
    /// <param name="success">Whether the method succeeded.</param>
    /// <param name="json">The result, or the error.</param>
    internal void Answered(BrowserState state, int id, bool success, string json)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!_submitted.Remove(id, out PageCall? call))
        {
            return;
        }

        Forget(call);
        if (call.Operation is PageOperation.LeadPrepare or PageOperation.LeadStart)
        {
            LeadAnswered(call.Operation == PageOperation.LeadPrepare ? "prepare" : "start", success, json);
        }

        if (!ReferenceEquals(state.Browser, _observed) || state.Documents != _documents || call.Page != _page)
        {
            call.Fail("The page was replaced before it answered.");
            return;
        }

        if (Refusal(state, call, success, json, out JsonObject? answer) is { } refused)
        {
            call.Fail(refused);
            return;
        }

        call.Answer(answer!);
    }

    // The startup lead's timing on the run's clock. Only numbers the module itself measured are written, never the page's text.
    private static void LeadAnswered(string step, bool success, string json)
    {
        double? received = null;
        double? started = null;
        try
        {
            JsonNode? value = JsonNode.Parse(json)?["result"]?["value"];
            received = value?["receivedMs"] is JsonValue r && r.TryGetValue(out double receivedMs) ? receivedMs : null;
            string done = string.Equals(step, "prepare", StringComparison.Ordinal) ? "preparedMs" : "startedMs";
            started = value?[done] is JsonValue s && s.TryGetValue(out double doneMs) ? doneMs : null;
        }
        catch (JsonException)
        {
            // An answer that is not JSON has no timing; Answered refuses it with its own reason.
            received = null;
        }

        string preparation = received is { } from && started is { } to ? (to - from).ToString("F1", CultureInfo.InvariantCulture) : "none";
        PageLeadIn.Line($"{step}-answered success={(success ? "true" : "false")} page-ms={preparation}");
    }

    // Why an answer does not count, or null with the module's answer: DevTools' error, the expression's exception, or an
    // answer of another execution or revision, or for a revision no longer shown.
    private static string? Refusal(BrowserState state, PageCall call, bool success, string json, out JsonObject? answer)
    {
        answer = null;
        JsonNode? result;
        try
        {
            result = JsonNode.Parse(json);
        }
        catch (JsonException error)
        {
            return "The page's answer is not JSON: " + error.Message;
        }

        if (!success)
        {
            return "DevTools refused the call: " + (result?["message"]?.ToString() ?? json);
        }

        if (result?["exceptionDetails"] is { } exception)
        {
            return "The page failed: " + (exception["exception"]?["description"]?.ToString() ?? exception["text"]?.ToString() ?? exception.ToJsonString());
        }

        if (result?["result"]?["value"] is not JsonObject value)
        {
            return "The page answered no value: " + json;
        }

        string? execution = value["execution"] is JsonValue text && text.TryGetValue(out string? given) ? given : null;
        long? revision = value["revision"] is JsonValue number && number.TryGetValue(out long read) ? read : null;
        long shown = ApplicationPageRevision.In(state.Requested);
        if (!string.Equals(execution, call.Execution.ToString(), StringComparison.Ordinal))
        {
            return string.Create(CultureInfo.InvariantCulture, $"The page answered for execution {execution ?? "none"}, not {call.Execution}.");
        }

        if (revision != call.Revision || shown != call.Revision)
        {
            return string.Create(CultureInfo.InvariantCulture, $"The page answered for revision {revision?.ToString(CultureInfo.InvariantCulture) ?? "none"} while revision {call.Revision} was asked and revision {shown} is shown.");
        }

        answer = value;
        return null;
    }

    private Task<PageAnswer> Ask(PageCall call, CancellationToken stopping)
    {
        if (stopping.IsCancellationRequested)
        {
            return Task.FromCanceled<PageAnswer>(stopping);
        }

        lock (_gate)
        {
            if (_released.Contains(call.Execution))
            {
                return Task.FromException<PageAnswer>(new InvalidOperationException("The execution was released; it never calls the page again."));
            }

            _ = _executions.Add(call.Execution);
            _live.Add(call);
            _asked.Enqueue(call);
        }

        return Abandoned(call, stopping);
    }

    private async Task<PageAnswer> Abandoned(PageCall call, CancellationToken stopping)
    {
        await using (stopping.Register(() => call.Abandon(stopping)).ConfigureAwait(false))
        {
            try
            {
                return await call.Done.ConfigureAwait(false);
            }
            finally
            {
                Forget(call);
            }
        }
    }

    private void Forget(PageCall call)
    {
        lock (_gate)
        {
            _ = _live.Remove(call);
        }
    }

    // The next request to submit now: none while no page is loaded (they wait for one); each one already ended is dropped.
    private PageCall? Next(BrowserState state)
    {
        lock (_gate)
        {
            while (_asked.TryPeek(out PageCall? call))
            {
                if (call.Ended)
                {
                    _ = _asked.Dequeue();
                    continue;
                }

                return _observed is not null && state.Ready ? _asked.Dequeue() : null;
            }

            return null;
        }
    }

    private void Submit(BrowserState state, PageCall call)
    {
        IBrowserView view = ServiceLookup.Get<IBrowserView>();
        if (call.Operation is not { } operation)
        {
            if (call.Page != _page)
            {
                call.Fail("The page was replaced before it was pressed.");
                return;
            }

            view.MouseMove(_observed!, call.Point.X, call.Point.Y, false);
            view.MouseClick(_observed!, call.Point.X, call.Point.Y, 0, false, 1);
            view.MouseClick(_observed!, call.Point.X, call.Point.Y, 0, true, 1);
            call.Answer(new JsonObject());
            return;
        }

        call.Submitted(_page, ApplicationPageRevision.In(state.Requested));
        if (operation is PageOperation.LeadPrepare or PageOperation.LeadStart)
        {
            PageLeadIn.Line(operation == PageOperation.LeadPrepare ? "prepare-submitting" : "start-submitting");
        }

        int id = view.Evaluate(_observed!, PageModule.Expression(operation, call.Arguments!));
        if (operation is PageOperation.LeadPrepare or PageOperation.LeadStart)
        {
            PageLeadIn.Line(operation == PageOperation.LeadPrepare ? "prepare-submitted" : "start-submitted");
        }

        if (id == 0)
        {
            call.Fail("DevTools did not accept the call (submission identifier 0).");
            return;
        }

        _submitted[id] = call;
    }

    // Follows the browser and its document: a change is a new page, and every call the old one had not answered fails; a
    // new browser gets the observer, which leaves the old one.
    private void Follow(BrowserState? state, BrowserHandle? browser)
    {
        int documents = state?.Documents ?? 0;
        if (ReferenceEquals(browser, _observed) && documents == _documents)
        {
            return;
        }

        _page++;
        _documents = documents;
        foreach (PageCall lost in _submitted.Values)
        {
            lost.Fail(browser is null ? "The page was lost before it answered." : "The page was replaced before it answered.");
            Forget(lost);
        }

        _submitted.Clear();
        if (ReferenceEquals(browser, _observed))
        {
            return;
        }

        _observation?.Dispose();
        _observation = null;
        _observed = browser;
        if (browser is not null && state is not null)
        {
            _observation = ServiceLookup.Get<IBrowserView>().ObserveDevTools(browser, (id, success, json) => state.Contain(() => Answered(state, id, success, json)));
        }
    }
}
