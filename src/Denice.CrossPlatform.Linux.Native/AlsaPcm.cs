// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// The owned <see cref="IAlsaPcm"/> adapter: the single owner of <c>libasound</c> in the native owner table. Its
/// <c>LibraryImport</c> declarations are its own private members. It is made only in this assembly's
/// <see cref="Registration.Register"/> and handed out by the lookup as <see cref="IAlsaPcm"/> and as
/// <see cref="IAlsaRedirectionHost"/>.
/// </summary>
internal sealed partial class AlsaPcm : IAlsaPcm, IAlsaRedirectionHost
{
    private const string Library = "libasound.so.2";
    private const int Playback = 0;
    private const int Blocking = 0;
    private const int Silent = 1;

    /// <summary>Initializes a new instance of the <see cref="AlsaPcm"/> class; made only in <see cref="Registration.Register"/>.</summary>
    internal AlsaPcm()
    {
    }

    /// <inheritdoc />
    public int OpenPlayback(string name, out Handle? pcm)
    {
        int result = SndPcmOpen(out nint opened, name, Playback, Blocking);
        pcm = opened != 0 ? new AlsaPlayback(opened) : null;
        return result;
    }

    /// <inheritdoc />
    public int SetParams(Handle pcm, int format, int access, uint channels, uint rate, bool resample, uint latency)
    {
        nint opened = OwnHandles.Pointer<AlsaPlayback>(pcm);
        return SndPcmSetParams(opened, format, access, channels, rate, resample ? 1 : 0, latency);
    }

    /// <inheritdoc />
    public long WriteInterleaved(Handle pcm, ReadOnlySpan<float> interleaved, int channels)
    {
        nint opened = OwnHandles.Pointer<AlsaPlayback>(pcm);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        if (interleaved.Length % channels != 0)
        {
            throw new ArgumentException("The samples are not a whole number of frames.", nameof(interleaved));
        }

        return SndPcmWritei(opened, interleaved, (ulong)(interleaved.Length / channels));
    }

    /// <inheritdoc />
    public int Recover(Handle pcm, int failure)
    {
        nint opened = OwnHandles.Pointer<AlsaPlayback>(pcm);
        return SndPcmRecover(opened, failure, Silent);
    }

    /// <inheritdoc />
    public int Drop(Handle pcm)
    {
        nint opened = OwnHandles.Pointer<AlsaPlayback>(pcm);
        return SndPcmDrop(opened);
    }

    /// <inheritdoc />
    public int Close(Handle pcm)
    {
        nint opened = OwnHandles.Pointer<AlsaPlayback>(pcm);
        return SndPcmClose(opened);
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
