// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Desktop;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The XSETTINGS manager's property (<see cref="XSettings"/>), read for the desktop's "enable animations" setting, in both
/// byte orders and beside the other kinds of setting a manager publishes; pure, so it runs on every leg.
/// </summary>
public sealed class XSettingsTests
{
    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    public void TheIntegerIsFoundAmongTheOtherKindsOfSettingInEitherByteOrder(bool bigEndian, int value)
    {
        byte[] settings = new XSettingsWriter(bigEndian)
            .Text("Net/ThemeName", "Adwaita")
            .Colour("Gtk/Colour")
            .Integer("Gtk/CursorThemeSize", 24)
            .Integer(XSettings.EnableAnimations, value)
            .Done();

        Assert.Equal(value, XSettings.ReadInteger(settings, XSettings.EnableAnimations));
        Assert.Equal(24, XSettings.ReadInteger(settings, "Gtk/CursorThemeSize"));
    }

    [Fact]
    public void AMissingSettingOrOneOfAnotherKindHasNoValue()
    {
        byte[] settings = new XSettingsWriter(false).Text(XSettings.EnableAnimations, "0").Done();

        Assert.Null(XSettings.ReadInteger(settings, XSettings.EnableAnimations));
        Assert.Null(XSettings.ReadInteger(new XSettingsWriter(false).Done(), XSettings.EnableAnimations));
    }

    [Fact]
    public void AMalformedPropertyHasNoValue()
    {
        byte[] whole = new XSettingsWriter(false).Integer(XSettings.EnableAnimations, 0).Done();

        Assert.Null(XSettings.ReadInteger([], XSettings.EnableAnimations));
        Assert.Null(XSettings.ReadInteger(whole.AsSpan(..^1), XSettings.EnableAnimations));
        whole[0] = 2;
        Assert.Null(XSettings.ReadInteger(whole, XSettings.EnableAnimations));
    }
}
