// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Linux.Desktop;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop.Frames;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Linux Reduce Motion setting (<see cref="LinuxReduceMotion"/>) over an X server with a desktop's settings manager
/// and no desktop behind it (<see cref="FakeXSettingsDisplay"/>): the manager's "enable animations" setting, read under a
/// server grab, and the events that signal its change, on every Linux test leg.
/// </summary>
public sealed class LinuxReduceMotionTests
{
    private const nuint Manager = 0x40;
    private readonly FakeXSettingsDisplay _x11 = new();

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void TheSettingIsTheManagersEnableAnimationsZeroIsOn(int enableAnimations, bool reduced)
    {
        _x11.StartManager(Manager, Settings(enableAnimations));
        using TestLayer layer = Begin();

        Assert.Equal(reduced, ServiceLookup.Get<IReduceMotionSetting>().Read());
        Assert.True(_x11.ReadUnderGrab, "the manager is found and read under a server grab");
        Assert.True(_x11.Released, "the grab ends and the requests are flushed");
    }

    [Fact]
    public void ADesktopWithNoManagerOrNoSuchSettingHasNotTurnedItOn()
    {
        using TestLayer layer = Begin();
        IReduceMotionSetting setting = ServiceLookup.Get<IReduceMotionSetting>();

        Assert.False(setting.Read(), "no settings manager");
        Assert.False(setting.TakeChange());

        _x11.StartManager(Manager, new XSettingsWriter(false).Integer("Gtk/CursorThemeSize", 24).Done());
        Assert.True(setting.TakeChange(), "a new manager announces itself on the root window");
        Assert.False(setting.Read(), "the manager does not publish the setting");
    }

    [Fact]
    public void AChangeTheDesktopMakesWhileDeniceRunsIsSignalledOnceAndRead()
    {
        _x11.StartManager(Manager, Settings(1));
        using TestLayer layer = Begin();
        IReduceMotionSetting setting = ServiceLookup.Get<IReduceMotionSetting>();
        Assert.False(setting.TakeChange(), "nothing is signalled before the first read");
        Assert.False(setting.Read());

        _x11.ChangeSettings(Settings(0));
        Assert.True(setting.TakeChange(), "the manager's property changed");
        Assert.False(setting.TakeChange(), "a signal is taken once");
        Assert.True(setting.Read());

        _x11.EndManager();
        Assert.True(setting.TakeChange(), "the manager went away");
        Assert.False(setting.Read());
    }

    [Fact]
    public void EndingTheLayerClosesTheWatchsConnectionThroughThatLayersDisplay()
    {
        _x11.StartManager(Manager, Settings(1));
        TestLayer layer = Begin();
        Assert.False(ServiceLookup.Get<IReduceMotionSetting>().Read());

        layer.Dispose();

        Assert.Equal([FakeXSettingsDisplay.Connection], _x11.Closed);
    }

    [Fact]
    public void ADisplayThatDoesNotOpenIsRefusedWithTheReason()
    {
        _x11.Opens = false;
        using TestLayer layer = Begin();

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => ServiceLookup.Get<IReduceMotionSetting>().Read());
        Assert.Contains("could not open the display", refused.Message, StringComparison.Ordinal);
    }

    private static byte[] Settings(int enableAnimations) =>
        new XSettingsWriter(false).Text("Net/ThemeName", "Adwaita").Integer(XSettings.EnableAnimations, enableAnimations).Done();

    private TestLayer Begin() => TestLookup.Begin(Unfaked.Fail)
        .Use<IX11Display>(_x11)
        .Shared<IX11Settings>(_ => new X11Settings())
        .Shared<IReduceMotionSetting>(_ => new LinuxReduceMotion());
}
