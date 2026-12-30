// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// What the replaced AudioToolbox entries of another image (<see cref="IAudioToolbox.RedirectOutputUnits"/>) report, each
/// call already read into managed values. An audio unit arrives as an opaque <see cref="Handle"/> that is equal for the
/// same unit on every call, so it can key a dictionary, and that is written as the unit's address for a trace. A render
/// callback arrives as an opaque <see cref="Handle"/> that only <see cref="IAudioToolbox.Render"/> reads. The replacements
/// call the real functions for everything the target does not take over. Every member is called on the thread that made
/// the AudioToolbox call and must not throw.
/// </summary>
public interface IAudioUnitHookTarget
{
    /// <summary>Gets a value indicating whether <paramref name="unit"/> is one the target took over.</summary>
    /// <param name="unit">The audio unit.</param>
    /// <returns>Whether its property calls are reported.</returns>
    bool Tracks(Handle unit);

    /// <summary>Reports a unit the real <c>AudioComponentInstanceNew</c> created.</summary>
    /// <param name="unit">The new unit.</param>
    /// <param name="subType">Its component's subtype.</param>
    void OnCreated(Handle unit, uint subType);

    /// <summary>Reports kAudioUnitProperty_SetRenderCallback on a tracked unit.</summary>
    /// <param name="unit">The unit.</param>
    /// <param name="callback">The client's render callback, or <see langword="null"/> when the client removes it.</param>
    /// <returns>Whether the target took the callback over, so the real unit never receives it.</returns>
    bool OnRenderCallback(Handle unit, Handle? callback);

    /// <summary>Reports kAudioUnitProperty_AudioChannelLayout (input scope) on a tracked unit; forwarded afterwards.</summary>
    /// <param name="unit">The unit.</param>
    /// <param name="labels">The channel labels, empty unless the layout uses channel descriptions.</param>
    void OnChannelLabels(Handle unit, uint[] labels);

    /// <summary>Reports kAudioUnitProperty_StreamFormat (input scope) on a tracked unit; forwarded afterwards.</summary>
    /// <param name="unit">The unit.</param>
    /// <param name="format">The stream format.</param>
    void OnStreamFormat(Handle unit, OutputUnitFormat format);

    /// <summary>Reports kAudioOutputUnitProperty_CurrentDevice on a tracked unit; forwarded afterwards.</summary>
    /// <param name="unit">The unit.</param>
    /// <param name="device">The device.</param>
    void OnDevice(Handle unit, uint device);

    /// <summary>Handles <c>AudioOutputUnitStart</c>.</summary>
    /// <param name="unit">The unit.</param>
    /// <param name="status">The OSStatus to return when handled.</param>
    /// <returns>Whether the target handled it; otherwise the real unit starts.</returns>
    bool TryStart(Handle unit, out int status);

    /// <summary>Handles <c>AudioOutputUnitStop</c>.</summary>
    /// <param name="unit">The unit.</param>
    /// <param name="status">The OSStatus to return when handled.</param>
    /// <returns>Whether the target handled it; otherwise the real unit stops.</returns>
    bool TryStop(Handle unit, out int status);

    /// <summary>Reports <c>AudioComponentInstanceDispose</c>, before the real unit is disposed.</summary>
    /// <param name="unit">The unit.</param>
    void OnDisposing(Handle unit);

    /// <summary>
    /// Reports the image reading a device's nominal sample rate (kAudioDevicePropertyNominalSampleRate, global scope, main
    /// element) through <c>AudioObjectGetPropertyData</c>, after the real read succeeded, and gives the rate the image is
    /// told. Only the image's read changes: the device and its setting stay as they are.
    /// </summary>
    /// <param name="device">The audio device.</param>
    /// <param name="rate">The device's nominal sample rate, as the real read returned it.</param>
    /// <param name="outputOnly">Whether both stream queries succeeded, with output streams and no input streams.</param>
    /// <returns>The rate the image reads.</returns>
    double OnNominalSampleRate(uint device, double rate, bool outputOnly);
}
