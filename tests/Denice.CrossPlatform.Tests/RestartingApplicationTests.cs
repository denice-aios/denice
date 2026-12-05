// Copyright (c) Denice.ai. All rights reserved.

#pragma warning disable MA0051, CA1849, S6966 // EXPERIMENT ONLY, not for merge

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
        long zero = clock.GetTimestamp();
        var log = new System.Collections.Concurrent.ConcurrentQueue<string>();
        string Ms() => clock.GetElapsedTime(zero).TotalMilliseconds.ToString("F0", System.Globalization.CultureInfo.InvariantCulture);
        string Pool() => $"pool threads={ThreadPool.ThreadCount} pending={ThreadPool.PendingWorkItemCount} completed={ThreadPool.CompletedWorkItemCount}";
        using var sampling = new CancellationTokenSource();
        var proxy = new Thread(() =>
        {
            log.Enqueue($"{Ms()} proxy: {System.Net.Http.HttpClient.DefaultProxy.GetType().FullName}");
            long before = clock.GetTimestamp();
            Uri? via = System.Net.Http.HttpClient.DefaultProxy.GetProxy(new Uri("http://127.0.0.1:1/health"));
            log.Enqueue($"{Ms()} proxy GetProxy(loopback) took {clock.GetElapsedTime(before).TotalMilliseconds:F0} ms -> {via}");
        }) { IsBackground = true };
        proxy.Start();
        var sampler = new Thread(() =>
        {
            while (!sampling.IsCancellationRequested)
            {
                ApplicationPageState state = session.State;
                string now = $"rev={state.Revision} address={state.Address} error={state.Error}";
                bool workItem = ThreadPool.QueueUserWorkItem(_ => { }, null);
                var ran = new ManualResetEventSlim();
                ThreadPool.QueueUserWorkItem(_ => ran.Set(), null);
                bool poolRan = ran.Wait(200);
                log.Enqueue($"{Ms()} {now} | {Pool()} | pool item ran within 200 ms={poolRan} | queue={workItem}");
                sampling.Token.WaitHandle.WaitOne(250);
            }
        }) { IsBackground = true };
        sampler.Start();
        var bridge = new SpeechBridge();
        using var http = new HttpClient();
        try
        {
            session.Start();
            using IDisposable attached = session.Attach(bridge.Endpoint("0123456789abcdef0123456789abcdef"));
            Uri first;
            try
            {
                first = await ReadyAsync(session, clock, null);
            }
            catch (Exception failure)
            {
                log.Enqueue($"{Ms()} first ReadyAsync threw: {failure.Message}");
                throw new InvalidOperationException("EXPERIMENT timeline:\n" + string.Join("\n", log), failure);
            }

            log.Enqueue($"{Ms()} first ready at {first}");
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
            log.Enqueue($"{Ms()} test body finished; stopping");
            session.RequestStop();
            await session.Stopped;
            log.Enqueue($"{Ms()} stopped");
            sampling.Cancel();
            sampler.Join();
        }

        Assert.Fail("EXPERIMENT (always fails to print its timeline):\n" + string.Join("\n", log));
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
