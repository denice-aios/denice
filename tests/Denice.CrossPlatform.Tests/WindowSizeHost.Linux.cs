// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.Desktop.Frames;
using Denice.Desktop.Recording;
using SkiaSharp;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The real OS encoder, wrapped on a fixture's layer (<c>t.Wrap&lt;IVideoEncoder&gt;</c>), that keeps the pixel size of the
/// run's window when the recording starts, so a fixture checks the recording against the window the OS really gave
/// (maximized, or whatever the window manager chose) instead of the size the run asked for. Every call goes to the real
/// encoder.
/// </summary>
/// <param name="encoder">The OS's real encoder.</param>
/// <param name="observeAudio">An optional test tap for the recorder's audio input.</param>
internal sealed class WindowSizeHost(IVideoEncoder encoder, Func<IAudioTrackInput, IAudioTrackInput>? observeAudio = null) : IVideoEncoder
{
    private IAudioTrackInput? _audio;

    /// <inheritdoc />
    public string Name => encoder.Name;

    /// <inheritdoc />
    public IAudioTrackInput Audio => observeAudio is null ? encoder.Audio : _audio ??= observeAudio(encoder.Audio);

    /// <inheritdoc />
    public bool IsReadyForVideo => encoder.IsReadyForVideo;

    /// <inheritdoc />
    public string Readiness => encoder.Readiness;

    /// <summary>Gets the window's pixel size when the recording started, or null when none did.</summary>
    internal SKSizeI? RecordedWindowSize { get; private set; }

    /// <inheritdoc />
    public void Start(string path, SKSizeI size)
    {
        RecordedWindowSize = ServiceLookup.Get<IDesktopWindow>().PixelSize;
        encoder.Start(path, size);
    }

    /// <inheritdoc />
    public void Close() => encoder.Close();

    /// <inheritdoc />
    public void ThrowIfFailed() => encoder.ThrowIfFailed();

    /// <inheritdoc />
    public void Capture(long frameIndex) => encoder.Capture(frameIndex);

    /// <inheritdoc />
    public bool IsCaptured(long frameIndex) => encoder.IsCaptured(frameIndex);

    /// <inheritdoc />
    public void Submit(long frameIndex, int fps) => encoder.Submit(frameIndex, fps);

    /// <inheritdoc />
    public void EndVideo() => encoder.EndVideo();

    /// <inheritdoc />
    public bool FinishWriting() => encoder.FinishWriting();

    /// <inheritdoc />
    public void Cancel() => encoder.Cancel();

    /// <inheritdoc />
    public void Dispose() => encoder.Dispose();
}
