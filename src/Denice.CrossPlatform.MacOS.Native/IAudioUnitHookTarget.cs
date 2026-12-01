// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// What the replaced AudioToolbox entries of another image (<see cref="IAudioToolbox.RedirectionHooks"/>) report, each
/// call already translated from its native arguments. The replacements call the real functions for everything the target
/// does not take over. Every member is called on the thread that made the AudioToolbox call and must not throw.
/// </summary>
internal interface IAudioUnitHookTarget
{
    /// <summary>Gets a value indicating whether <paramref name="unit"/> is one the target took over.</summary>
    /// <param name="unit">The audio unit.</param>
    /// <returns>Whether its property calls are reported.</returns>
    bool Tracks(nint unit);

    /// <summary>Reports a unit the real <c>AudioComponentInstanceNew</c> created.</summary>
    /// <param name="unit">The new unit.</param>
    /// <param name="subType">Its component's subtype.</param>
    void OnCreated(nint unit, uint subType);

    /// <summary>Reports kAudioUnitProperty_SetRenderCallback on a tracked unit.</summary>
    /// <param name="unit">The unit.</param>
    /// <param name="callback">The render callback; its procedure is zero when the client removes it.</param>
    /// <returns>Whether the target took the callback over, so the real unit never receives it.</returns>
    bool OnRenderCallback(nint unit, AudioRenderCallback callback);

    /// <summary>Reports kAudioUnitProperty_AudioChannelLayout (input scope) on a tracked unit; forwarded afterwards.</summary>
    /// <param name="unit">The unit.</param>
    /// <param name="labels">The channel labels, empty unless the layout uses channel descriptions.</param>
    void OnChannelLabels(nint unit, uint[] labels);

    /// <summary>Reports kAudioUnitProperty_StreamFormat (input scope) on a tracked unit; forwarded afterwards.</summary>
    /// <param name="unit">The unit.</param>
    /// <param name="format">The stream format.</param>
    void OnStreamFormat(nint unit, AudioStreamFormat format);

    /// <summary>Reports kAudioOutputUnitProperty_CurrentDevice on a tracked unit; forwarded afterwards.</summary>
    /// <param name="unit">The unit.</param>
    /// <param name="device">The device.</param>
    void OnDevice(nint unit, uint device);

    /// <summary>Handles <c>AudioOutputUnitStart</c>.</summary>
    /// <param name="unit">The unit.</param>
    /// <param name="status">The OSStatus to return when handled.</param>
    /// <returns>Whether the target handled it; otherwise the real unit starts.</returns>
    bool TryStart(nint unit, out int status);

    /// <summary>Handles <c>AudioOutputUnitStop</c>.</summary>
    /// <param name="unit">The unit.</param>
    /// <param name="status">The OSStatus to return when handled.</param>
    /// <returns>Whether the target handled it; otherwise the real unit stops.</returns>
    bool TryStop(nint unit, out int status);

    /// <summary>Reports <c>AudioComponentInstanceDispose</c>, before the real unit is disposed.</summary>
    /// <param name="unit">The unit.</param>
    void OnDisposing(nint unit);
}
