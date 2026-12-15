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
/// <param name="observeVideo">An optional test tap for video capture, submission and the end-of-stream signal.</param>
internal sealed class WindowSizeHost(IVideoEncoder encoder, Func<IAudioTrackInput, IAudioTrackInput>? observeAudio = null, Action<IVideoEncoder, string, long>? observeVideo = null) : IVideoEncoder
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
    public void Start(string path, SKSizeI size, int framesPerSecond)
    {
        RecordedWindowSize = ServiceLookup.Get<IDesktopWindow>().PixelSize;
        encoder.Start(path, size, framesPerSecond);
    }

    /// <inheritdoc />
    public void Close() => encoder.Close();

    /// <inheritdoc />
    public void ThrowIfFailed() => encoder.ThrowIfFailed();

    /// <inheritdoc />
    public void Capture(long frameIndex)
    {
        observeVideo?.Invoke(encoder, "capture-start", frameIndex);
        encoder.Capture(frameIndex);
        observeVideo?.Invoke(encoder, "capture-end", frameIndex);
    }

    /// <inheritdoc />
    public bool IsCaptured(long frameIndex) => encoder.IsCaptured(frameIndex);

    /// <inheritdoc />
    public void Submit(long frameIndex, int fps)
    {
        observeVideo?.Invoke(encoder, "submit-start", frameIndex);
        encoder.Submit(frameIndex, fps);
        observeVideo?.Invoke(encoder, "submit-end", frameIndex);
    }

    /// <inheritdoc />
    public void EndVideo()
    {
        observeVideo?.Invoke(encoder, "end-video-start", -1);
        encoder.EndVideo();
        observeVideo?.Invoke(encoder, "end-video-end", -1);
    }

    /// <inheritdoc />
    public bool FinishWriting() => encoder.FinishWriting();

    /// <inheritdoc />
    public void Cancel() => encoder.Cancel();

    /// <inheritdoc />
    public void Dispose() => encoder.Dispose();
}
