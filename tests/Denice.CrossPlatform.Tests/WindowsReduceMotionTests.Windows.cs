// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Windows.Desktop;
using Denice.CrossPlatform.Windows.Native;
using Denice.Desktop.Frames;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Windows Reduce Motion setting (<see cref="WindowsReduceMotion"/>): the "Animation effects" setting read through
/// user32's owner, and its change signal, <c>WM_SETTINGCHANGE</c> with <c>SPI_SETCLIENTAREAANIMATION</c>, received by a
/// real desktop window, on every Windows test leg: no graphics adapter is needed to create a Win32 window.
/// </summary>
public sealed class WindowsReduceMotionTests
{
    private const uint SettingChange = 0x001A;
    private const uint SetClientAreaAnimation = 0x1043;

    [Fact]
    public void TheSettingIsTheOppositeOfAnimationEffects()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);

        Assert.Equal(!ServiceLookup.Get<IWin32Window>().ReadClientAreaAnimation(), ServiceLookup.Get<IReduceMotionSetting>().Read());
    }

    [Theory]
    [InlineData(SettingChange, SetClientAreaAnimation, true)]
    [InlineData(SettingChange, 0x0047u, false)]
    [InlineData(SettingChange, 0u, false)]
    [InlineData(0x0005u, SetClientAreaAnimation, false)]
    public void OnlyTheAnimationEffectsSettingChangeIsTheSignal(uint message, uint setting, bool change) =>
        Assert.Equal(change, WindowsReduceMotion.IsChange(message, setting));

    [Fact]
    public void TheDesktopWindowHandsTheSignalOnAndItIsTakenOnce()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        IReduceMotionSetting setting = ServiceLookup.Get<IReduceMotionSetting>();
        using var window = WindowsWindow.Create(320, 240, new CallbackFailures());

        Assert.False(setting.TakeChange());
        Assert.False(window.HandleMessage(SettingChange, 0x0047, 0));
        Assert.False(setting.TakeChange(), "another setting changed");
        Assert.False(window.HandleMessage(SettingChange, SetClientAreaAnimation, 0), "Windows' own handling goes on");

        Assert.True(setting.TakeChange(), "the Animation effects setting changed");
        Assert.False(setting.TakeChange(), "a signal is taken once");
    }
}
