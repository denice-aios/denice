// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Hardware.Desktop;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.Windows.Recording;

/// <summary>Opens the Windows hardware encoder (<see cref="WindowsVideoEncoder"/>); registered in Windows's
/// <c>PlatformServices.Register</c>.</summary>
/// <param name="path">The new MP4 destination.</param>
/// <param name="device">The compositor's multithread-protected hardware device, borrowed; it outlives the encoder.</param>
/// <param name="width">The even encoded width.</param>
/// <param name="height">The even encoded height.</param>
/// <param name="presentation">Returns the presented composition texture a frame captures.</param>
/// <returns>The started encoder, owned by the caller.</returns>
internal delegate IVideoEncoder VideoEncoderMaker(string path, GpuDeviceState device, uint width, uint height, Func<GpuTextureState> presentation);
