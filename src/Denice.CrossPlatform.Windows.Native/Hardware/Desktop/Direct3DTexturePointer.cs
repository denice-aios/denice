// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// A Direct3D 11 texture's <c>ID3D11Texture2D*</c> as callers hold it, borrowed for as long as the texture reference is
/// held: <see cref="IGpuTexture.NativePointer"/> makes it and ANGLE imports it (<see cref="IAngle.CreateTextureImage"/>,
/// <see cref="IAngle.CreateTextureSurface"/>).
/// </summary>
/// <param name="Value">The <c>ID3D11Texture2D*</c>.</param>
internal sealed record Direct3DTexturePointer(nint Value) : Handle<nint>(Value);
