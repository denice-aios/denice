// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Recording;

/// <summary>The transform Media Foundation selected for a stream.</summary>
/// <param name="IsVideoEncoder">Whether the transform is in the video encoder category.</param>
/// <param name="HardwareLink">The encoder's hardware device link (<c>MFT_ENUM_HARDWARE_URL_Attribute</c>); empty for a software encoder or a transform that is no video encoder.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct EncoderSelection(bool IsVideoEncoder, string HardwareLink);
