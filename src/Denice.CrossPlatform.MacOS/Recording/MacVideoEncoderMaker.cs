// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.MacOS.Hardware.Recording;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.MacOS.Recording;

/// <summary>
/// Creates and starts an H.264/AAC MP4 encoder (<see cref="MacVideoEncoder"/>); registered, so the encoder is made only in
/// Register.
/// </summary>
/// <param name="path">The destination file.</param>
/// <param name="width">The fixed recording width.</param>
/// <param name="height">The fixed recording height.</param>
/// <param name="capture">Copies the presented frame into an encoder pixel buffer.</param>
/// <returns>The started encoder.</returns>
internal delegate IVideoEncoder MacVideoEncoderMaker(string path, int width, int height, Action<PixelBufferState> capture);
