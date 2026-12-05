// Copyright (c) Denice.ai. All rights reserved.

using System.Net;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Browser;
using Denice.Desktop.Audio;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>The Linux page speech proof's restartable application: a forced restart serves the same endpoint on a new port.</summary>
public sealed class RestartingApplicationTests
{
    [Fact]
    public async Task Restart_ServesTheAttachedEndpointAgainOnANewPortAtALaterRevision()
    {
        using TestLayer layer = TestLookup.Begin(Unfaked.Production);
        using var engine = new StubSpeechEngine();
        layer.Use(new MixerCore()).Use<ISpeechEngine>(engine);
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        var application = RestartingApplication.Create();
        IApplicationSession session = application.Session;
        var bridge = new SpeechBridge();
        using var http = new HttpClient();
        try
        {
            session.Start();
            using IDisposable attached = session.Attach(bridge.Endpoint("0123456789abcdef0123456789abcdef"));
            Uri first = await ReadyAsync(session, clock, null);
            long revision = session.State.Revision;
            Assert.Equal("0123456789abcdef0123456789abcdef", await http.GetStringAsync(new Uri(first, "/platform/speech/token")));

            await application.Restart().WaitAsync(TimeSpan.FromSeconds(15), clock);
            Uri second = await ReadyAsync(session, clock, first);
            Assert.NotEqual(first.Port, second.Port);
            Assert.True(session.State.Revision > revision);
            Assert.Equal("0123456789abcdef0123456789abcdef", await http.GetStringAsync(new Uri(second, "/platform/speech/token")));

            attached.Dispose();
            using HttpResponseMessage detached = await http.GetAsync(new Uri(second, "/platform/speech/token"));
            Assert.Equal(HttpStatusCode.NotFound, detached.StatusCode);
        }
        finally
        {
            session.RequestStop();
            await session.Stopped;
        }
    }

    /// <summary>Waits for the session to be ready at an address other than <paramref name="previous"/>.</summary>
    internal static async Task<Uri> ReadyAsync(IApplicationSession session, TimeProvider clock, Uri? previous)
    {
        long started = clock.GetTimestamp();
        Uri? address;
        while ((address = session.State.Address) is null || address == previous)
        {
            Assert.True(clock.GetElapsedTime(started) < TimeSpan.FromSeconds(15), "the application server did not become ready: " + session.State.Error);
            await Task.Delay(TimeSpan.FromMilliseconds(10), clock).ConfigureAwait(false);
        }

        return address;
    }
}
