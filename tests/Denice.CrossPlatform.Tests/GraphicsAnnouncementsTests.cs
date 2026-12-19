// Copyright (c) Denice.ai. All rights reserved.

using System.Net;
using System.Net.Sockets;
using System.Text;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Where the graphics process announces itself (status engineering design S4): the announcement's parsing, and the
/// loopback listener the browser helper connects to, which hands a process announced with the run's secret to the reporter
/// and refuses any other line; an announced process is the current one, not Up (Up waits for the page to draw). No process is started: the test connects as the helper would, and the OS exit signal has no
/// process behind it (<see cref="FakeProcessExits"/>).
/// </summary>
public sealed class GraphicsAnnouncementsTests
{
    private const string Secret = "000000000000000000000000000000aa";

    private readonly StatusLog _status = new();
    private readonly FakeProcessExits _exits = new();
    private readonly RecordingConsole _console = new();

    [Theory]
    [InlineData("abc 41\n", 41)]
    [InlineData("abc 41", 41)]
    [InlineData("abc 2147483647\n", 2147483647)]
    public void AnAnnouncementWithTheSecret_GivesItsProcessId(string line, int processId) =>
        Assert.Equal(processId, GraphicsAnnouncements.ProcessIdIn(line, "abc"));

    [Theory]
    [InlineData("abd 41\n")]
    [InlineData("41\n")]
    [InlineData("abc\n")]
    [InlineData("abc 0\n")]
    [InlineData("abc -41\n")]
    [InlineData("abc +41\n")]
    [InlineData("abc 4x\n")]
    [InlineData("abc 2147483648\n")]
    [InlineData("abc 41 42\n")]
    [InlineData("abc  41\n")]
    [InlineData("abc 41\r\n")]
    [InlineData("")]
    public void AnyOtherLine_IsNotAnAnnouncement(string line) =>
        Assert.Null(GraphicsAnnouncements.ProcessIdIn(line, "abc"));

    [Fact]
    public async Task AProcessAnnouncedWithTheRunsSecret_IsTheCurrentOne_AndClosingStopsItsEndBeingReported()
    {
        using TestLayer t = Begin();
        using var announcements = new GraphicsAnnouncements();
        int port = PortOf(announcements.Open());

        await AnnounceAsync(port, $"{Secret} 41\n");
        Assert.True(SpinWait.SpinUntil(() => ServiceLookup.Get<GraphicsProcessReporter>().Current == 41, TimeSpan.FromSeconds(30)));
        announcements.Close();
        _exits.Exit(41, 0);

        Assert.Empty(_status.Reports);
        Assert.Empty(_console.Error);
    }

    [Fact]
    public async Task ALineWithoutTheRunsSecret_IsRefusedWithANote_AndTheNextAnnouncementIsStillHeard()
    {
        using TestLayer t = Begin();
        using var announcements = new GraphicsAnnouncements();
        int port = PortOf(announcements.Open());

        await AnnounceAsync(port, "0123456789abcdef0123456789abcdef 41\n");
        await AnnounceAsync(port, $"{Secret} 42\n");
        Assert.True(SpinWait.SpinUntil(() => ServiceLookup.Get<GraphicsProcessReporter>().Current == 42, TimeSpan.FromSeconds(30)));

        Assert.Equal(1, ServiceLookup.Get<GraphicsProcessReporter>().Announcements);
        Assert.Contains("refused an announcement", _console.Error, StringComparison.Ordinal);
        _exits.Exit(42, 0);
    }

    [Fact]
    public void OpeningTwice_IsRefused()
    {
        using TestLayer t = Begin();
        using var announcements = new GraphicsAnnouncements();
        string value = announcements.Open();

        Assert.EndsWith($":{Secret}", value, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => announcements.Open());
    }

    // The port in the switch's value, <port>:<secret>.
    private static int PortOf(string value) => int.Parse(value[..value.IndexOf(':', StringComparison.Ordinal)], System.Globalization.CultureInfo.InvariantCulture);

    // Connects as the browser helper does and sends one line.
    private static async Task AnnounceAsync(int port, string line)
    {
        using var helper = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        await helper.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port)).ConfigureAwait(false);
        _ = await helper.SendAsync(Encoding.ASCII.GetBytes(line), SocketFlags.None).ConfigureAwait(false);
        helper.Shutdown(SocketShutdown.Send);
    }

    private TestLayer Begin() => TestLookup.Begin(Unfaked.Fail)
        .Use(RecordingStatus.Create(_status))
        .Use<IProcessExits>(_exits)
        .Use<IRandomGenerator>(FixedGuidFactory.Create())
        .Use(_console.Console)
        .Use(TestRunClock.Create(new FakeTimeProvider()))
        .Shared(_ => new GraphicsProcessReporter());
}
