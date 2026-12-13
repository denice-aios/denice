// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>One CEF paint callback's macOS frame: its borrowed IOSurface, made for that callback only.</summary>
/// <param name="Value">The borrowed IOSurface.</param>
internal sealed record MacBrowserFrame(IOSurfaceReference Value) : Handle<IOSurfaceReference>(Value);
