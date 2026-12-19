// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Browser;
using Denice.CrossPlatform.Windows.Native;
using Denice.Desktop.Audio;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The redirected WASAPI clock across Stop, Reset and Start (part of the W1 proof), run only when selected by category (Category=Proof). Chromium
/// (media/audio/win/audio_low_latency_output_win.cc) sets its written-frame count to the endpoint buffer size at every
/// Start and computes the output delay as written frames minus the played position, clamped at zero. These cases pin the
/// two facts that delay depends on: Reset returns the position to 0, and written minus position equals the frames still
/// queued (the padding), so the page's output clock cannot pass a sample that has not been mixed.
/// </summary>
public sealed partial class AudioRedirectionProofTests
{
    private const int Frames = 1920;

    [Fact]
    [Trait("Category", "AudioRedirectionProof")]
    [Trait("Category", "Proof")]
    public void ResetReturnsThePositionToZeroAndDelayMatchesTheQueue()
    {
        // The client reports to a mixer of the test's own, which mixes it as the render thread does.
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        _ = t.Shared(_ => new MixerCore());
        using var mixer = new WasapiRedirectedClient("test-endpoint");
        RedirectedAudioClient client = WindowsBrowserAudioTests.Com(mixer);
        WindowsBrowserAudioTests.Initialize(client, 2, 400_000);

        // First run: Chromium writes 1920 frames, the mixer takes 1440, 480 stay queued.
        Assert.Equal(0, client.Start());
        WindowsBrowserAudioTests.Write(client, Frames, 0.25f);
        _ = WindowsBrowserAudioTests.Mix(1440);
        Assert.Equal(1440ul, WindowsBrowserAudioTests.Position(client, out _));
        Assert.Equal(480u, WindowsBrowserAudioTests.Padding(client));

        // Stop holds the position; Reset discards the queue and returns the position to 0.
        Assert.Equal(0, client.Stop());
        Assert.Equal(1440ul, WindowsBrowserAudioTests.Position(client, out _));
        Assert.Equal(0, client.Reset());
        Assert.Equal(0ul, WindowsBrowserAudioTests.Position(client, out _));
        Assert.Equal(0u, WindowsBrowserAudioTests.Padding(client));

        // Second run: positions count from the new Start, and written minus position is exactly what is still queued.
        Assert.Equal(0, client.Start());
        WindowsBrowserAudioTests.Write(client, Frames, 0.5f);
        _ = WindowsBrowserAudioTests.Mix(1200);
        ulong position = WindowsBrowserAudioTests.Position(client, out _);
        Assert.Equal(1200ul, position);
        Assert.Equal((ulong)Frames - position, WindowsBrowserAudioTests.Padding(client));
        _ = WindowsBrowserAudioTests.Mix(720);
        Assert.Equal((ulong)Frames, WindowsBrowserAudioTests.Position(client, out _));
        Assert.Equal(0u, WindowsBrowserAudioTests.Padding(client));
    }
}
