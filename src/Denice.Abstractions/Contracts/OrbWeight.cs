// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>The weight a text is written in (<see cref="OrbText"/>): every built-in font has both, OpenDyslexic as its Regular and Bold files.</summary>
public enum OrbWeight
{
    /// <summary>Regular: the fonts' 400.</summary>
    Regular,

    /// <summary>Bold: the fonts' 700.</summary>
    Bold,
}
