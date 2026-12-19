// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>A pointer button a <see cref="WindowEvent"/> reports.</summary>
public enum PointerButton
{
    /// <summary>No button: a move, a leave, a wheel or a failure.</summary>
    None,

    /// <summary>The left button.</summary>
    Left,

    /// <summary>The middle button.</summary>
    Middle,

    /// <summary>The right button.</summary>
    Right,
}
