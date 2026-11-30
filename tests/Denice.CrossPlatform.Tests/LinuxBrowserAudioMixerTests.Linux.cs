// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Browser;
using Denice.CrossPlatform.Linux.Browser;
using Denice.Desktop.Audio;
using Denice.Desktop.Browser;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux mixer's output selection and lifetime, with test outputs in place of the PulseAudio and ALSA devices:
/// the server's output when a PulseAudio-compatible server answers, the device output otherwise, and a start that fails
/// before the browser when the chosen output cannot start.
/// </summary>
public sealed class LinuxBrowserAudioMixerTests
{
    // Short waits end at once on a clock that stands still, so a start's first-cycle wait never times out on a slow host.
    private readonly InstantWaitClock _clock = InstantWaitClock.Create();

    [Fact]
    public void Start_UsesTheServerOutputWhenAServerAnswers_AndPlaysTheCoreFromItsFirstCycle()
    {
        using var server = new FakeMixerOutput();
        bool deviceAsked = false;
        using BrowserMixer mixer = LinuxBrowserAudioMixer.Create(_ => server, () =>
        {
            deviceAsked = true;
            return new FakeMixerOutput();
        });
        Assert.False(mixer.IsStarted);
        Assert.Null(mixer.OutputName);

        mixer.Start(_clock);

        Assert.True(mixer.IsStarted);
        Assert.False(deviceAsked);
        Assert.Equal(nameof(FakeMixerOutput), mixer.OutputName);
        Assert.True(server.Cycles > 0);
        Assert.True(mixer.Core.Cycles > 0);
        Assert.Throws<InvalidOperationException>(() => mixer.Start(_clock));
    }

    [Fact]
    public async Task Start_UsesTheDeviceOutputWhenNoServerAnswers()
    {
        using var device = new FakeMixerOutput();
        using BrowserMixer mixer = LinuxBrowserAudioMixer.Create(_ => null, () => device);

        mixer.Start(_clock);

        Assert.True(device.Cycles > 0);
        mixer.Dispose();
        long stopped = device.Cycles;
        await Task.Delay(TimeSpan.FromMilliseconds(20), _clock);
        Assert.Equal(stopped, device.Cycles);
        Assert.False(mixer.IsStarted);
    }

    [Fact]
    public void Start_WhenTheOutputCannotStart_ThrowsAndReleasesIt()
    {
        using var failing = new FailingOutput();
        using BrowserMixer mixer = LinuxBrowserAudioMixer.Create(_ => failing, () => new FakeMixerOutput());

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => mixer.Start(_clock));

        Assert.Equal("no device", error.Message);
        Assert.True(failing.Disposed);
        Assert.False(mixer.IsStarted);
    }

    [Fact]
    public void Create_RejectsMissingOutputChoices()
    {
        Assert.Throws<ArgumentNullException>(() => LinuxBrowserAudioMixer.Create(null!, () => new FakeMixerOutput()));
        Assert.Throws<ArgumentNullException>(() => LinuxBrowserAudioMixer.Create(_ => null, null!));
        using BrowserMixer unstarted = LinuxBrowserAudioMixer.Create();
        Assert.False(unstarted.IsStarted);
    }

    [Theory]
    [InlineData(0, "Pending")]
    [InlineData(1, "Pending")]
    [InlineData(2, "Pending")]
    [InlineData(3, "Pending")]
    [InlineData(4, "Ready")]
    [InlineData(5, "Refused")]
    [InlineData(6, "Refused")]
    public void ServerAnswer_IsReadyOnlyForAReadyContextAndRefusedForAFailedOrTerminatedOne(int state, string expected) =>
        Assert.Equal(expected, PulseConnection.Classify(state).ToString());

    [Fact]
    public void TheLinuxBrowserStartsClosed_AndItsRedirectionCountsPulseAndAlsaStreams()
    {
        using BrowserMixer mixer = LinuxBrowserAudioMixer.Create(_ => null, () => new FakeMixerOutput());
        IPlatformBrowser redirected = LinuxChromiumHost.CreateBrowser(mixer, NoPageSpeech.Instance);
        IPlatformBrowser unredirected = LinuxChromiumHost.CreateBrowser();

        redirected.Pump();
        unredirected.Shutdown();

        Assert.True(redirected.IsClosed);
        Assert.True(unredirected.IsClosed);
        Assert.False(redirected.IsReady);
        Assert.Equal(PulseRedirection.OpenStreams + AlsaRedirection.OpenStreams, LinuxBrowserAudioRedirection.Create().OpenStreams);
        Assert.Throws<ArgumentNullException>(() => LinuxChromiumHost.CreateBrowser(mixer, null!));
    }

    /// <summary>An output whose device cannot start.</summary>
    private sealed class FailingOutput : IMixerOutput
    {
        internal bool Disposed { get; private set; }

        public void Start(IMixerRender render, TimeProvider clock) => throw new InvalidOperationException("no device");

        public void Stop()
        {
        }

        public void Dispose() => Disposed = true;
    }
}
