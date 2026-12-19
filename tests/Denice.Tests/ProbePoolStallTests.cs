// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Engine;
using Denice.TestHelpers;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using Xunit.Abstractions;

namespace Denice.Tests;

/// <summary>
/// PROBE ONLY, never merged: connects to a real loopback server again and again for four and a half minutes while the
/// CrossPlatform Orb tests run beside it, and dumps this process with the runtime's createdump (with the heap, so the
/// thread pool's state and every thread's stack can be read) the first time a connect is still pending after eight
/// seconds. Its log and dump go to TestResults/probe, which the evidence upload keeps.
/// </summary>
public sealed class ProbePoolStallTests(ITestOutputHelper output)
{
    private static readonly TimeSpan Length = TimeSpan.FromSeconds(270);
    private static readonly TimeSpan SlowConnect = TimeSpan.FromSeconds(8);
    private readonly StringBuilder _log = new();
    private readonly ApplicationEndpoints _endpoints = new();
    private readonly EndpointLog _endpointLog = new();
    private long _started;
    private bool _dumped;

    [Fact]
    public async Task ConnectsWhileTheOrbTestsRun()
    {
        using TestLayer t = TestLookup.BeginReal().Use<TimeProvider>(new FakeTimeProvider());
        TimeProvider clock = ServiceLookup.Process.Production<TimeProvider>();
        IEnvironment environment = ServiceLookup.Get<IEnvironment>();
        string folder = Path.Combine(environment.GetEnvironmentVariable("GITHUB_WORKSPACE") ?? environment.GetBaseDirectory(), "TestResults", "probe");
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(folder);
        _started = clock.GetTimestamp();
        int connects = 0;
        try
        {
            while (clock.GetElapsedTime(_started) < Length)
            {
                await ConnectOnceAsync(clock, folder, connects++).ConfigureAwait(true);
            }

            Assert.True(connects > 0);
        }
        finally
        {
            await ServiceLookup.Get<IFileWriter>().WriteAllBytesAsync(Path.Combine(folder, "pool-stall.log"), Encoding.UTF8.GetBytes(_log.ToString()), CancellationToken.None).ConfigureAwait(true);
            output.WriteLine(_log.ToString());
        }
    }

    private static async Task<string> ReadAsync(Stream pipe)
    {
        using var text = new MemoryStream();
        await pipe.CopyToAsync(text).ConfigureAwait(false);
        return Encoding.UTF8.GetString(text.ToArray());
    }

    private async Task ConnectOnceAsync(TimeProvider clock, string folder, int number)
    {
        IRunningApplication server = await ServiceLookup.Get<IApplicationHost>().StartAsync(_endpoints, CancellationToken.None).ConfigureAwait(true);
        await using (server.ConfigureAwait(true))
        {
            await ExchangeOnceAsync(clock, folder, number, server).ConfigureAwait(true);
        }
    }

    private async Task ExchangeOnceAsync(TimeProvider clock, string folder, int number, IRunningApplication server)
    {
        using IDisposable attached = _endpoints.Attach(RecordingEndpoint.Create(ApplicationEndpointTests.Name, ApplicationEndpointTests.Token, [ApplicationEndpointTests.Origin], _endpointLog));
        long begun = clock.GetTimestamp();
        Task<ClientWebSocket> connecting = ApplicationEndpointTests.ConnectAsync(server.Address, ApplicationEndpointTests.Name, ApplicationEndpointTests.Token, ApplicationEndpointTests.Origin);
        if (await Task.WhenAny(connecting, Task.Delay(SlowConnect, clock)).ConfigureAwait(true) != connecting && !_dumped)
        {
            _dumped = true;
            await DumpAsync(clock, folder, number).ConfigureAwait(true);
        }

        string result;
        try
        {
            using ClientWebSocket client = await connecting.ConfigureAwait(true);
            result = await ApplicationEndpointTests.ExchangeAsync(client, "probe").ConfigureAwait(true);
        }
        catch (Exception error) when (error is OperationCanceledException or WebSocketException or IOException)
        {
            result = error.GetType().Name + ": " + error.Message;
        }

        Note(clock, $"connect {number} took {clock.GetElapsedTime(begun).TotalMilliseconds:F0} ms: {result}");
    }

    private async Task DumpAsync(TimeProvider clock, string folder, int number)
    {
        string dump = Path.Combine(folder, "pool-stall.dmp");
        Note(clock, $"connect {number} pending after {SlowConnect.TotalSeconds} s: dumping to {dump}");
        string createdump = Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "createdump.exe");
        string pid = ServiceLookup.Get<IEnvironment>().GetProcessId().ToString(CultureInfo.InvariantCulture);
        using ITestProcess capture = TestProcess.Start(new TestProcessStart(createdump, ["--withheap", "--name", dump, pid], [], RedirectInput: false, RedirectOutput: true, RedirectError: true));
        Task<string> captureOutput = ReadAsync(capture.StandardOutput);
        Task<string> captureError = ReadAsync(capture.StandardError);
        int code = await capture.WaitForExitAsync(TimeSpan.FromSeconds(120), clock).ConfigureAwait(true);
        Note(clock, $"createdump exited {code}: {await captureOutput.ConfigureAwait(true)} {await captureError.ConfigureAwait(true)}");
    }

    private void Note(TimeProvider clock, string line) =>
        _log.Append(clock.GetElapsedTime(_started).TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)).Append(' ').Append(line).Append('\n');
}
