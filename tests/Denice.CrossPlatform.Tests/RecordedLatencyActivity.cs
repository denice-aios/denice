// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Frames;

namespace Denice.CrossPlatform.Tests;

/// <summary>The OS's latency-critical activity with no OS: it writes each begin and end to the host's event log.</summary>
internal sealed class RecordedLatencyActivity(List<string> events) : ILatencyCriticalActivity
{
    /// <summary>The description each begin returns.</summary>
    internal const string Begun = "begun by the test";

    /// <inheritdoc />
    public string Begin()
    {
        events.Add("latency activity begin");
        return Begun;
    }

    /// <inheritdoc />
    public void Finish() => events.Add("latency activity end");
}
