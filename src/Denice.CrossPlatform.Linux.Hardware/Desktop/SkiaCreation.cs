// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native.Hardware.Desktop;

/// <summary>What <see cref="IEglGraphics.CreateSkia"/> could create on the current GLES context.</summary>
public enum SkiaCreation
{
    /// <summary>The Skia GL interface and GPU context exist.</summary>
    Ready,

    /// <summary>The GL interface could not be created or did not validate.</summary>
    IncompleteInterface,

    /// <summary>The GL interface validated, but Skia could not create its GPU context.</summary>
    NoContext,
}
