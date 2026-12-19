// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>An object's movement abilities: which of its motion's tracks it follows.</summary>
[Flags]
internal enum ShapeMoves
{
    /// <summary>It stays where it is put.</summary>
    None = 0,

    /// <summary>Its place follows its layer's routes between keyframes.</summary>
    Moves = 1,

    /// <summary>It turns: by its layer's stored turns and the turns applied at draw time.</summary>
    Turns = 2,

    /// <summary>Its points move each frame: a string.</summary>
    Bends = 4,
}
