// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The owned <see cref="IAlsaPcm"/> adapter: the single owner of <c>libasound</c> in the native owner table. Its
/// <c>LibraryImport</c> declarations are its own private members. It is <c>internal</c> with a <c>private</c>
/// constructor and handed out only as its interface.
/// </summary>
internal sealed partial class AlsaPcm : IAlsaPcm, IAlsaRedirectionHost
{
    private const string Library = "libasound.so.2";
    private const int Playback = 0;
    private const int Blocking = 0;
    private const int Silent = 1;

    private static readonly AlsaPcm Instance = new();

    // Private constructor (Wall 1): only this class constructs it.
    private AlsaPcm()
    {
    }

    /// <summary>Gets the ALSA owner, as its interface.</summary>
    internal static IAlsaPcm Shared => Instance;

    /// <summary>Gets the ALSA owner's browser-redirection side, as its interface.</summary>
    internal static IAlsaRedirectionHost RedirectionHost => Instance;

    /// <inheritdoc />
    public int OpenPlayback(string name, out nint pcm) => SndPcmOpen(out pcm, name, Playback, Blocking);

    /// <inheritdoc />
    public int SetParams(nint pcm, int format, int access, uint channels, uint rate, bool resample, uint latency)
    {
        ArgumentOutOfRangeException.ThrowIfZero(pcm);
        return SndPcmSetParams(pcm, format, access, channels, rate, resample ? 1 : 0, latency);
    }

    /// <inheritdoc />
    public long WriteInterleaved(nint pcm, ReadOnlySpan<float> interleaved, int channels)
    {
        ArgumentOutOfRangeException.ThrowIfZero(pcm);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        if (interleaved.Length % channels != 0)
        {
            throw new ArgumentException("The samples are not a whole number of frames.", nameof(interleaved));
        }

        return SndPcmWritei(pcm, interleaved, (ulong)(interleaved.Length / channels));
    }

    /// <inheritdoc />
    public int Recover(nint pcm, int error)
    {
        ArgumentOutOfRangeException.ThrowIfZero(pcm);
        return SndPcmRecover(pcm, error, Silent);
    }

    /// <inheritdoc />
    public int Drop(nint pcm)
    {
        ArgumentOutOfRangeException.ThrowIfZero(pcm);
        return SndPcmDrop(pcm);
    }

    /// <inheritdoc />
    public int Close(nint pcm)
    {
        ArgumentOutOfRangeException.ThrowIfZero(pcm);
        return SndPcmClose(pcm);
    }

    [LibraryImport(Library, EntryPoint = "snd_pcm_open", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SndPcmOpen(out nint pcm, string name, int stream, int mode);

    [LibraryImport(Library, EntryPoint = "snd_pcm_set_params")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SndPcmSetParams(nint pcm, int format, int access, uint channels, uint rate, int resample, uint latency);

    [LibraryImport(Library, EntryPoint = "snd_pcm_writei")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial long SndPcmWritei(nint pcm, ReadOnlySpan<float> buffer, ulong frames);

    [LibraryImport(Library, EntryPoint = "snd_pcm_recover")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SndPcmRecover(nint pcm, int error, int silent);

    [LibraryImport(Library, EntryPoint = "snd_pcm_drop")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SndPcmDrop(nint pcm);

    [LibraryImport(Library, EntryPoint = "snd_pcm_close")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int SndPcmClose(nint pcm);
}
