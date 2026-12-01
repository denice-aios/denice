// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// What the audio redirection proof's activation diagnostics see (<see cref="IComRuntime.HookWinRtActivation"/>): each
/// WinRT activation and each <c>ActivateAudioInterfaceAsync</c> libcef.dll makes, before the real function runs
/// unchanged. It must not let an exception escape, because Chromium calls it across the native ABI.
/// </summary>
internal interface IComActivationProbe
{
    /// <summary>A WinRT activation.</summary>
    /// <param name="call">The function, <c>RoActivateInstance</c> or <c>RoGetActivationFactory</c>.</param>
    /// <param name="className">The runtime class.</param>
    void OnWinRtActivation(string call, string className);

    /// <summary>An <c>ActivateAudioInterfaceAsync</c> call.</summary>
    /// <param name="device">The device interface path.</param>
    /// <param name="iid">The interface asked for.</param>
    void OnAudioInterfaceActivation(string device, in Guid iid);
}
