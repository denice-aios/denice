// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Windows.Desktop;
using Denice.CrossPlatform.Windows.Native;
using Denice.CrossPlatform.Windows.Native.Hardware;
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

        Assert.Equal(!ServiceLookup.Get<IWin32Window>().ReadAnimationEffects(), ServiceLookup.Get<IReduceMotionSetting>().Read());
    }

    [Theory]
    [InlineData(SettingChange, SetClientAreaAnimation, true)]
    [InlineData(SettingChange, 0x0047u, false)]
    [InlineData(SettingChange, 0u, false)]
    [InlineData(0x0005u, SetClientAreaAnimation, false)]
    public void OnlyTheAnimationEffectsSettingChangeIsTheSignal(uint message, uint setting, bool change)
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        using var window = WindowsWindow.Create(320, 240);
        window.Pump(SceneFit.FollowsWindow);
        IReduceMotionSetting reduceMotion = ServiceLookup.Get<IReduceMotionSetting>();
        _ = reduceMotion.TakeChange();

        _ = Send(window, message, setting);
        window.Pump(SceneFit.FollowsWindow);

        Assert.Equal(change, reduceMotion.TakeChange());
    }

    [Fact]
    public void TheDesktopWindowHandsTheSignalOnAndItIsTakenOnce()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        IReduceMotionSetting setting = ServiceLookup.Get<IReduceMotionSetting>();
        using var window = WindowsWindow.Create(320, 240);
        window.Pump(SceneFit.FollowsWindow);
        _ = setting.TakeChange();

        _ = Send(window, SettingChange, 0x0047);
        window.Pump(SceneFit.FollowsWindow);
        Assert.False(setting.TakeChange(), "another setting changed");
        _ = Send(window, SettingChange, SetClientAreaAnimation);
        window.Pump(SceneFit.FollowsWindow);

        Assert.True(setting.TakeChange(), "the Animation effects setting changed");
        Assert.False(setting.TakeChange(), "a signal is taken once");
    }

    // Sends a message to the window through its class's procedure, as Windows would; Windows' own handling goes on.
    private static nint Send(WindowsWindow window, uint message, nuint setting)
    {
        Win32WindowState state = OwnHandles.State<Win32WindowState>(window.Handle);
        return Win32Window.Dispatch(state, state.Window, message, setting, 0);
    }
}
