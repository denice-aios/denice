// Copyright (c) Denice.ai. All rights reserved.

using Vortice.MediaFoundation;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Recording;

/// <summary>
/// One Media Foundation source reader over an MP4 (the plain half of <see cref="IMediaReader"/>). Its holder keeps it and
/// releases it through <see cref="IMediaReader.Release"/>.
/// </summary>
internal sealed class MediaReaderState
{
    /// <summary>Initializes a new instance of the <see cref="MediaReaderState"/> class.</summary>
    /// <param name="reader">The owned source reader.</param>
    internal MediaReaderState(IMFSourceReader reader)
    {
        Reader = reader;
    }

    /// <summary>Gets the owned source reader.</summary>
    internal IMFSourceReader Reader { get; }
}
