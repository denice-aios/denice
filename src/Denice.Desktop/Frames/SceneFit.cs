// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// How the scene sits in the window, for the window's pointer input, decided by the core: the scene is the window's own
/// content (every run that is not recorded at a fixed size), or a fixed scene the window shows fitted with bars, where a
/// point in a bar maps to nothing.
/// </summary>
/// <param name="FixedScene">The fixed scene's size in points, or empty when the scene follows the window.</param>
internal readonly record struct SceneFit(SKSizeI FixedScene)
{
    /// <summary>Gets the fit of a scene that is the window's own content.</summary>
    internal static SceneFit FollowsWindow => default;

    /// <summary>Maps a point in a window's own input units, origin at the top left, to the scene in points.</summary>
    /// <param name="x">The horizontal position in the window.</param>
    /// <param name="y">The vertical position from the window's top.</param>
    /// <param name="width">The window width, in the point's units.</param>
    /// <param name="height">The window height, in the point's units.</param>
    /// <param name="windowScene">The window's content in points, the scene when it follows the window.</param>
    /// <param name="point">The scene coordinates, or (-1, -1) when the point maps to nothing.</param>
    /// <returns><see langword="false"/> when there is no area to map between or the point lies in a bar.</returns>
    internal bool TryToScene(double x, double y, double width, double height, SKSizeI windowScene, out SKPointI point) =>
        FixedScene.IsEmpty
            ? OrbScene.TryToScene(x, y, width, height, windowScene, out point)
            : OrbScene.TryToFittedScene(x, y, width, height, FixedScene, out point);
}
