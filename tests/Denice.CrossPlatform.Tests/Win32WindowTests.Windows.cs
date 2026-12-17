// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Desktop;
using Denice.CrossPlatform.Windows.Native;
using Denice.CrossPlatform.Windows.Native.Hardware;
using Denice.Desktop.Frames;
using Denice.TestHelpers;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The Win32 window owner (<see cref="IWin32Window"/>, the one owner of user32 and shcore) on a real window, through the
/// desktop window and directly, on every Windows test leg: no graphics adapter is needed to create a Win32 window.
/// </summary>
public sealed class Win32WindowTests
{
    private const uint SystemCommand = 0x0112;
    private const nuint CloseCommand = 0xF060;

    [Fact]
    public void ADesktopWindowShowsItsTitleReportsItsClientAreaPumpsItsMessagesAndCloses()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        var window = WindowsWindow.Create(320, 240);
        try
        {
            window.ShowTitle("DENICE — Recording failed: disk full");
            window.Pump(SceneFit.FollowsWindow);
            SKSizeI size = window.GetClientSize();

            Assert.True(size.Width > 0 && size.Height > 0, $"The client area is {size.Width}x{size.Height}.");
            WindowGeometry geometry = ServiceLookup.Get<IWin32Window>().Geometry(window.Handle);
            Assert.True(geometry.Dpi >= 96, $"The window's monitor reports {geometry.Dpi} DPI.");
            Assert.Equal(size, new SKSizeI(geometry.Width, geometry.Height));
            Assert.Equal(WindowsWindow.ToPoints(size, geometry.Dpi), window.GetClientPoints());
            Assert.True(window.IsOpen);
            Assert.Equal(2, Win32Window.ReadProcessDpiAwareness());
        }
        finally
        {
            window.Dispose();
        }

        Assert.False(window.CleanupFailed);
        Assert.False(window.IsOpen);
        Assert.True(ServiceLookup.Get<IWin32Window>().Close(window.Handle), "a second close does nothing");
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
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        using var window = WindowsWindow.Create(320, 240);
        IWin32Window win32 = ServiceLookup.Get<IWin32Window>();

        win32.CapturePointer(window.Handle, capture: true);
        win32.CapturePointer(window.Handle, capture: false);
        _ = win32.TrackPointerLeave(window.Handle);
        Assert.True(win32.SetTitle(window.Handle, "DENICE — Win32 owner test"));
        window.Pump(SceneFit.FollowsWindow);
        WindowGeometry client = win32.Geometry(window.Handle);
        Assert.True(client.Width > 0 && client.Height > 0);
    }

    [Fact]
    public void EachMessageIsDecodedIntoTheWindowsOwnEvents()
    {
        // The class's procedure decodes each message into the window's queue; NextEvent hands them out in order. WM_CLOSE
        // is the window's own (it never destroys the window), every other message also goes to DefWindowProcW.
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        IWin32Window win32 = ServiceLookup.Get<IWin32Window>();
        Handle window = win32.Open("DENICE — decoding test", 320, 240);
        try
        {
            Drain(win32, window);
            Assert.Equal(0, Send(window, 0x0010, 0, 0));
            _ = Send(window, 0x001A, 0x1043, 0);
            _ = Send(window, 0x001A, 0x0047, 0);
            _ = Send(window, 0x0200, 0x0001, Point(10, 20));
            _ = Send(window, 0x0201, 0x0001, Point(11, 21));
            _ = Send(window, 0x0202, 0x0010, Point(12, 22));
            _ = Send(window, 0x0205, 0, Point(13, 23));
            _ = Send(window, 0x0207, 0x0010, Point(14, 24));
            _ = Send(window, 0x02A3, 0, 0);

            WindowEvent[] expected =
                [
                    new WindowEvent(WindowEventKind.CloseRequested, 0, 0, PointerButton.None, false, 0, 0, null),
                    new WindowEvent(WindowEventKind.ReduceMotionChanged, 0, 0, PointerButton.None, false, 0, 0, null),
                    new WindowEvent(WindowEventKind.PointerMoved, 10, 20, PointerButton.None, true, 0, 0, null),
                    new WindowEvent(WindowEventKind.PointerPressed, 11, 21, PointerButton.Left, true, 0, 0, null),
                    new WindowEvent(WindowEventKind.PointerReleased, 12, 22, PointerButton.Left, true, 0, 0, null),
                    new WindowEvent(WindowEventKind.PointerReleased, 13, 23, PointerButton.Right, false, 0, 0, null),
                    new WindowEvent(WindowEventKind.PointerPressed, 14, 24, PointerButton.Middle, true, 0, 0, null),
                    new WindowEvent(WindowEventKind.PointerLeft, 0, 0, PointerButton.None, false, 0, 0, null),
                ];

            // Windows also posts a mouse move by itself when any window opens, closes or moves under the cursor, and other
            // tests open real windows in parallel; only the one move this test sent, at (10, 20), is compared.
            WindowEvent[] decoded = Drain(win32, window).Where(next => next.Kind != WindowEventKind.PointerMoved || (next.X, next.Y) == (10, 20)).ToArray();
            Assert.Equal(expected, decoded);
        }
        finally
        {
            Assert.True(win32.Close(window));
        }

        Assert.Empty(OwnHandles.State<Win32WindowState>(window).Events);
    }

    [Fact]
    public void AWheelsScreenPointArrivesInClientCoordinatesWithItsDelta()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        IWin32Window win32 = ServiceLookup.Get<IWin32Window>();
        Handle window = win32.Open("DENICE — wheel test", 320, 240);
        try
        {
            Drain(win32, window);
            _ = Send(window, 0x020A, unchecked((nuint)(-120 << 16)), Point(0x100, 0x100));
            _ = Send(window, 0x020E, 240u << 16, Point(0x100, 0x100));

            WindowEvent[] wheels = Drain(win32, window);
            Assert.Equal(2, wheels.Length);
            Assert.All(wheels, wheel => Assert.Equal(WindowEventKind.Wheel, wheel.Kind));
            Assert.Equal((0, -120), (wheels[0].WheelX, wheels[0].WheelY));
            Assert.Equal((240, 0), (wheels[1].WheelX, wheels[1].WheelY));
            Assert.Equal((wheels[0].X, wheels[0].Y), (wheels[1].X, wheels[1].Y));
        }
        finally
        {
            _ = win32.Close(window);
        }
    }

    [Fact]
    public void AMonitorsNewDpiRectangleIsAppliedWithoutAnEvent()
    {
        // WM_DPICHANGED's second parameter points to the rectangle Windows suggests; the window takes it.
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        IWin32Window win32 = ServiceLookup.Get<IWin32Window>();
        Handle window = win32.Open("DENICE — DPI test", 320, 240);
        int[] suggested = [0x100, 0x100, 0x100 + 400, 0x100 + 300];
        GCHandle pinned = GCHandle.Alloc(suggested, GCHandleType.Pinned);
        try
        {
            Drain(win32, window);
            _ = Send(window, 0x02E0, 0x00900090, pinned.AddrOfPinnedObject());

            Assert.DoesNotContain(Drain(win32, window), next => next.Kind == WindowEventKind.Failed);
            Assert.True(win32.Geometry(window).Width > 0);
        }
        finally
        {
            pinned.Free();
            _ = win32.Close(window);
        }
    }

    [Fact]
    public void ClosingAWindowDestroysItAndItsLastMessageIsDecodedAsClosed()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        IWin32Window win32 = ServiceLookup.Get<IWin32Window>();
        Handle window = win32.Open("DENICE — close test", 320, 240);
        Win32WindowState state = OwnHandles.State<Win32WindowState>(window);
        Drain(win32, window);

        Assert.True(win32.Close(window));

        Assert.True(state.Destroyed);
        Assert.Null(win32.NextEvent(window));
        Assert.Throws<ObjectDisposedException>(() => win32.Geometry(window));
    }

    [Fact]
    public void AHandleThisOwnerDidNotMakeIsRefused()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        Handle foreign = new Win32WindowTestHandle(1);

        Assert.Throws<ArgumentException>(() => ServiceLookup.Get<IWin32Window>().Geometry(foreign));
        Assert.Throws<ArgumentException>(() => ServiceLookup.Get<IWin32Window>().Close(foreign));
        Assert.Throws<ArgumentNullException>(() => ServiceLookup.Get<IWin32Window>().Open(null!, 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Win32Window.Dispatch(null, 0, 0, 0, 0));
    }

    [Fact]
    public void EachFreshlyRegisteredPlatformsWindowGetsItsOwnMessages()
    {
        // The desktop window class is the process's: a platform registered fresh on a test layer finds it registered by an
        // earlier platform, and its own window must still get its messages. SC_CLOSE through DefWindowProcW sends WM_CLOSE
        // through the class's procedure, which only the window's own state takes.
        for (int platform = 1; platform <= 2; platform++)
        {
            using TestLayer t = TestLookup.Begin(Unfaked.Production);
            t.Register(PlatformServices.Register);
            using var window = WindowsWindow.Create(320, 240);
            Assert.True(window.IsOpen);

            _ = Send(window.Handle, SystemCommand, CloseCommand, 0);
            window.Pump(SceneFit.FollowsWindow);

            Assert.False(window.IsOpen, $"Platform {platform}'s window did not get its WM_CLOSE.");
        }
    }

    [Fact]
    public void WindowsOpenAtOnceFromTwoPlatformsEachGetTheirOwnMessages()
    {
        // Each window keeps the state it was created with: the second platform's registration, made while the first
        // platform's window is still open, must not take that window's messages. SC_CLOSE through DefWindowProcW sends
        // WM_CLOSE through the class's procedure to the window's own state.
        using TestLayer first = TestLookup.Begin(Unfaked.Production);
        first.Register(PlatformServices.Register);
        using var one = WindowsWindow.Create(320, 240);
        using TestLayer second = TestLookup.Begin(Unfaked.Production);
        second.Register(PlatformServices.Register);
        using var two = WindowsWindow.Create(320, 240);
        Assert.True(one.IsOpen && two.IsOpen);

        _ = Send(one.Handle, SystemCommand, CloseCommand, 0);
        one.Pump(SceneFit.FollowsWindow);
        two.Pump(SceneFit.FollowsWindow);

        Assert.False(one.IsOpen, "The first platform's window did not get its WM_CLOSE while the second platform's was open.");
        Assert.True(two.IsOpen, "The second platform's window took the first platform's WM_CLOSE.");

        _ = Send(two.Handle, SystemCommand, CloseCommand, 0);
        two.Pump(SceneFit.FollowsWindow);

        Assert.False(two.IsOpen, "The second platform's window did not get its WM_CLOSE.");
    }

    [Fact]
    public void AWindowOpensWhenAnotherThreadSetTheProcessesDpiAwarenessBetweenItsReadAndItsSet()
    {
        // Issue #106: two windows created at once on two threads. This one reads the process unaware, the other thread then
        // sets per-monitor awareness, and this one's set fails because Windows sets it only once. The process is aware, so
        // the window opens.
        var raced = new RacedDpiAwareness(laterAwareness: 2);

        Win32Window.RequirePerMonitorAwareness(raced.Read, raced.Set);

        Assert.Equal(1, raced.Sets);
        Assert.Equal(2, raced.Reads);
    }

    [Fact]
    public void NoWindowIsCreatedWhenTheProcessIsStillNotPerMonitorAwareAfterTheSet()
    {
        var raced = new RacedDpiAwareness(laterAwareness: 1);

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => Win32Window.RequirePerMonitorAwareness(raced.Read, raced.Set));

        Assert.Equal("DENICE requires per-monitor DPI awareness before native windows are created.", refused.Message);
        Assert.Equal(1, raced.Sets);
    }

    [Fact]
    public void AnAlreadyPerMonitorAwareProcessIsNotSetAgain()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        using var window = WindowsWindow.Create(320, 240);
        var raced = new RacedDpiAwareness(laterAwareness: 2) { FirstAwareness = Win32Window.ReadProcessDpiAwareness() };

        Win32Window.RequirePerMonitorAwareness(raced.Read, raced.Set);

        Assert.Equal(2, raced.FirstAwareness);
        Assert.Equal(0, raced.Sets);
    }

    // Sends a message to a window through its class's procedure, as Windows would.
    private static nint Send(Handle window, uint message, nuint wParam, nint lParam)
    {
        Win32WindowState state = OwnHandles.State<Win32WindowState>(window);
        return Win32Window.Dispatch(state, state.Window, message, wParam, lParam);
    }

    private static nint Point(int x, int y) => (nint)((y << 16) | (x & 0xFFFF));

    private static WindowEvent[] Drain(IWin32Window win32, Handle window)
    {
        var events = new List<WindowEvent>();
        while (win32.NextEvent(window) is { } next)
        {
            events.Add(next);
        }

        return [.. events];
    }

    /// <summary>A handle another assembly could make: the owner must refuse it.</summary>
    /// <param name="Value">Its value.</param>
    private sealed record Win32WindowTestHandle(nint Value) : Handle<nint>(Value);

    /// <summary>
    /// The process's awareness reads as another thread races it: the first read reports <see cref="FirstAwareness"/> and
    /// the set reports failure, as when another thread sets the process's awareness between this thread's read and set;
    /// every later read reports <c>laterAwareness</c>.
    /// </summary>
    /// <param name="laterAwareness">What reads after the first report.</param>
    private sealed class RacedDpiAwareness(int laterAwareness)
    {
        /// <summary>Gets or sets what the first read reports.</summary>
        internal int FirstAwareness { get; set; }

        /// <summary>Gets how many times the awareness was read.</summary>
        internal int Reads { get; private set; }

        /// <summary>Gets how many times the awareness was set.</summary>
        internal int Sets { get; private set; }

        internal int Read() => Reads++ == 0 ? FirstAwareness : laterAwareness;

        internal bool Set(int awareness)
        {
            Assert.Equal(2, awareness);
            Sets++;
            return false;
        }
    }
}
