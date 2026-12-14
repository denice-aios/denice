// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// What answers a browser engine's redirected <c>snd_pcm_*</c> playback calls (<see cref="IPulseRedirectionHost.Install"/>),
/// with no pointers. The owner opens every playback pcm itself and gives it one handle, made when the engine opens it and
/// kept until it closes; every call on it reaches this target with that same handle, so the target may key by it. The
/// owner keeps the originals, the fake pcm memory and each pcm's frame size. Capture pcms the owner saw opened go to the
/// real libasound and reach the target only as trace notifications; pcms it never saw opened go there silently. Members
/// run on the engine's threads and must not throw: a failure is recorded, never unwound into the engine. Negative results
/// are ALSA error codes (-errno).
/// </summary>
public interface IAlsaRedirectionTarget
{
    /// <summary>The engine opened a playback pcm (<c>snd_pcm_open</c>, stream 0); the owner answers it entirely.</summary>
    /// <param name="pcm">The pcm.</param>
    /// <param name="device">The device name.</param>
    /// <param name="mode">The open mode.</param>
    void PlaybackOpened(Handle pcm, string device, int mode);

    /// <summary>The real library opened a capture pcm for the engine.</summary>
    /// <param name="device">The device name.</param>
    /// <param name="mode">The open mode.</param>
    /// <param name="result">The real library's result.</param>
    /// <param name="pcm">The pcm, when the result is zero; later calls on it arrive as <see cref="PassedThrough"/>.</param>
    void CaptureOpened(string device, int mode, int result, Handle? pcm);

    /// <summary>A measured call on a capture pcm went to the real library.</summary>
    /// <param name="pcm">The pcm.</param>
    /// <param name="callName">The call, without the snd_pcm_ prefix.</param>
    void PassedThrough(Handle pcm, string callName);

    /// <summary><c>snd_pcm_set_params</c>. On zero, the owner sizes this pcm's writes from the format and channels.</summary>
    /// <param name="pcm">The pcm.</param>
    /// <param name="requested">The parameters.</param>
    /// <returns>Zero, or a negative error.</returns>
    int SetParams(Handle pcm, AlsaPcmParams requested);

    /// <summary>One of the measured control calls: prepare, drop, drain, start, resume or state.</summary>
    /// <param name="pcm">The pcm.</param>
    /// <param name="callName">The call, without the snd_pcm_ prefix.</param>
    /// <returns>The result; for state, the SND_PCM_STATE_*.</returns>
    int Control(Handle pcm, string callName);

    /// <summary><c>snd_pcm_avail_update</c>.</summary>
    /// <param name="pcm">The pcm.</param>
    /// <returns>The frames free, or a negative error.</returns>
    long Available(Handle pcm);

    /// <summary><c>snd_pcm_writei</c>. Before <see cref="SetParams"/> has succeeded the samples are empty.</summary>
    /// <param name="pcm">The pcm.</param>
    /// <param name="interleaved">The offered frames in the engine's buffer, valid only for this call.</param>
    /// <param name="frames">The frames offered.</param>
    /// <returns>The frames taken, or a negative error.</returns>
    long Write(Handle pcm, ReadOnlySpan<byte> interleaved, long frames);

    /// <summary><c>snd_pcm_delay</c>.</summary>
    /// <param name="pcm">The pcm.</param>
    /// <returns>The delay in frames.</returns>
    long Delay(Handle pcm);

    /// <summary><c>snd_pcm_recover</c>.</summary>
    /// <param name="pcm">The pcm.</param>
    /// <param name="failure">The error to recover from.</param>
    /// <returns>Zero, or a negative error.</returns>
    int Recover(Handle pcm, int failure);

    /// <summary><c>snd_pcm_get_params</c>.</summary>
    /// <param name="pcm">The pcm.</param>
    /// <returns>The buffer and period sizes.</returns>
    AlsaBufferSizes BufferSizes(Handle pcm);

    /// <summary>A call outside the engine's measured sequence on a DENICE pcm (the hw/sw parameter path, readi).</summary>
    /// <param name="pcm">The pcm.</param>
    /// <param name="callName">The full snd_pcm_* name.</param>
    /// <returns>The negative error the engine receives.</returns>
    int Refuse(Handle pcm, string callName);

    /// <summary><c>snd_pcm_close</c>. The owner frees the fake pcm after this returns; the handle is not used again.</summary>
    /// <param name="pcm">The pcm.</param>
    /// <returns>Zero, or a negative error.</returns>
    int Close(Handle pcm);

    /// <summary>The owner could not do its own part of a redirected call; the message says what. Must not throw.</summary>
    /// <param name="failure">The failure.</param>
    /// <returns><see langword="true"/> when it was recorded; <see langword="false"/> for a fatal runtime failure, which is let through.</returns>
    bool Failed(Exception failure);
}
