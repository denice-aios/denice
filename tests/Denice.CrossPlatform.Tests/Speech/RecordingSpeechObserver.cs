// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json.Nodes;
using Denice.CrossPlatform.Linux.Browser;

namespace Denice.CrossPlatform.Tests;

/// <summary>Records what the speech bridge received and answered: a journal of requests and every dispatched event.</summary>
internal sealed class RecordingSpeechObserver : ISpeechBridgeObserver
{
    private readonly Lock _gate = new();
    private readonly JsonArray _journal = [];
    private readonly List<SpeechDispatch> _dispatches = [];

    /// <summary>Gets the events dispatched, in order.</summary>
    internal IReadOnlyList<SpeechDispatch> Dispatches
    {
        get
        {
            lock (_gate)
            {
                return [.. _dispatches];
            }
        }
    }

    /// <inheritdoc />
    public void Received(string operation, JsonNode? body, double arrived)
    {
        lock (_gate)
        {
            _journal.Add(new JsonObject { ["path"] = operation, ["hostMs"] = arrived, ["body"] = body });
        }
    }

    /// <inheritdoc />
    public void Dispatched(SpeechDispatch dispatch)
    {
        lock (_gate)
        {
            _dispatches.Add(dispatch);
        }
    }

    /// <summary>Gets a copy of every request, each with its operation (path), host arrival milliseconds and body.</summary>
    /// <returns>The journal.</returns>
    internal JsonArray Journal()
    {
        lock (_gate)
        {
            return (JsonArray)_journal.DeepClone();
        }
    }

    /// <summary>Gets whether the extension logged a message of a kind.</summary>
    /// <param name="kind">The log kind, such as loaded or declared.</param>
    /// <returns>Whether it did.</returns>
    internal bool Logged(string kind)
    {
        lock (_gate)
        {
            return _journal.Any(entry => string.Equals(entry?["path"]?.GetValue<string>(), "log", StringComparison.Ordinal) && string.Equals(entry?["body"]?["kind"]?.ToString(), kind, StringComparison.Ordinal));
        }
    }
}
