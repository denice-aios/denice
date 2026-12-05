// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Desktop.Browser;
using Denice.Desktop.Frames;
using SkiaSharp;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// A desktop window with no OS and no GPU: CPU raster surfaces stand in for the GPU ones, and every import, presentation,
/// event pump, iteration scope and title is recorded, so the shared desktop run is tested on every OS.
/// </summary>
internal sealed class FakeDesktopWindow : IDesktopWindow
{
    private readonly List<string> _events;
    private int _gpuScopes;

    /// <summary>Initializes a new instance of the <see cref="FakeDesktopWindow"/> class.</summary>
    /// <param name="events">The run's shared event log.</param>
    internal FakeDesktopWindow(List<string> events) => _events = events;

    /// <inheritdoc />
    public bool IsOpen => OpenWhen?.Invoke() ?? Open;

    /// <inheritdoc />
    public SKSizeI PixelSize { get; set; } = new(OrbScene.Width, OrbScene.Height);

    /// <inheritdoc />
    public SKSizeI PointSize { get; set; } = new(OrbScene.Width, OrbScene.Height);

    /// <inheritdoc />
    public string Renderer => "fake renderer";

    /// <inheritdoc />
    public bool ReleaseFailed { get; set; }

    internal bool Open { get; set; } = true;

    internal Func<bool>? OpenWhen { get; set; }

    internal int OpenScopes { get; private set; }

    /// <summary>Gets the GPU scopes open now: the frames bind the window's GPU only while they draw or import.</summary>
    internal int OpenGpuScopes => Volatile.Read(ref _gpuScopes);

    internal int Iterations { get; private set; }

    internal int Pumps { get; private set; }

    internal Action<IPlatformBrowser>? OnPump { get; set; }

    internal Exception? ImportFailure { get; set; }

    internal List<SKSizeI> CreatedSurfaces { get; } = [];

    internal List<Import> Imports { get; } = [];

    internal List<Presentation> Presented { get; } = [];

    internal List<string> Titles { get; } = [];

    internal int Disposals { get; private set; }

    /// <inheritdoc />
    public void Dispose()
    {
        Disposals++;
        _events.Add("window dispose");
    }

    /// <inheritdoc />
    public IDisposable BeginIteration()
    {
        OpenScopes++;
        Iterations++;
        return new Scope(this);
    }

    /// <inheritdoc />
    public IDisposable UseGpu()
    {
        Interlocked.Increment(ref _gpuScopes);
        return new GpuScope(() => Interlocked.Decrement(ref _gpuScopes));
    }

    /// <inheritdoc />
    public void PumpEvents(IPlatformBrowser browser)
    {
        Pumps++;
        OnPump?.Invoke(browser);
    }

    /// <inheritdoc />
    public SKSurface CreateSurface(int width, int height)
    {
        CreatedSurfaces.Add(new SKSizeI(width, height));
        return SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
    }

    /// <inheritdoc />
    public void ImportBrowserFrame(BrowserLayer layer, scoped in BrowserGpuBuffer buffer, int format, int width, int height)
    {
        if (ImportFailure is { } failure)
        {
            throw failure;
        }

        Imports.Add(new Import(layer, buffer.SharedTexture, format, width, height));
    }

    /// <inheritdoc />
    public void Present(double seconds, in SceneLayout layout)
    {
        _events.Add("present");
        Presented.Add(new Presentation(seconds, layout.PixelSize, layout.SceneSize, layout.SceneDestination, layout.OrbSlot, layout.PageSource, layout.PopupSource, layout.PopupDestination, layout.Look));
    }

    /// <inheritdoc />
    public void ShowStatus(string message) => Titles.Add(message);

    /// <summary>One imported browser frame.</summary>
    /// <param name="Layer">Its layer.</param>
    /// <param name="Texture">Its borrowed texture.</param>
    /// <param name="Format">Its Chromium color type.</param>
    /// <param name="Width">Its width.</param>
    /// <param name="Height">Its height.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Import(BrowserLayer Layer, nint Texture, int Format, int Width, int Height);

    /// <summary>One presented frame and the layout it was drawn from.</summary>
    /// <param name="Seconds">The frame's time.</param>
    /// <param name="Size">The window's pixel size.</param>
    /// <param name="SceneSize">The scene's size in points.</param>
    /// <param name="SceneDestination">Where the scene landed.</param>
    /// <param name="OrbSlot">Where the orb was drawn, if it had a slot.</param>
    /// <param name="PageSource">The page's visible rectangle, if shown.</param>
    /// <param name="PopupSource">The popup's visible rectangle, if shown.</param>
    /// <param name="PopupDestination">The popup's rectangle in the scene.</param>
    /// <param name="Look">How the orb looked.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Presentation(double Seconds, SKSizeI Size, SKSizeI SceneSize, SKRect SceneDestination, SKRect? OrbSlot, SKRect? PageSource, SKRect? PopupSource, SKRect PopupDestination, OrbLook Look);

    private sealed class Scope(FakeDesktopWindow window) : IDisposable
    {
        public void Dispose() => window.OpenScopes--;
    }
}
