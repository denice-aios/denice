// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Browser;
using Denice.TestHelpers;
using Xunit;
using static Denice.CrossPlatform.Tests.MixerHarness;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The OS-neutral steps of the real-CEF browser-audio fixtures, run on a fixture child's main thread: pump the browser
/// (with whatever the OS's main thread must also run) until a condition holds within a bound, and click the page's button
/// until the mixer hears its first tone. Each OS's fixture creates the browser over its redirection and checks the rest.
/// </summary>
internal static class BrowserAudioScenario
{
    /// <summary>Pumps until <paramref name="done"/> holds or <paramref name="limit"/> passes, pausing 2 ms between pumps.</summary>
    /// <param name="pump">One pump of the browser and of what the OS's main thread must also run.</param>
    /// <param name="clock">The real clock the fixture child runs on.</param>
    /// <param name="limit">The bound.</param>
    /// <param name="done">The condition.</param>
    internal static void PumpUntil(Action pump, TimeProvider clock, TimeSpan limit, Func<bool> done)
    {
        long start = clock.GetTimestamp();
        while (!done() && clock.GetElapsedTime(start) < limit)
        {
            pump();
            Task.Delay(TimeSpan.FromMilliseconds(2), clock).GetAwaiter().GetResult();
        }
    }

    /// <summary>
    /// Waits for the page to load and paint, then clicks its button at (40, 40), up to three times, until the mixer hears a
    /// tone: a click before the page has painted hits nothing.
    /// </summary>
    /// <param name="browser">The started browser.</param>
    /// <param name="pump">One pump of the browser and of what the OS's main thread must also run.</param>
    /// <param name="clock">The real clock the fixture child runs on.</param>
    /// <param name="frames">The frames the browser has painted.</param>
    /// <param name="log">What the browser's audio sink received.</param>
    /// <param name="stage">Writes a progress marker.</param>
    internal static void ClickUntilTone(IPlatformBrowser browser, Action pump, TimeProvider clock, FrameLog frames, SinkLog log, Action<string> stage)
    {
        PumpUntil(pump, clock, TimeSpan.FromSeconds(30), () => browser.IsReady && frames.Frames >= 1);
        Assert.True(browser.IsReady && frames.Frames >= 1, $"The fixture page did not load and paint (ready {browser.IsReady}, frames {frames.Frames}).");
        long painted = clock.GetTimestamp();
        PumpUntil(pump, clock, TimeSpan.FromMilliseconds(500), () => clock.GetElapsedTime(painted) >= TimeSpan.FromMilliseconds(500));
        for (int attempt = 1; attempt <= 3 && log.Tones().Count == 0; attempt++)
        {
            browser.MouseMove(40, 40, false);
            browser.MouseClick(40, 40, 0, false, 1);
            browser.MouseClick(40, 40, 0, true, 1);
            stage($"button clicked (attempt {attempt}, {frames.Frames} frames painted)");
            PumpUntil(pump, clock, TimeSpan.FromSeconds(4), () => log.Tones().Count > 0);
        }
    }

    /// <summary>Requests the browser's close, pumps until CEF has closed it within 10 s, and shuts CEF down.</summary>
    /// <param name="browser">The started browser.</param>
    /// <param name="pump">One pump of the browser and of what the OS's main thread must also run.</param>
    /// <param name="clock">The real clock the fixture child runs on.</param>
    internal static void Close(IPlatformBrowser browser, Action pump, TimeProvider clock)
    {
        browser.RequestClose();
        PumpUntil(pump, clock, TimeSpan.FromSeconds(10), () => browser.IsClosed);
        Assert.True(browser.IsClosed, "CEF must complete browser closure before shutdown.");
        browser.Shutdown();
    }
}
