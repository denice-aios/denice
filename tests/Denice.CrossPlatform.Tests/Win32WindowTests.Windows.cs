// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Composition;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Windows.Desktop;
using Denice.CrossPlatform.Windows.Native;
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
    [Fact]
    public void ADesktopWindowShowsItsTitleReportsItsClientAreaPumpsItsMessagesAndCloses()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        var window = WindowsWindow.Create(320, 240, new CallbackFailures());
        try
        {
            window.ShowTitle("DENICE — Recording failed: disk full");
            window.Pump(SceneFit.FollowsWindow);
            SKSizeI size = window.GetClientSize();

            Assert.True(size.Width > 0 && size.Height > 0, $"The client area is {size.Width}x{size.Height}.");
            int dpi = ServiceLookup.Get<IWin32Window>().WindowDpi(window.Handle);
            Assert.True(dpi >= 96, $"The window's monitor reports {dpi} DPI.");
            Assert.Equal(WindowsWindow.ToPoints(size, dpi), window.GetClientPoints());
            Assert.True(window.IsOpen);
            Assert.Equal(2, ServiceLookup.Get<IWin32Window>().ReadProcessDpiAwareness());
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
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        using var window = WindowsWindow.Create(320, 240, new CallbackFailures());
        nint handle = window.Handle;
        var point = new WindowPoint { X = 0x100, Y = 0x100 };

        Assert.True(ServiceLookup.Get<IWin32Window>().ScreenToClient(handle, ref point));
        ServiceLookup.Get<IWin32Window>().CaptureMouse(handle, capture: true);
        ServiceLookup.Get<IWin32Window>().CaptureMouse(handle, capture: false);
        _ = ServiceLookup.Get<IWin32Window>().TrackMouseLeave(handle);
        Assert.True(ServiceLookup.Get<IWin32Window>().SetWindowPosition(handle, new WindowRectangle { Left = 0x100, Top = 0x100, Right = 0x100 + 400, Bottom = 0x100 + 300 }));
        Assert.True(ServiceLookup.Get<IWin32Window>().SetWindowText(handle, "DENICE — Win32 owner test"));
        window.Pump(SceneFit.FollowsWindow);
        Assert.True(ServiceLookup.Get<IWin32Window>().GetClientRect(handle, out WindowRectangle client));
        Assert.True(client.Right > client.Left && client.Bottom > client.Top);
    }

    [Fact]
    public void ARectangleAMessagePointsToIsRead()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        var expected = new WindowRectangle { Left = 1, Top = 2, Right = 30, Bottom = 40 };
        WindowRectangle[] storage = [expected];
        GCHandle pinned = GCHandle.Alloc(storage, GCHandleType.Pinned);
        try
        {
            Assert.Equal(expected, ServiceLookup.Get<IWin32Window>().ReadRectangle(pinned.AddrOfPinnedObject()));
        }
        finally
        {
            pinned.Free();
        }
    }

    [Fact]
    public void AZeroHandleAnEmptyNameOrAnUnknownAwarenessIsRefusedBeforeTheNativeCall()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        var point = default(WindowPoint);

        Assert.Throws<ArgumentOutOfRangeException>(() => ServiceLookup.Get<IWin32Window>().SetProcessDpiAwareness(3));
        Assert.Throws<ArgumentOutOfRangeException>(() => ServiceLookup.Get<IWin32Window>().SetProcessDpiAwareness(-1));
        Assert.Throws<ArgumentException>(() => ServiceLookup.Get<IWin32Window>().RegisterClass(string.Empty, 0));
        Assert.Throws<ArgumentException>(() => ServiceLookup.Get<IWin32Window>().CreateWindow(string.Empty, "title", 0, 0, 0, 1, 1, 0, new IgnoringProcedure()));
        Assert.Throws<ArgumentNullException>(() => ServiceLookup.Get<IWin32Window>().CreateWindow("DeniceUnused", null!, 0, 0, 0, 1, 1, 0, new IgnoringProcedure()));
        Assert.Throws<ArgumentNullException>(() => ServiceLookup.Get<IWin32Window>().CreateWindow("DeniceUnused", "title", 0, 0, 0, 1, 1, 0, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => ServiceLookup.Get<IWin32Window>().DefaultProcedure(0, 0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ServiceLookup.Get<IWin32Window>().DestroyWindow(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ServiceLookup.Get<IWin32Window>().ShowWindow(0, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => ServiceLookup.Get<IWin32Window>().GetClientRect(0, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => ServiceLookup.Get<IWin32Window>().CaptureMouse(0, capture: true));
        Assert.Throws<ArgumentOutOfRangeException>(() => ServiceLookup.Get<IWin32Window>().TrackMouseLeave(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ServiceLookup.Get<IWin32Window>().ScreenToClient(0, ref point));
        Assert.Throws<ArgumentOutOfRangeException>(() => ServiceLookup.Get<IWin32Window>().SetWindowPosition(0, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => ServiceLookup.Get<IWin32Window>().ReadRectangle(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ServiceLookup.Get<IWin32Window>().SetWindowText(0, "title"));
        Assert.Throws<ArgumentNullException>(() => ServiceLookup.Get<IWin32Window>().SetWindowText(1, null!));
    }

    [Fact]
    public void EachFreshlyRegisteredPlatformsWindowGetsItsOwnMessages()
    {
        // The desktop window class is the process's: a platform registered fresh on a test layer finds it registered by an
        // earlier platform, and its own window must still get its messages. SC_CLOSE through DefWindowProcW sends WM_CLOSE
        // through the class's procedure, which only the window's own procedure routes to the window.
        for (int platform = 1; platform <= 2; platform++)
        {
            using TestLayer t = TestLookup.Begin(Unfaked.Production);
            t.Register(PlatformServices.Register);
            using var window = WindowsWindow.Create(320, 240, new CallbackFailures());
            Assert.True(window.IsOpen);

            _ = ServiceLookup.Get<IWin32Window>().DefaultProcedure(window.Handle, 0x0112, 0xF060, 0);

            Assert.False(window.IsOpen, $"Platform {platform}'s window did not get its WM_CLOSE.");
        }
    }

    [Fact]
    public void WindowsOpenAtOnceFromTwoPlatformsEachGetTheirOwnMessages()
    {
        // Each window keeps the procedure it was created with: the second platform's registration, made while the first
        // platform's window is still open, must not take that window's messages. SC_CLOSE through DefWindowProcW sends
        // WM_CLOSE through the class's procedure to the window's own procedure.
        using TestLayer first = TestLookup.Begin(Unfaked.Production);
        first.Register(PlatformServices.Register);
        using var one = WindowsWindow.Create(320, 240, new CallbackFailures());
        using TestLayer second = TestLookup.Begin(Unfaked.Production);
        second.Register(PlatformServices.Register);
        using var two = WindowsWindow.Create(320, 240, new CallbackFailures());
        Assert.True(one.IsOpen && two.IsOpen);

        _ = ServiceLookup.Get<IWin32Window>().DefaultProcedure(one.Handle, 0x0112, 0xF060, 0);

        Assert.False(one.IsOpen, "The first platform's window did not get its WM_CLOSE while the second platform's was open.");
        Assert.True(two.IsOpen, "The second platform's window took the first platform's WM_CLOSE.");

        _ = ServiceLookup.Get<IWin32Window>().DefaultProcedure(two.Handle, 0x0112, 0xF060, 0);

        Assert.False(two.IsOpen, "The second platform's window did not get its WM_CLOSE.");
    }

    [Fact]
    public void AWindowOpensWhenAnotherThreadSetTheProcessesDpiAwarenessBetweenItsReadAndItsSet()
    {
        // Issue #106: two windows created at once on two threads. This one reads the process unaware, the other thread then
        // sets per-monitor awareness, and this one's set fails because Windows sets it only once. The process is aware, so
        // the window opens.
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        RacedDpiAwareness raced = null!;
        t.Wrap<IWin32Window>(real => raced = new RacedDpiAwareness(real, laterAwareness: null));

        using var window = WindowsWindow.Create(320, 240, new CallbackFailures());

        Assert.True(window.IsOpen);
        Assert.Equal(1, raced.Sets);
        Assert.Equal(2, ServiceLookup.Get<IWin32Window>().ReadProcessDpiAwareness());
    }

    [Fact]
    public void NoWindowIsCreatedWhenTheProcessIsStillNotPerMonitorAwareAfterTheSet()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        RacedDpiAwareness raced = null!;
        t.Wrap<IWin32Window>(real => raced = new RacedDpiAwareness(real, laterAwareness: 1));

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => WindowsWindow.Create(320, 240, new CallbackFailures()));

        Assert.Equal("DENICE requires per-monitor DPI awareness before native windows are created.", refused.Message);
        Assert.Equal(1, raced.Sets);
    }

    /// <summary>A window procedure target that handles nothing.</summary>
    private sealed class IgnoringProcedure : IWindowProcedureTarget
    {
        public bool Handle(nint window, uint message, nuint wParam, nint lParam) => false;
    }

    /// <summary>
    /// The real Win32 owner whose first awareness read reports the process unaware and whose set reports failure, as when
    /// another thread sets the process's awareness between this thread's read and set. The set still reaches Windows, so
    /// the process really is per-monitor aware afterwards; every later read is the real one, or
    /// <c>laterAwareness</c> when given. Every other step is the real owner's.
    /// </summary>
    /// <param name="inner">The real owner.</param>
    /// <param name="laterAwareness">What reads after the first report, or <see langword="null"/> for the real awareness.</param>
    private sealed class RacedDpiAwareness(IWin32Window inner, int? laterAwareness) : IWin32Window
    {
        private bool _read;

        /// <summary>Gets how many times the awareness was set.</summary>
        internal int Sets { get; private set; }

        public bool ReadClientAreaAnimation() => inner.ReadClientAreaAnimation();

        public int ReadProcessDpiAwareness()
        {
            if (!_read)
            {
                _read = true;
                return 0;
            }

            return laterAwareness ?? inner.ReadProcessDpiAwareness();
        }

        public bool SetProcessDpiAwareness(int awareness)
        {
            Sets++;
            _ = inner.SetProcessDpiAwareness(awareness);
            return false;
        }

        public int WindowDpi(nint window) => inner.WindowDpi(window);

        public ushort RegisterClass(string className, nint instance) => inner.RegisterClass(className, instance);

        public nint CreateWindow(string className, string title, uint style, int x, int y, int width, int height, nint instance, IWindowProcedureTarget procedure) =>
            inner.CreateWindow(className, title, style, x, y, width, height, instance, procedure);

        public nint DefaultProcedure(nint window, uint message, nuint wParam, nint lParam) => inner.DefaultProcedure(window, message, wParam, lParam);

        public bool DestroyWindow(nint window) => inner.DestroyWindow(window);

        public void ShowWindow(nint window, int command) => inner.ShowWindow(window, command);

        public bool PumpMessage(out WindowMessage message) => inner.PumpMessage(out message);

        public bool GetClientRect(nint window, out WindowRectangle rectangle) => inner.GetClientRect(window, out rectangle);

        public void CaptureMouse(nint window, bool capture) => inner.CaptureMouse(window, capture);

        public bool TrackMouseLeave(nint window) => inner.TrackMouseLeave(window);

        public bool ScreenToClient(nint window, ref WindowPoint point) => inner.ScreenToClient(window, ref point);

        public bool SetWindowPosition(nint window, WindowRectangle rectangle) => inner.SetWindowPosition(window, rectangle);

        public WindowRectangle ReadRectangle(nint rectangle) => inner.ReadRectangle(rectangle);

        public bool SetWindowText(nint window, string text) => inner.SetWindowText(window, text);
    }
}
