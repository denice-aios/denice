// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>The stages of an orb frame whose CPU time <see cref="OrbFrameCost"/> keeps.</summary>
internal enum OrbFrameStage
{
    /// <summary>The fog's flow moved on to the frame.</summary>
    Flow,

    /// <summary>The crust's glow where the flow is taken in.</summary>
    Glow,

    /// <summary>The crust's dots and links placed and lit.</summary>
    Crust,

    /// <summary>The fog's ribbons built.</summary>
    Ribbons,

    /// <summary>The lines, ribbons and crust dots handed to Skia.</summary>
    HandOff,

    /// <summary>The active core and the solid core.</summary>
    Core,
}
