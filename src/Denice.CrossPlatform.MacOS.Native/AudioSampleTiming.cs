// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>Core Media timing for a packet of equally spaced PCM samples.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly struct AudioSampleTiming
{
    /// <summary>Duration of one PCM sample.</summary>
    internal readonly PresentationTime Duration;

    /// <summary>Presentation time of the first sample.</summary>
    internal readonly PresentationTime Presentation;

    /// <summary>Invalid decode timestamp for uncompressed audio.</summary>
    internal readonly PresentationTime Decode;

    /// <summary>Initializes a new instance of the <see cref="AudioSampleTiming"/> struct.</summary>
    /// <param name="samplePosition">The first sample timestamp.</param>
    /// <param name="sampleRate">The samples per second.</param>
    internal AudioSampleTiming(long samplePosition, int sampleRate)
    {
        Duration = new PresentationTime(1, sampleRate);
        Presentation = new PresentationTime(samplePosition, sampleRate);
        Decode = default;
    }
}
