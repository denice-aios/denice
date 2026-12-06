// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The platform desktop keeps the first browser audio failure of a run whether or not it records (IPlatformDesktop
/// LastAudioError), on every platform's desktop, through the contracts only.
/// </summary>
public sealed class DesktopAudioErrorTests
{
    [Fact]
    public void Desktop_KeepsTheFirstBrowserAudioFailure_WithoutARecording()
    {
        // A fresh desktop run on the test's layer, registered as the platform desktop as production registers it: the
        // production one is process-wide, so the test does not change it. With no run started, its frame runner is not
        // open, so the run takes each failure on the calling thread.
        using var window = new FakeDesktopWindow([]);
        using var frames = new InlineFrameRunner(window);
        using TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        _ = layer.Shared(_ => new DesktopRun()).Shared<IPlatformDesktop>(l => l.Get<DesktopRun>()).Use<IFrameRunner>(frames);
        IPlatformDesktop desktop = ServiceLookup.Get<IPlatformDesktop>();
        IPlatformBrowserAudioSink sink = Assert.IsAssignableFrom<IPlatformBrowserAudioSink>(desktop);
        desktop.LastAudioError.Should().BeNull();

        sink.OnAudioError("The first browser audio stream failed.");
        sink.OnAudioError("A later browser audio stream failed.");

        desktop.LastAudioError.Should().Be("The first browser audio stream failed.");
    }
}
