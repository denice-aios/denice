// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>
/// What answers a browser engine's redirected <c>snd_pcm_*</c> calls (<see cref="IAlsaRedirectionHost.Redirect"/>). The
/// owner's replacements translate each call's arguments and ask this target first; a member that returns null (or
/// false) leaves the call to the original function the engine's slot held. Its members run on the engine's own threads and
/// must not throw: a failure is recorded, never unwound into the engine.
/// </summary>
internal interface IAlsaRedirectionTarget
{
    /// <summary>Gets the original function a patched slot held.</summary>
    /// <param name="name">The snd_pcm_* name.</param>
    /// <returns>The original function.</returns>
    nint Original(string name);

    /// <summary>The engine opens a playback handle (<c>snd_pcm_open</c>, stream 0); the target answers it entirely.</summary>
    /// <param name="device">The device name.</param>
    /// <param name="mode">The open mode.</param>
    /// <returns>The handle the engine receives.</returns>
    nint OpenPlayback(string device, int mode);

    /// <summary>The original library opened a capture handle for the engine.</summary>
    /// <param name="device">The device name.</param>
    /// <param name="mode">The open mode.</param>
    /// <param name="result">The original's result.</param>
    /// <param name="pcm">The handle, when the result is zero.</param>
    void CaptureOpened(string device, int mode, int result, nint pcm);

    /// <summary>Gets a value indicating whether a handle is the target's own; every call on another reaches the original.</summary>
    /// <param name="pcm">The handle.</param>
    /// <returns>Whether the handle is the target's.</returns>
    bool Holds(nint pcm);

    /// <summary><c>snd_pcm_set_params</c>.</summary>
    /// <param name="pcm">The handle.</param>
    /// <param name="format">The SND_PCM_FORMAT_*.</param>
    /// <param name="access">The SND_PCM_ACCESS_*.</param>
    /// <param name="channels">The channels.</param>
    /// <param name="rate">The rate.</param>
    /// <param name="resample">Whether resampling is allowed.</param>
    /// <param name="latency">The latency in microseconds.</param>
    /// <returns>The result, or null for the original.</returns>
    int? SetParams(nint pcm, int format, int access, uint channels, uint rate, int resample, uint latency);

    /// <summary>One of the measured control calls: prepare, drop, drain, start, resume, state.</summary>
    /// <param name="pcm">The handle.</param>
    /// <param name="call">The call, without the snd_pcm_ prefix.</param>
    /// <returns>The result, or null for the original (snd_pcm_ plus <paramref name="call"/>).</returns>
    int? Control(nint pcm, string call);

    /// <summary><c>snd_pcm_close</c>.</summary>
    /// <param name="pcm">The handle.</param>
    /// <returns>The result, or null for the original.</returns>
    int? Close(nint pcm);

    /// <summary><c>snd_pcm_avail_update</c>.</summary>
    /// <param name="pcm">The handle.</param>
    /// <returns>The frames free, or null for the original.</returns>
    long? Available(nint pcm);

    /// <summary>The bytes one interleaved frame of a handle takes, before <c>snd_pcm_writei</c>.</summary>
    /// <param name="pcm">The handle.</param>
    /// <returns>The bytes per frame, or null for the original.</returns>
    int? FrameBytes(nint pcm);

    /// <summary><c>snd_pcm_writei</c> on the target's own handle.</summary>
    /// <param name="pcm">The handle.</param>
    /// <param name="interleaved">The offered frames, in place.</param>
    /// <param name="frames">The frames offered.</param>
    /// <returns>The frames taken, or a negative error.</returns>
    long Write(nint pcm, ReadOnlySpan<byte> interleaved, long frames);

    /// <summary><c>snd_pcm_delay</c>.</summary>
    /// <param name="pcm">The handle.</param>
    /// <returns>The delay in frames, or null for the original.</returns>
    long? Delay(nint pcm);

    /// <summary><c>snd_pcm_recover</c>.</summary>
    /// <param name="pcm">The handle.</param>
    /// <param name="error">The error to recover from.</param>
    /// <returns>The result, or null for the original.</returns>
    int? Recover(nint pcm, int error);

    /// <summary><c>snd_pcm_get_params</c>.</summary>
    /// <param name="pcm">The handle.</param>
    /// <param name="bufferFrames">The buffer size.</param>
    /// <param name="periodFrames">The period size.</param>
    /// <returns>Whether the handle is the target's; otherwise the original answers.</returns>
    bool TryGetParams(nint pcm, out ulong bufferFrames, out ulong periodFrames);

    /// <summary>Refuses a call that was not in the engine's measured sequence on the target's own handle.</summary>
    /// <param name="pcm">The handle.</param>
    /// <param name="call">The call.</param>
    /// <returns>The error the engine receives.</returns>
    int Refuse(nint pcm, string call);
}
