// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Failures;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using SkiaSharp;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A desktop window with no OS and no GPU: CPU raster surfaces stand in for the GPU ones, and its open and close, every
/// import, presentation, frame signal, event pump, iteration scope and title is recorded, so the shared desktop run is
/// tested on every OS. Its GPU finishes each frame as it is signalled, unless a test holds it back
/// (<see cref="HoldGpu"/>); a test can make an import or a present slow or blocking. Every call made while the frames'
/// lock is held (<see cref="Frames"/>) is refused and recorded, so the rule that the lock never wraps GPU work cannot
/// creep back.
/// </summary>
internal sealed class FakeDesktopWindow : IDesktopWindow, IWindowFrames
{
    private readonly List<string> _events;
    private readonly List<string> _lockedCalls = [];
    private long _signaled;
    private long _completed;
    private Thread? _drawingThread;

    /// <summary>Initializes a new instance of the <see cref="FakeDesktopWindow"/> class.</summary>
    /// <param name="events">The run's shared event log.</param>
    internal FakeDesktopWindow(List<string> events) => _events = events;

    /// <inheritdoc />
    public bool IsOpen => OpenWhen?.Invoke() ?? Shown;

    /// <inheritdoc />
    public SKSizeI PixelSize { get; set; } = new(SceneDrawing.Width, SceneDrawing.Height);

    /// <inheritdoc />
    public SKSizeI PointSize { get; set; } = new(SceneDrawing.Width, SceneDrawing.Height);

    /// <inheritdoc />
    public string Renderer => "fake renderer";

    /// <inheritdoc />
    public bool ReleaseFailed { get; set; }

    /// <inheritdoc />
    public long CompletedFrames
    {
        get
        {
            Guard(nameof(CompletedFrames));
            OnCompletedFramesRead?.Invoke();
            return Volatile.Read(ref _completed);
        }
    }

    /// <summary>Gets or sets the frames whose lock no call may be made under; set by tests that make the frames.</summary>
    internal DesktopFrames? Frames { get; set; }

    /// <summary>Gets or sets a value indicating whether the GPU holds back finishing the signalled frames.</summary>
    internal bool HoldGpu { get; set; }

    /// <summary>Gets or sets what each import does before it returns, such as a slow GPU copy.</summary>
    internal Action? DuringImport { get; set; }

    /// <summary>Gets or sets what each read of <see cref="CompletedFrames"/> does first, such as finishing the held-back GPU.</summary>
    internal Action? OnCompletedFramesRead { get; set; }

    /// <summary>Gets or sets what each present does before it returns, such as a blocked screen.</summary>
    internal Action? DuringPresent { get; set; }

    /// <summary>Gets the calls made while the frames' lock was held, each refused.</summary>
    internal IReadOnlyList<string> LockedCalls
    {
        get
        {
            lock (_lockedCalls)
            {
                return [.. _lockedCalls];
            }
        }
    }

    /// <summary>Gets the frames signalled, in order.</summary>
    internal List<long> Signals { get; } = [];

    /// <summary>Gets a value indicating whether the draw context is bound to a thread.</summary>
    internal bool Drawing => Volatile.Read(ref _drawingThread) is not null;

    internal bool Shown { get; set; } = true;

    /// <summary>Gets or sets the failure opening the window throws, as a window whose graphics cannot run does.</summary>
    internal Exception? OpenFailure { get; set; }

    /// <summary>Gets the run's graphics failures the window was opened with.</summary>
    internal CallbackFailures? Graphics { get; private set; }

    internal Func<bool>? OpenWhen { get; set; }

    internal int OpenScopes { get; private set; }

    internal int Iterations { get; private set; }

    internal int Pumps { get; private set; }

    /// <summary>Gets how the scene sat in the window at each pump, as the core gave it.</summary>
    internal List<SceneFit> Fits { get; } = [];

    internal Action<IPlatformBrowser>? OnPump { get; set; }

    internal Exception? ImportFailure { get; set; }

    internal List<SKSizeI> CreatedSurfaces { get; } = [];

    internal List<Import> Imports { get; } = [];

    internal List<Presentation> Presented { get; } = [];

    internal List<string> Titles { get; } = [];

    internal int Closes { get; private set; }

    /// <inheritdoc />
    public void Open(int width, int height, CallbackFailures graphics)
    {
        _events.Add($"window open {width}x{height}");
        if (OpenFailure is { } failure)
        {
            throw failure;
        }

        Graphics = graphics;
    }

    /// <inheritdoc />
    public void Close()
    {
        Closes++;
        _events.Add("window close");
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // The test owns the fake and the run closes it: nothing more is released.
    }

    /// <inheritdoc />
    public IDisposable BeginIteration()
    {
        OpenScopes++;
        Iterations++;
        return new Scope(this);
    }

    /// <inheritdoc />
    public void BeginDrawing()
    {
        Guard(nameof(BeginDrawing));
        if (Interlocked.CompareExchange(ref _drawingThread, Thread.CurrentThread, null) is not null)
        {
            throw new InvalidOperationException("The draw context is already bound to a thread.");
        }

        _events.Add("begin drawing");
    }

    /// <inheritdoc />
    public void EndDrawing()
    {
        Guard(nameof(EndDrawing));
        if (Interlocked.Exchange(ref _drawingThread, null) is not null)
        {
            _events.Add("end drawing");
        }
    }

    /// <inheritdoc />
    public void PumpEvents(SceneFit fit)
    {
        Pumps++;
        Fits.Add(fit);
        OnPump?.Invoke(ServiceLookup.Get<IPlatformBrowser>());
    }

    /// <inheritdoc />
    public SKSurface CreateSurface(int width, int height)
    {
        RequireDrawThread(nameof(CreateSurface));
        CreatedSurfaces.Add(new SKSizeI(width, height));
        return SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
    }

    /// <inheritdoc />
    public void ImportBrowserFrame(BrowserLayer layer, int picture, Handle frame, CefColorType format, int width, int height)
    {
        Guard(nameof(ImportBrowserFrame));
        if (ImportFailure is { } failure)
        {
            throw failure;
        }

        DuringImport?.Invoke();
        lock (Imports)
        {
            Imports.Add(new Import(layer, picture, frame is not null && frame.TryValue(out nint texture) ? texture : 0, format, width, height));
        }
    }

    /// <inheritdoc />
    public void Present(double seconds, in SceneLayout layout, bool toScreen)
    {
        RequireDrawThread(nameof(Present));
        DuringPresent?.Invoke();
        _events.Add(toScreen ? "present" : "draw off screen");
        lock (Presented)
        {
            Presented.Add(new Presentation(seconds, layout.PixelSize, layout.SceneSize, layout.SceneDestination, layout.WindowSize, layout.WindowDestination, layout.OrbSlot, layout.PageSource, layout.PopupSource, layout.PopupDestination, layout.Look, layout.Pose.Degraded, layout.Pose.Faster, toScreen, layout.StartupFailure));
        }
    }

    /// <inheritdoc />
    public void SignalFrame(long frame)
    {
        RequireDrawThread(nameof(SignalFrame));
        if (frame + 1 <= Volatile.Read(ref _signaled))
        {
            throw new InvalidOperationException("Each signalled frame must be above the last.");
        }

        lock (Signals)
        {
            Signals.Add(frame);
        }

        Volatile.Write(ref _signaled, frame + 1);
        if (!HoldGpu)
        {
            FinishGpu();
        }
    }

    /// <inheritdoc />
    public void ShowStatus(string message) => Titles.Add(message);

    /// <summary>Finishes every signalled frame on the held-back GPU.</summary>
    internal void FinishGpu() => Volatile.Write(ref _completed, Volatile.Read(ref _signaled));

    private void Guard(string call)
    {
        if (Frames is { HoldsLock: true })
        {
            lock (_lockedCalls)
            {
                _lockedCalls.Add(call);
            }

            throw new InvalidOperationException($"The window's {call} was called under the frames' lock.");
        }
    }

    private void RequireDrawThread(string call)
    {
        Guard(call);
        if (!ReferenceEquals(Volatile.Read(ref _drawingThread), Thread.CurrentThread))
        {
            throw new InvalidOperationException($"The window's {call} was called off the thread the draw context is bound to.");
        }
    }

    /// <summary>One imported browser frame.</summary>
    /// <param name="Layer">Its layer.</param>
    /// <param name="Picture">The layer's picture it was copied into.</param>
    /// <param name="Texture">Its borrowed texture.</param>
    /// <param name="Format">Its Chromium color type.</param>
    /// <param name="Width">Its width.</param>
    /// <param name="Height">Its height.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Import(BrowserLayer Layer, int Picture, nint Texture, CefColorType Format, int Width, int Height);

    /// <summary>One presented frame and the layout it was drawn from.</summary>
    /// <param name="Seconds">The frame's time.</param>
    /// <param name="Size">The composition's pixel size.</param>
    /// <param name="SceneSize">The scene's size in points.</param>
    /// <param name="SceneDestination">Where the scene landed.</param>
    /// <param name="WindowSize">The window's drawable size in pixels.</param>
    /// <param name="WindowDestination">Where the composition landed in the window.</param>
    /// <param name="OrbSlot">Where the orb was drawn, if it had a slot.</param>
    /// <param name="PageSource">The page's picture and visible rectangle, if shown.</param>
    /// <param name="PopupSource">The popup's picture and visible rectangle, if shown.</param>
    /// <param name="PopupDestination">The popup's rectangle in the scene.</param>
    /// <param name="Look">How the orb looked.</param>
    /// <param name="Degraded">How Degraded showed on the orb.</param>
    /// <param name="Faster">Whether the orb played the faster mode (the OS's Reduce Motion setting off).</param>
    /// <param name="ToScreen">Whether it reached the screen.</param>
    /// <param name="StartupFailure">The mandatory startup failure's cause drawn in the lower left, if any.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Presentation(double Seconds, SKSizeI Size, SKSizeI SceneSize, SKRect SceneDestination, SKSizeI WindowSize, SKRect WindowDestination, SKRect? OrbSlot, PictureSource? PageSource, PictureSource? PopupSource, SKRect PopupDestination, OrbLook Look, OrbDegradedLook Degraded, bool Faster, bool ToScreen, string? StartupFailure);

    private sealed class Scope(FakeDesktopWindow window) : IDisposable
    {
        public void Dispose() => window.OpenScopes--;
    }
}
