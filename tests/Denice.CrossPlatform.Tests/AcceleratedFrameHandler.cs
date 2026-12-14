// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Desktop.Browser;
using Xilium.CefGlue;

namespace Denice.CrossPlatform.Tests;

/// <summary>Handles one accelerated frame a <see cref="RecordingFrameSink"/> received, with the arguments the browser passed.</summary>
/// <param name="buffer">The borrowed native GPU surface, valid only during the call.</param>
/// <param name="format">The CEF color format value.</param>
/// <param name="width">The coded width in pixels.</param>
/// <param name="height">The coded height in pixels.</param>
/// <param name="visibleX">The visible rectangle's horizontal origin.</param>
/// <param name="visibleY">The visible rectangle's vertical origin.</param>
/// <param name="visibleWidth">The visible rectangle's width.</param>
/// <param name="visibleHeight">The visible rectangle's height.</param>
/// <param name="popup">Whether the frame belongs to the popup layer.</param>
internal delegate void AcceleratedFrameHandler(Handle frame, CefColorType format, int width, int height, int visibleX, int visibleY, int visibleWidth, int visibleHeight, bool popup);
