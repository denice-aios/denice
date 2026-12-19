// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// DENICE's own ALSA playback PCM (<c>libasound</c>): the one owner of libasound in the native owner table, the mixer
/// output used when no PulseAudio-compatible server answers.
/// </summary>
public interface IAlsaPcm
{
    /// <summary>Opens a playback PCM in blocking mode (<c>snd_pcm_open</c>).</summary>
    /// <param name="name">The PCM name, such as "default".</param>
    /// <param name="pcm">Receives the PCM, or <see langword="null"/> when it did not open.</param>
    /// <returns>Negative on failure.</returns>
    int OpenPlayback(string name, out Handle? pcm);

    /// <summary>Sets the PCM's format, access, channels, rate and latency (<c>snd_pcm_set_params</c>).</summary>
    /// <param name="pcm">The PCM <see cref="OpenPlayback"/> opened.</param>
    /// <param name="format">The snd_pcm_format_t.</param>
    /// <param name="access">The snd_pcm_access_t.</param>
    /// <param name="channels">The channels.</param>
    /// <param name="rate">The rate.</param>
    /// <param name="resample">Whether ALSA may resample.</param>
    /// <param name="latency">The latency in microseconds.</param>
    /// <returns>Negative on failure.</returns>
    int SetParams(Handle pcm, int format, int access, uint channels, uint rate, bool resample, uint latency);

    /// <summary>Writes interleaved frames, blocking until the device takes them (<c>snd_pcm_writei</c>).</summary>
    /// <param name="pcm">The PCM <see cref="OpenPlayback"/> opened.</param>
    /// <param name="interleaved">The interleaved float samples; a whole number of frames.</param>
    /// <param name="channels">The channels per frame.</param>
    /// <returns>The frames written, or a negative error.</returns>
    long WriteInterleaved(Handle pcm, ReadOnlySpan<float> interleaved, int channels);

    /// <summary>Recovers the PCM from an underrun or suspend without printing (<c>snd_pcm_recover</c>).</summary>
    /// <param name="pcm">The PCM <see cref="OpenPlayback"/> opened.</param>
    /// <param name="failure">The negative error a write returned.</param>
    /// <returns>Negative when the PCM could not be recovered.</returns>
    int Recover(Handle pcm, int failure);

    /// <summary>Stops the PCM, dropping pending frames (<c>snd_pcm_drop</c>).</summary>
    /// <param name="pcm">The PCM <see cref="OpenPlayback"/> opened.</param>
    /// <returns>Negative on failure.</returns>
    int Drop(Handle pcm);

    /// <summary>Closes the PCM (<c>snd_pcm_close</c>).</summary>
    /// <param name="pcm">The PCM <see cref="OpenPlayback"/> opened.</param>
    /// <returns>Negative on failure.</returns>
    int Close(Handle pcm);
}
