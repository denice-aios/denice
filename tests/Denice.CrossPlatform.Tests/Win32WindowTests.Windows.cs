// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Windows.Desktop;
using Denice.CrossPlatform.Windows.Native;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Win32 window owner (<see cref="IWin32Window"/>, the one owner of user32 and shcore) on a real window, through the
/// desktop window and directly, on every Windows test leg: no graphics adapter is needed to create a Win32 window.
/// </summary>
public sealed class Win32WindowTests
{
    private static readonly IWin32Window Win32 = Win32Window.Shared;

    [Fact]
    public void ADesktopWindowShowsItsTitleReportsItsClientAreaPumpsItsMessagesAndCloses()
    {
        var window = WindowsWindow.Create(320, 240, CallbackFailures.Create());
        try
        {
            window.ShowTitle("DENICE — Recording failed: disk full");
            window.Pump();
            SKSizeI size = window.GetClientSize();

            Assert.True(size.Width > 0 && size.Height > 0, $"The client area is {size.Width}x{size.Height}.");
            int dpi = Win32.WindowDpi(window.Handle);
            Assert.True(dpi >= 96, $"The window's monitor reports {dpi} DPI.");
            Assert.Equal(WindowsWindow.ToPoints(size, dpi), window.GetClientPoints());
            Assert.True(window.IsOpen);
            Assert.Equal(2, Win32.ReadProcessDpiAwareness());
        }
        finally
        {
            window.Dispose();
        }

        Assert.False(window.CleanupFailed);
        Assert.False(window.IsOpen);
    }

    [Theory]
    [InlineData(1024, 768, 96, 1024, 768)]
    [InlineData(1536, 1152, 144, 1024, 768)]
    [InlineData(2048, 1536, 192, 1024, 768)]
    [InlineData(1000, 700, 0, 1000, 700)]
    public void ThePhysicalClientSizeIsInPointsAtTheMonitorsDpi(int width, int height, int dpi, int pointWidth, int pointHeight) =>
        Assert.Equal(new SKSizeI(pointWidth, pointHeight), WindowsWindow.ToPoints(new SKSizeI(width, height), dpi));

    [Fact]
    public void TheOwnersWindowStepsActOnARealWindow()
    {
        using var window = WindowsWindow.Create(320, 240, CallbackFailures.Create());
        nint handle = window.Handle;
        var point = new WindowPoint { X = 0x100, Y = 0x100 };

        Assert.True(Win32.ScreenToClient(handle, ref point));
        Win32.CaptureMouse(handle, capture: true);
        Win32.CaptureMouse(handle, capture: false);
        _ = Win32.TrackMouseLeave(handle);
        Assert.True(Win32.SetWindowPosition(handle, new WindowRectangle { Left = 0x100, Top = 0x100, Right = 0x100 + 400, Bottom = 0x100 + 300 }));
        Assert.True(Win32.SetWindowText(handle, "DENICE — Win32 owner test"));
        window.Pump();
        Assert.True(Win32.GetClientRect(handle, out WindowRectangle client));
        Assert.True(client.Right > client.Left && client.Bottom > client.Top);
    }

    [Fact]
    public void ARectangleAMessagePointsToIsRead()
    {
        var expected = new WindowRectangle { Left = 1, Top = 2, Right = 30, Bottom = 40 };
        WindowRectangle[] storage = [expected];
        GCHandle pinned = GCHandle.Alloc(storage, GCHandleType.Pinned);
        try
        {
            Assert.Equal(expected, Win32.ReadRectangle(pinned.AddrOfPinnedObject()));
        }
        finally
        {
            pinned.Free();
        }
    }

    [Fact]
    public void AZeroHandleAnEmptyNameOrAnUnknownAwarenessIsRefusedBeforeTheNativeCall()
    {
        var point = default(WindowPoint);

        Assert.Throws<ArgumentOutOfRangeException>(() => Win32.SetProcessDpiAwareness(3));
        Assert.Throws<ArgumentOutOfRangeException>(() => Win32.SetProcessDpiAwareness(-1));
        Assert.Throws<ArgumentException>(() => Win32.RegisterClass(string.Empty, 0, IgnoringProcedure.Instance));
        Assert.Throws<ArgumentNullException>(() => Win32.RegisterClass("DeniceUnused", 0, null!));
        Assert.Throws<ArgumentException>(() => Win32.CreateWindow(string.Empty, "title", 0, 0, 0, 1, 1, 0));
        Assert.Throws<ArgumentNullException>(() => Win32.CreateWindow("DeniceUnused", null!, 0, 0, 0, 1, 1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Win32.DefaultProcedure(0, 0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Win32.DestroyWindow(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Win32.ShowWindow(0, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => Win32.GetClientRect(0, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => Win32.CaptureMouse(0, capture: true));
        Assert.Throws<ArgumentOutOfRangeException>(() => Win32.TrackMouseLeave(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Win32.ScreenToClient(0, ref point));
        Assert.Throws<ArgumentOutOfRangeException>(() => Win32.SetWindowPosition(0, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => Win32.ReadRectangle(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Win32.SetWindowText(0, "title"));
        Assert.Throws<ArgumentNullException>(() => Win32.SetWindowText(1, null!));
    }

    /// <summary>A window procedure target that handles nothing.</summary>
    private sealed class IgnoringProcedure : IWindowProcedureTarget
    {
        private IgnoringProcedure()
        {
        }

        internal static IgnoringProcedure Instance { get; } = new();

        public bool Handle(nint window, uint message, nuint wParam, nint lParam) => false;
    }
}
