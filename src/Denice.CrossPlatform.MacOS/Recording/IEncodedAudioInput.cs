// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Recording;

namespace Denice.CrossPlatform.MacOS.Recording;

/// <summary>The MP4's AAC track input, which the recorder owns and disposes with its writer.</summary>
internal interface IEncodedAudioInput : IAudioTrackInput, IDisposable
{
}
