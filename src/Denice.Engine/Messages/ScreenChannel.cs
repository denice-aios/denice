// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Denice.Abstractions.Contracts;

namespace Denice.Engine.Messages;

/// <summary>
/// The core's end of the typed, versioned core↔screen message channel, served as the application server's WebSocket
/// endpoint "screen" (<see cref="Endpoint"/>): only the application page may connect, with the run's token. Every
/// connection first receives the welcome (the protocol version and the catalogue's schemas), then every retained event's
/// last body, in the order they were first published. The core publishes events to every connected screen, asks the
/// newest screen its requests (waiting for one to connect), and answers the screen's requests and hears its events
/// through the handlers it registers. Every body is checked against its contract on the way in; an envelope that cannot
/// be handled is refused with an error envelope and noted. A connection's events, responses and errors are handled in
/// order, one at a time; a request the screen asks is answered alongside them, so its handler may itself ask the same
/// screen. What the connection sends goes out in order from one queue.
/// </summary>
public sealed class ScreenChannel
{
    /// <summary>The endpoint's name, its path segment on the application server.</summary>
    public const string EndpointName = "screen";

    private readonly MessageCatalogue _catalogue;
    private readonly TimeProvider _clock;
    private readonly Action<string>? _note;
    private readonly string _welcome;
    private readonly Lock _gate = new();
    private readonly List<Link> _links = [];
    private readonly List<string> _retainedOrder = [];
    private readonly Dictionary<string, string> _retained = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<JsonObject, CancellationToken, Task<JsonObject>>> _handlers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Action<JsonObject>> _listeners = new(StringComparer.Ordinal);
    private TaskCompletionSource<Link> _nextLink = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _requests;

    private ScreenChannel(MessageCatalogue catalogue, TimeProvider clock, string token, Action<string>? note)
    {
        _catalogue = catalogue;
        _clock = clock;
        _note = note;
        _welcome = Serialize(new Envelope(ScreenProtocol.Version, MessageKind.Welcome, Body: catalogue.Describe()));
        Endpoint = ScreenEndpoint.Create(this, token);
    }

    /// <summary>Gets the channel as the application server's WebSocket endpoint "screen", which only the application page may reach.</summary>
    public IApplicationEndpoint Endpoint { get; }

    /// <summary>Creates the channel over <see cref="ScreenProtocol.Catalogue"/>.</summary>
    /// <param name="clock">The injected clock, which a request's wait for a screen runs on.</param>
    /// <param name="token">The run's secret, which the page reads from the server's token route.</param>
    /// <param name="note">Hears each envelope the channel refused, and each error the screen reported; null for none.</param>
    /// <returns>The channel; attach its <see cref="Endpoint"/> to the application session.</returns>
    public static ScreenChannel Create(TimeProvider clock, string token, Action<string>? note) => Create(ScreenProtocol.Catalogue, clock, token, note);

    /// <summary>
    /// Sends an event to every connected screen. A retained event's body is also kept, replacing the last one, and sent to
    /// each screen that connects later.
    /// </summary>
    /// <typeparam name="TBody">The body's type.</typeparam>
    /// <param name="message">The event, which the core sends.</param>
    /// <param name="body">The body.</param>
    public void Publish<TBody>(EventMessage<TBody> message, TBody body)
    {
        Require(message, MessageSide.Core);
        string text = Serialize(new Envelope(ScreenProtocol.Version, MessageKind.Event, Name: message.Name, Body: message.Write(body)));
        lock (_gate)
        {
            if (message.Retained)
            {
                if (_retained.TryAdd(message.Name, text))
                {
                    _retainedOrder.Add(message.Name);
                }
                else
                {
                    _retained[message.Name] = text;
                }
            }

            foreach (Link link in _links)
            {
                _ = link.TrySend(text);
            }
        }
    }

    /// <summary>
    /// Asks the newest connected screen, waiting for a screen to connect when none is, and returns its reply.
    /// </summary>
    /// <typeparam name="TBody">The body's type.</typeparam>
    /// <typeparam name="TReply">The reply's type.</typeparam>
    /// <param name="message">The request, which the core asks.</param>
    /// <param name="body">The body.</param>
    /// <param name="cancellation">Cancels the wait; the caller's bound.</param>
    /// <returns>The reply.</returns>
    /// <exception cref="MessageException">The screen refused it, its reply does not match its schema, or the screen disconnected first.</exception>
    /// <exception cref="OperationCanceledException">The wait was cancelled.</exception>
    public async Task<TReply> RequestAsync<TBody, TReply>(RequestMessage<TBody, TReply> message, TBody body, CancellationToken cancellation)
    {
        Require(message, MessageSide.Core);
        long id = Interlocked.Increment(ref _requests);
        string text = Serialize(new Envelope(ScreenProtocol.Version, MessageKind.Request, id, message.Name, message.Write(body)));
        while (true)
        {
            Link link = await NewestAsync(cancellation).ConfigureAwait(false);
            if (!link.TryAsk(id, text, out Task<JsonObject> answer))
            {
                // That screen disconnected after it was chosen; ask the next one.
                continue;
            }

            JsonObject reply;
            await using (cancellation.Register(() => link.Forget(id, cancellation)).ConfigureAwait(false))
            {
                reply = await answer.ConfigureAwait(false);
            }

            return message.ReadReply(reply);
        }
    }

    /// <summary>Hears an event the screen sends, until the returned handle is disposed; one listener per event.</summary>
    /// <typeparam name="TBody">The body's type.</typeparam>
    /// <param name="message">The event, which the screen sends.</param>
    /// <param name="listener">Called with each body, in order, on the connection's thread.</param>
    /// <returns>A handle; disposing it stops listening.</returns>
    public IDisposable On<TBody>(EventMessage<TBody> message, Action<TBody> listener)
    {
        Require(message, MessageSide.Screen);
        ArgumentNullException.ThrowIfNull(listener);
        return Register(_listeners, message.Name, body => listener(message.Read(body)));
    }

    /// <summary>Answers a request the screen asks, until the returned handle is disposed; one handler per request.</summary>
    /// <typeparam name="TBody">The body's type.</typeparam>
    /// <typeparam name="TReply">The reply's type.</typeparam>
    /// <param name="message">The request, which the screen asks.</param>
    /// <param name="handler">
    /// Answers one body; throws <see cref="MessageException"/> to refuse it. It may ask the same screen; its token is
    /// cancelled when the connection ends.
    /// </param>
    /// <returns>A handle; disposing it stops answering.</returns>
    public IDisposable Handle<TBody, TReply>(RequestMessage<TBody, TReply> message, Func<TBody, CancellationToken, Task<TReply>> handler)
    {
        Require(message, MessageSide.Screen);
        ArgumentNullException.ThrowIfNull(handler);
        return Register(_handlers, message.Name, async (body, cancellation) => message.WriteReply(await handler(message.Read(body), cancellation).ConfigureAwait(false)));
    }

    /// <summary>Creates the channel over a catalogue.</summary>
    /// <param name="catalogue">Every message the channel carries.</param>
    /// <param name="clock">The injected clock, which a request's wait for a screen runs on.</param>
    /// <param name="token">The run's secret.</param>
    /// <param name="note">Hears each refused envelope and each reported error; null for none.</param>
    /// <returns>The channel.</returns>
    internal static ScreenChannel Create(MessageCatalogue catalogue, TimeProvider clock, string token, Action<string>? note)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentException.ThrowIfNullOrEmpty(token);
        return new ScreenChannel(catalogue, clock, token, note);
    }

    /// <summary>Runs one accepted connection: the welcome and the retained events, then every envelope in order.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="cancellation">Cancelled on detach or when the server attempt stops.</param>
    /// <returns>A task that completes once the screen has closed the connection.</returns>
    internal async Task RunAsync(IApplicationConnection connection, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var link = new Link();
        lock (_gate)
        {
            _ = link.TrySend(_welcome);
            foreach (string name in _retainedOrder)
            {
                _ = link.TrySend(_retained[name]);
            }

            _links.Add(link);
            _nextLink.TrySetResult(link);
            _nextLink = new TaskCompletionSource<Link>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        using var ending = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        Task sending = link.SendAllAsync(connection, ending.Token);
        List<Task> answering = [];
        try
        {
            while (await connection.ReceiveAsync(ending.Token).ConfigureAwait(false) is { } text)
            {
                Task handled = Receive(link, text, ending.CancelAsync, ending.Token);
                if (!handled.IsCompletedSuccessfully)
                {
                    _ = answering.RemoveAll(task => task.IsCompletedSuccessfully);
                    answering.Add(handled);
                }
            }
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            // A handler failed unexpectedly and ended the connection; its exception is thrown below.
        }
        finally
        {
            lock (_gate)
            {
                _ = _links.Remove(link);
            }

            link.Close();
            await ending.CancelAsync().ConfigureAwait(false);
            await sending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await Task.WhenAll(answering).ConfigureAwait(false);
        }
    }

    private static string Serialize(Envelope envelope) => JsonSerializer.Serialize(envelope, ScreenJson.Default.Envelope);

    private static Envelope? Parse(string text)
    {
        try
        {
            return JsonSerializer.Deserialize(text, ScreenJson.Default.Envelope);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void Require(MessageType message, MessageSide from)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!_catalogue.Contains(message))
        {
            throw new ArgumentException($"{message.Name} is not in this channel's catalogue.", nameof(message));
        }

        if (message.From != from)
        {
            throw new ArgumentException($"{message.Name} is not sent from this side of the channel.", nameof(message));
        }
    }

    private Registration Register<T>(Dictionary<string, T> registry, string name, T entry)
    {
        lock (_gate)
        {
            if (!registry.TryAdd(name, entry))
            {
                throw new InvalidOperationException($"{name} already has its one handler.");
            }
        }

        return new Registration(() =>
        {
            lock (_gate)
            {
                _ = registry.Remove(name);
            }
        });
    }

    private Task<Link> NewestAsync(CancellationToken cancellation)
    {
        lock (_gate)
        {
            return _links.Count > 0 ? Task.FromResult(_links[^1]) : _nextLink.Task.WaitAsync(Timeout.InfiniteTimeSpan, _clock, cancellation);
        }
    }

    /// <summary>
    /// Handles one envelope from the screen. A response, an error and an event are handled here, in order; a request is
    /// answered without holding up the envelopes after it, so its handler may itself ask the same screen and hear the
    /// answer.
    /// </summary>
    /// <returns>The request's answering, which the connection waits for before it ends; a completed task for any other envelope.</returns>
    private Task Receive(Link link, string text, Func<Task> end, CancellationToken ending)
    {
        if (Parse(text) is not { } envelope)
        {
            Refuse(link, null, MessageFaults.BadEnvelope, "The screen sent text that is not an envelope.");
            return Task.CompletedTask;
        }

        if (envelope.V != ScreenProtocol.Version)
        {
            Refuse(link, envelope.Id, MessageFaults.UnsupportedVersion, string.Create(CultureInfo.InvariantCulture, $"The screen speaks protocol {envelope.V}; this build speaks {ScreenProtocol.Version}."));
            return Task.CompletedTask;
        }

        if (!envelope.IsWellFormed || envelope.Kind == MessageKind.Welcome)
        {
            Refuse(link, envelope.Kind == MessageKind.Request ? envelope.Id : null, MessageFaults.BadEnvelope, $"The screen sent a {envelope.Kind} envelope without exactly the fields it needs.");
            return Task.CompletedTask;
        }

        switch (envelope.Kind)
        {
            case MessageKind.Response:
                if (!link.Answer(envelope.Id!.Value, envelope.Body!))
                {
                    Refuse(link, null, MessageFaults.UnknownRequest, string.Create(CultureInfo.InvariantCulture, $"The screen answered request {envelope.Id}, which is not waiting."));
                }

                break;
            case MessageKind.Error:
                MessageFault fault = envelope.Error!;
                if (envelope.Id is not { } id || !link.Fail(id, new MessageException(fault.Code, fault.Message)))
                {
                    _note?.Invoke($"screen channel: the screen reported {fault.Code}: {fault.Message}");
                }

                break;
            case MessageKind.Event:
                Hear(link, envelope);
                break;
            default:
                return AnswerAsync(link, envelope, end, ending);
        }

        return Task.CompletedTask;
    }

    private void Hear(Link link, Envelope envelope)
    {
        if (Find(_listeners, envelope.Name!, MessageKind.Event) is not { } listener)
        {
            Refuse(link, null, MessageFaults.UnknownMessage, $"The screen sent the event {envelope.Name}, which nothing on the core hears.");
            return;
        }

        try
        {
            listener(envelope.Body!);
        }
        catch (MessageException refused)
        {
            Refuse(link, null, refused.Code, refused.Message);
        }
    }

    /// <summary>
    /// Answers one request the screen asked. A handler that refuses it is sent as an error; one stopped because the
    /// connection ended answers nothing; any other failure ends the connection and is thrown from it.
    /// </summary>
    private async Task AnswerAsync(Link link, Envelope envelope, Func<Task> end, CancellationToken ending)
    {
        if (Find(_handlers, envelope.Name!, MessageKind.Request) is not { } handler)
        {
            Refuse(link, envelope.Id, MessageFaults.UnknownMessage, $"The screen asked {envelope.Name}, which nothing on the core answers.");
            return;
        }

        JsonObject reply;
        try
        {
            reply = await handler(envelope.Body!, ending).ConfigureAwait(false);
        }
        catch (MessageException refused)
        {
            Refuse(link, envelope.Id, refused.Code, refused.Message);
            return;
        }
        catch (OperationCanceledException) when (ending.IsCancellationRequested)
        {
            // The connection ended first: there is no screen left to answer.
            return;
        }
        catch
        {
            await end().ConfigureAwait(false);
            throw;
        }

        _ = link.TrySend(Serialize(new Envelope(ScreenProtocol.Version, MessageKind.Response, envelope.Id, Body: reply)));
    }

    /// <summary>The core's handler of a message the screen sends, when the catalogue declares it and one is registered.</summary>
    private T? Find<T>(Dictionary<string, T> registry, string name, MessageKind kind)
        where T : class
    {
        if (!_catalogue.TryFind(name, MessageSide.Screen, kind, out _))
        {
            return null;
        }

        lock (_gate)
        {
            return registry.GetValueOrDefault(name);
        }
    }

    private void Refuse(Link link, long? id, string code, string message)
    {
        _note?.Invoke($"screen channel: refused ({code}): {message}");
        _ = link.TrySend(Serialize(new Envelope(ScreenProtocol.Version, MessageKind.Error, id, Error: new MessageFault(code, message))));
    }

    /// <summary>One connected screen: its outgoing queue and the core's requests it has not answered yet.</summary>
    private sealed class Link
    {
        private readonly Lock _gate = new();
        private readonly Channel<string> _outbox = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
        private readonly Dictionary<long, TaskCompletionSource<JsonObject>> _waiting = [];
        private bool _closed;

        /// <summary>Queues an envelope to send; false once the link is closed.</summary>
        internal bool TrySend(string text) => _outbox.Writer.TryWrite(text);

        /// <summary>Queues a request; false once the link is closed.</summary>
        internal bool TryAsk(long id, string text, out Task<JsonObject> answer)
        {
            var waiting = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            answer = waiting.Task;
            lock (_gate)
            {
                if (_closed)
                {
                    return false;
                }

                _waiting.Add(id, waiting);
                return TrySend(text);
            }
        }

        /// <summary>Completes a waiting request with its reply; false when none is waiting under the id.</summary>
        internal bool Answer(long id, JsonObject reply) => Take(id)?.TrySetResult(reply) ?? false;

        /// <summary>Fails a waiting request; false when none is waiting under the id.</summary>
        internal bool Fail(long id, MessageException error) => Take(id)?.TrySetException(error) ?? false;

        /// <summary>Stops waiting for a request whose asker cancelled.</summary>
        internal void Forget(long id, CancellationToken cancellation) => Take(id)?.TrySetCanceled(cancellation);

        /// <summary>Sends every queued envelope, in order, until the link closes or the token is cancelled.</summary>
        internal async Task SendAllAsync(IApplicationConnection connection, CancellationToken cancellation)
        {
            await foreach (string text in _outbox.Reader.ReadAllAsync(cancellation).ConfigureAwait(false))
            {
                await connection.SendAsync(text, cancellation).ConfigureAwait(false);
            }
        }

        /// <summary>Closes the link: nothing more is queued, and every waiting request fails as disconnected.</summary>
        internal void Close()
        {
            List<TaskCompletionSource<JsonObject>> waiting;
            lock (_gate)
            {
                _closed = true;
                waiting = [.. _waiting.Values];
                _waiting.Clear();
            }

            _ = _outbox.Writer.TryComplete();
            foreach (TaskCompletionSource<JsonObject> answer in waiting)
            {
                _ = answer.TrySetException(new MessageException(MessageFaults.Disconnected, "The screen disconnected before it answered."));
            }
        }

        private TaskCompletionSource<JsonObject>? Take(long id)
        {
            lock (_gate)
            {
                return _waiting.Remove(id, out TaskCompletionSource<JsonObject>? answer) ? answer : null;
            }
        }
    }

    /// <summary>A handler's registration; disposing it removes the handler.</summary>
    private sealed class Registration(Action remove) : IDisposable
    {
        private Action? _remove = remove;

        /// <inheritdoc />
        public void Dispose() => Interlocked.Exchange(ref _remove, null)?.Invoke();
    }
}
