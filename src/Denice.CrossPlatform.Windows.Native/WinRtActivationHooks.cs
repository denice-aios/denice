// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>The proof's replacement function addresses for libcef.dll's WinRT and audio-interface activation imports.</summary>
/// <param name="ActivateInstance">The <c>RoActivateInstance</c> replacement.</param>
/// <param name="GetActivationFactory">The <c>RoGetActivationFactory</c> replacement.</param>
/// <param name="ActivateAudioInterface">The <c>ActivateAudioInterfaceAsync</c> replacement, or zero when it is not hooked.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct WinRtActivationHooks(nint ActivateInstance, nint GetActivationFactory, nint ActivateAudioInterface);
