// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.Desktop.Frames;

/// <summary>
/// What the orb's frames cost, kept by the scene as it draws so the cost tests can read it: the CPU time of each stage of a
/// frame, summed since the last <see cref="Reset"/>, and the vertices and sprites the last frame handed to Skia. It reads
/// the clock's timestamp: it measures the work, it never paces it. Used by one thread at a time.
/// </summary>
internal sealed class OrbFrameCost
{
    private readonly long[] _ticks = new long[Enum.GetValues<OrbFrameStage>().Length];
    private long _from;

    /// <summary>Gets the frames measured since the last <see cref="Reset"/>.</summary>
    internal int Frames { get; private set; }

    /// <summary>Gets the vertices the last frame handed to Skia: every line's and ribbon's.</summary>
    internal int Vertices { get; private set; }

    /// <summary>Gets the sprites the last frame handed to Skia.</summary>
    internal int Sprites { get; private set; }

    /// <summary>Gets the strips the last frame drew: the crust's links and the fog's ribbons.</summary>
    internal int Strips { get; private set; }

    /// <summary>Gets the places the last frame's strips were drawn through.</summary>
    internal int Places { get; private set; }

    /// <summary>Starts timing a frame.</summary>
    internal void Start() => _from = ServiceLookup.Get<TimeProvider>().GetTimestamp();

    /// <summary>Ends a stage of the frame: the time since the last stage ended, or the frame started, is its.</summary>
    /// <param name="stage">The stage.</param>
    internal void Lap(OrbFrameStage stage)
    {
        long now = ServiceLookup.Get<TimeProvider>().GetTimestamp();
        _ticks[(int)stage] += now - _from;
        _from = now;
    }

    /// <summary>Ends a frame and keeps what it handed to Skia.</summary>
    /// <param name="vertices">The vertices it handed.</param>
    /// <param name="sprites">The sprites it handed.</param>
    /// <param name="strips">The strips it drew.</param>
    /// <param name="places">The places its strips were drawn through.</param>
    internal void End(int vertices, int sprites, int strips, int places)
    {
        Frames++;
        Vertices = vertices;
        Sprites = sprites;
        Strips = strips;
        Places = places;
    }

    /// <summary>Gets a stage's mean CPU time a frame since the last <see cref="Reset"/>.</summary>
    /// <param name="stage">The stage.</param>
    /// <returns>The milliseconds.</returns>
    internal double Milliseconds(OrbFrameStage stage) => _ticks[(int)stage] * 1000.0 / ServiceLookup.Get<TimeProvider>().TimestampFrequency / Math.Max(1, Frames);

    /// <summary>Forgets what was measured.</summary>
    internal void Reset()
    {
        Array.Clear(_ticks);
        Frames = 0;
    }
}
