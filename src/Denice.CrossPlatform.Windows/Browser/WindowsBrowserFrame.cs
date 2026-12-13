// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>One CEF paint callback's Windows frame: its borrowed D3D11 shared texture, made for that callback only.</summary>
/// <param name="Value">The borrowed shared texture.</param>
internal sealed record WindowsBrowserFrame(D3D11SharedTexture Value) : Handle<D3D11SharedTexture>(Value);
