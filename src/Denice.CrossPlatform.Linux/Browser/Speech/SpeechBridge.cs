// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json;
using System.Text.Json.Nodes;
using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Browser;
using Denice.Desktop;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// DENICE's side of the Linux extension speech engine (linux-speech-route), served as the WebSocket endpoint "speech"
/// (<see cref="Endpoint"/>) that the desktop run attaches to the application server. The bundled extension's worker
/// connects from its pinned origin with the run's token and sends chrome.ttsEngine's onSpeak, onPause, onResume and onStop as JSON text messages (op speak, pause,
/// resume, stop), its reports as op log, and op keepalive every 20 s. On each connection the bridge first sends the
/// engine's voices; the engine synthesizes each utterance into the mixer's speech queue, and the bridge pushes the
/// utterance's events as the mix reaches them: start once the first sample is mixed, each word once the sample at its
/// offset is mixed, end after the last sample, then finished. Pause holds the speech queue and is sent once the mix is
/// silent; resume releases it; stop discards the queued speech and cancels the engine, and Chromium itself fires
/// interrupted for the stopped utterance. An utterance whose connection ends is stopped; the worker ends it with an error.
/// </summary>
internal sealed class SpeechBridge
{
    /// <summary>The endpoint's name, its path segment on the application server.</summary>
    internal const string EndpointName = "speech";

    /// <summary>How often a connection with an utterance under way looks for due events.</summary>
    internal static readonly TimeSpan PumpStep = TimeSpan.FromMilliseconds(1);

    private readonly ISpeechEngine _engine;
    private readonly MixerCore _mixer;
    private readonly TimeProvider _clock;
    private readonly ISpeechBridgeObserver? _observer;
    private readonly Lock _gate = new();
    private SpeechUtterance? _current;
    private int _sequence;
    private bool _stopped;

    /// <summary>Initializes a new instance of the <see cref="SpeechBridge"/> class.</summary>
    /// <param name="engine">The speech engine.</param>
    /// <param name="mixer">The started browser mixer whose speech queue plays the utterances.</param>
    /// <param name="clock">The injected clock, the mixer's host time base.</param>
    /// <param name="observer">Sees the connections' traffic, or null.</param>
    internal SpeechBridge(ISpeechEngine engine, MixerCore mixer, TimeProvider clock, ISpeechBridgeObserver? observer)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(mixer);
        ArgumentNullException.ThrowIfNull(clock);
        _engine = engine;
        _mixer = mixer;
        _clock = clock;
        _observer = observer;
    }

    /// <summary>Gets the bridge as the application server's WebSocket endpoint "speech" for one run.</summary>
    /// <param name="token">The run's secret, which the extension reads from the application page.</param>
    /// <returns>The endpoint, which allows only the pinned extension's origin.</returns>
    internal IApplicationEndpoint Endpoint(string token) => SpeechEndpoint.Create(this, token);

    /// <summary>Runs one accepted connection: the voices first, then each message handled and each due event pushed.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="cancellation">Cancelled on detach or when the server attempt stops.</param>
    /// <returns>A task that completes once the peer has closed; the connection's utterance is stopped.</returns>
    internal async Task RunAsync(IApplicationConnection connection, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(connection);
        Link link = Open();
        try
        {
            await connection.SendAsync(link.Voices(), cancellation).ConfigureAwait(false);
            Task<string?> receiving = Receive(connection, cancellation);
            while (true)
            {
                foreach (string due in link.TakeDue())
                {
                    await connection.SendAsync(due, cancellation).ConfigureAwait(false);
                }

                // While an utterance is under way its events are looked for every millisecond; otherwise only a message wakes.
                if (link.Busy && await Task.WhenAny(receiving, Task.Delay(PumpStep, _clock, cancellation)).ConfigureAwait(false) != receiving)
                {
                    continue;
                }

                if (await receiving.ConfigureAwait(false) is not { } message)
                {
                    return;
                }

                if (link.Handle(message) is { } reply)
                {
                    await connection.SendAsync(reply, cancellation).ConfigureAwait(false);
                }

                receiving = Receive(connection, cancellation);
            }
        }
        finally
        {
            link.Close();
        }
    }

    /// <summary>Starts one connection's exchange; <see cref="RunAsync"/> drives it, tests drive it directly.</summary>
    /// <returns>The connection's link.</returns>
    internal Link Open() => new(this);

    /// <summary>Ends page speech when the browser has closed: the current utterance stops and no new speech is accepted.</summary>
    internal void Stop()
    {
        bool cancel;
        lock (_gate)
        {
            cancel = StopCurrentLocked();
            _stopped = true;
        }

        if (cancel)
        {
            _engine.Cancel();
        }
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static Task<string?> Receive(IApplicationConnection connection, CancellationToken cancellation) => connection.ReceiveAsync(cancellation).AsTask();

    private double Now() => _clock.GetTimestamp() * (1000.0 / _clock.TimestampFrequency);

    private void Control(Action<SpeechUtterance> control)
    {
        lock (_gate)
        {
            if (_current is { } utterance)
            {
                control(utterance);
            }
        }
    }

    private bool StopCurrent()
    {
        lock (_gate)
        {
            return StopCurrentLocked();
        }
    }

    private bool StopCurrentLocked()
    {
        // Only an utterance that may still sound is stopped and its engine cancelled; one already over is left as it is.
        if (_current is not { Active: true } utterance)
        {
            return false;
        }

        utterance.Stop();
        _current = null;
        return true;
    }

    private void Log(JsonNode? request)
    {
        // The extension reports whether it could declare the engine's voices with pause and resume.
        if (!string.Equals(Text(request?["kind"]), "declared", StringComparison.Ordinal) || request?["details"]?["ok"] is not JsonValue ok || !ok.TryGetValue(out bool declared) || declared)
        {
            return;
        }

        _ = _mixer.Failures.Record(CallbackSites.SpeechHook, new RedirectionException("Linux page speech unavailable: the speech extension could not declare its voices: " + (Text(request["details"]?["error"]) ?? "no reason given")));
    }

    /// <summary>One connection's exchange: its messages, the utterances it started and their pushed events.</summary>
    internal sealed class Link
    {
        private readonly SpeechBridge _bridge;
        private readonly Dictionary<int, SpeechUtterance> _owned = [];

        /// <summary>Initializes a new instance of the <see cref="Link"/> class.</summary>
        /// <param name="bridge">The bridge whose speech the connection drives.</param>
        internal Link(SpeechBridge bridge) => _bridge = bridge;

        /// <summary>Gets a value indicating whether an utterance this connection started may still have events.</summary>
        internal bool Busy
        {
            get
            {
                lock (_bridge._gate)
                {
                    return _owned.Count > 0;
                }
            }
        }

        /// <summary>Gets the first message of every connection: the engine's voices, which the worker declares.</summary>
        /// <returns>The JSON message.</returns>
        internal string Voices() => new JsonObject
        {
            ["type"] = "voices",
            ["voices"] = new JsonArray([.. _bridge._engine.Voices.Select(voice => new JsonObject { ["name"] = voice.Name, ["lang"] = voice.Language })]),
        }.ToJsonString();

        /// <summary>Handles one message from the worker.</summary>
        /// <param name="message">The JSON text message.</param>
        /// <returns>A rejection to send back, or null.</returns>
        internal string? Handle(string message)
        {
            ArgumentNullException.ThrowIfNull(message);
            JsonNode? request;
            try
            {
                request = JsonNode.Parse(message);
            }
            catch (JsonException error)
            {
                return Rejected(0, "the message is not JSON: " + error.Message);
            }

            string operation = Text(request?["op"]) ?? string.Empty;
            _bridge._observer?.Received(operation, request?.DeepClone(), _bridge.Now());
            int id = Integer(request?["id"]) ?? 0;
            switch (operation)
            {
                case "speak":
                    return Speak(id, request);
                case "pause":
                    _bridge.Control(utterance => utterance.Hold(_bridge.Now()));
                    return null;
                case "resume":
                    _bridge.Control(utterance => utterance.Release(_bridge.Now()));
                    return null;
                case "stop":
                    if (_bridge.StopCurrent())
                    {
                        _bridge._engine.Cancel();
                    }

                    return null;
                case "log":
                    _bridge.Log(request);
                    return null;
                case "keepalive":
                    return null;
                default:
                    return Rejected(id, "unknown operation " + operation);
            }
        }

        /// <summary>Takes every event the mix has reached for this connection's utterances, then each one's finish.</summary>
        /// <returns>The JSON messages to push, in order.</returns>
        internal IReadOnlyList<string> TakeDue()
        {
            var due = new List<string>();
            lock (_bridge._gate)
            {
                double now = _bridge.Now();
                foreach ((int id, SpeechUtterance utterance) in _owned.ToArray())
                {
                    utterance.Pump(now);
                    while (utterance.TryTake(out SpeechEvent next))
                    {
                        var dispatch = new SpeechDispatch(++_bridge._sequence, id, next, now);
                        _bridge._observer?.Dispatched(dispatch);
                        due.Add(dispatch.ToJson().ToJsonString());
                    }

                    if (utterance.FinishReason is { } reason)
                    {
                        _ = _owned.Remove(id);
                        _bridge._current = ReferenceEquals(_bridge._current, utterance) ? null : _bridge._current;
                        due.Add(new JsonObject { ["type"] = "finished", ["id"] = id, ["reason"] = reason }.ToJsonString());
                    }
                }
            }

            return due;
        }

        /// <summary>Ends the connection's exchange: an utterance it started that may still sound is stopped.</summary>
        internal void Close()
        {
            bool cancel = false;
            lock (_bridge._gate)
            {
                if (_owned.Values.Any(utterance => ReferenceEquals(_bridge._current, utterance)))
                {
                    cancel = _bridge.StopCurrentLocked();
                    _bridge._current = null;
                }

                _owned.Clear();
            }

            if (cancel)
            {
                _bridge._engine.Cancel();
            }
        }

        private static int? Integer(JsonNode? node) => node is JsonValue value && value.TryGetValue(out int number) ? number : null;

        private static double? Number(JsonNode? node) => node is JsonValue value && value.TryGetValue(out double number) ? number : null;

        private static string Rejected(int id, string error) => new JsonObject { ["type"] = "rejected", ["id"] = id, ["error"] = error }.ToJsonString();

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031", Justification = "Any engine failure fails the utterance with its message, which the page receives as an error event and the run reports as an audio error.")]
        private string? Speak(int id, JsonNode? request)
        {
            JsonNode? options = request?["options"];
            var speech = new SpeechRequest(
                id,
                Text(request?["utterance"]) ?? string.Empty,
                Text(options?["voiceName"]) ?? string.Empty,
                Text(options?["lang"]) ?? string.Empty,
                Number(options?["rate"]) ?? 1,
                Number(options?["pitch"]) ?? 1,
                Number(options?["volume"]) ?? 1);
            SpeechUtterance utterance;
            bool cancel;
            lock (_bridge._gate)
            {
                if (_bridge._stopped)
                {
                    return Rejected(id, "page speech has ended");
                }

                // Chromium speaks one utterance at a time; one that is still sounding is replaced.
                cancel = _bridge.StopCurrentLocked();
                _bridge._mixer.HoldSpeech(false);
                utterance = new SpeechUtterance(id, speech.Text, _bridge._gate, _bridge._mixer);
                _owned[id] = utterance;
                _bridge._current = utterance;
            }

            if (cancel)
            {
                _bridge._engine.Cancel();
            }

            try
            {
                _bridge._engine.Speak(speech, utterance);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                utterance.OnError(error.Message);
            }

            return null;
        }
    }
}
