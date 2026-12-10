// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Frames;
using Denice.Engine;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The one place Denice knows whether the OS's Reduce Motion setting is on (<see cref="MotionPreference"/>), over the OS's
/// setting with no OS behind it (<see cref="FakeReduceMotionSetting"/>): it reads the setting on first use, again only
/// when the OS signals a change, and so follows a change made while Denice runs; the desktop run plays the orb in it.
/// </summary>
public sealed class MotionPreferenceTests : IDisposable
{
    private readonly FakeReduceMotionSetting _setting = new();
    private readonly PacingClock _clock = new();

    public void Dispose() => _clock.Dispose();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheFirstAskReadsTheOsSetting(bool on)
    {
        _setting.On = on;
        using TestLayer layer = Begin();

        ServiceLookup.Get<MotionPreference>().Reduced().Should().Be(on);
        _setting.Reads.Should().Be(1);
    }

    [Fact]
    public void WithoutTheOsSignallingAChangeTheSettingIsNotReadAgain()
    {
        _setting.On = true;
        using TestLayer layer = Begin();
        MotionPreference preference = ServiceLookup.Get<MotionPreference>();
        _ = preference.Reduced();

        _setting.On = false;

        preference.Reduced().Should().BeTrue("the OS has not signalled a change");
        preference.Reduced().Should().BeTrue();
        _setting.Reads.Should().Be(1);
    }

    [Fact]
    public void AChangeTheOsSignalsIsFollowed()
    {
        _setting.On = true;
        using TestLayer layer = Begin();
        MotionPreference preference = ServiceLookup.Get<MotionPreference>();
        preference.Reduced().Should().BeTrue();

        _setting.On = false;
        _setting.Signal();
        preference.Reduced().Should().BeFalse("the user turned Reduce Motion off while Denice runs");

        _setting.On = true;
        _setting.Signal();
        preference.Reduced().Should().BeTrue("the user turned it on again");
        _setting.Reads.Should().Be(3, "each signalled change is read once");
    }

    [Fact]
    public void TheOrbPlaysTheBaseDesignWhileReduceMotionIsOnAndTheFasterModeOnceItIsTurnedOff()
    {
        using var host = FakeDesktopHost.Begin(_clock);
        host.Motion.On = true;
        int changedAt = 0;
        host.Window.OnPump = _ =>
        {
            if (host.Window.Pumps == 3)
            {
                host.Motion.On = false;
                host.Motion.Signal();
                changedAt = host.Window.Presented.Count;
            }
        };
        long started = _clock.GetTimestamp();
        host.Window.OpenWhen = () => _clock.GetElapsedTime(started) < TimeSpan.FromMilliseconds(100);
        IStartupTimeline startup = new StartupTimeline(_clock.GetTimestamp(), _ => { }, () => { });

        _ = host.Desktop.RunAndShutDown(desktop => desktop.Run(FixedApplicationSession.Create(new Uri("data:text/html,startup")), startup, null, durationSeconds: null, new RunControl(), _clock, "cache", 0, TimeSpan.FromSeconds(10), webEngineGpuOwnProcess: ShippedSettings.WebEngineGpuOwnProcess, null));

        changedAt.Should().BePositive("the setting changed while the run was drawing");
        host.Window.Presented.Take(changedAt).Should().OnlyContain(frame => !frame.Faster, "Reduce Motion is on: the base design");
        host.Window.Presented[^1].Faster.Should().BeTrue("Reduce Motion was turned off while Denice runs: the faster mode");
        host.Motion.Reads.Should().Be(2, "the setting is read at the start and once for the signalled change");
    }

    private TestLayer Begin() => TestLookup.Begin(Unfaked.Fail)
        .Use<IReduceMotionSetting>(_setting)
        .Shared(_ => new MotionPreference());
}
