// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// The Denice orb on the window's GPU, drawn into the orb slot in the scene every desktop presents: the window's content in
/// points, which the page covers one CSS pixel to one point. It is the approved orb (denice-orb.js), ported from JARVIS's
/// orb with its numbers: the sphere (2,000 particles), its filaments (the lines joining near particles, the sphere's
/// material), its crust (2,600 points on a thin shell, every second one joined to each of its two nearest neighbours,
/// brighter at the rim) and its core, whose activity is its mode: the living core, or the Adaptive AI Enterprise mark
/// (<see cref="OrbMark"/>). It plays the orb's stored motion (<see cref="OrbMotion"/>) and simulates nothing: each frame's
/// <see cref="OrbPose"/> names a stored clip and the time into it, the rig's curves give the control points'
/// displacements, and the particles follow their ties (<see cref="OrbSkin"/>) with a cheap seeded wave of their own (their
/// life). The filaments are the stored pairs near enough to ever join, each drawn while nearer than 8, with no search; the
/// jitter's knocks, flicker, shakes and tumble are the clip's stored draws. Lines are drawn in batches
/// (<see cref="OrbLines"/>) and points as sprites. It also holds the one mapping from a window's own input units to the
/// scene. Its square sprite lives on the window's GPU context: the window creates the sprite's surface
/// (<see cref="IDesktopWindow.CreateSurface"/>), so this core type holds no GPU-context types. Drawn by one thread at a time.
/// </summary>
internal sealed class OrbScene : IDisposable
{
    /// <summary>The window's initial content width in points.</summary>
    internal const int Width = 1024;

    /// <summary>The window's initial content height in points.</summary>
    internal const int Height = 768;

    /// <summary>The fitted sphere's largest radius.</summary>
    internal const double SphereMax = 30;

    /// <summary>Idle's radius, which the drift pulls the particles inside.</summary>
    internal const double IdleRadius = 28;

    /// <summary>The margin kept between the sphere and the view's edge.</summary>
    internal const double Margin = 0.5;

    /// <summary>
    /// The window behind everything, on every OS and in every recording: the design's ground, <c>--dn-ground</c> (#050812)
    /// in components.css, which the page's own shell also draws.
    /// </summary>
    internal static readonly SKColor Ground = new(0x05, 0x08, 0x12);

    private const int SpriteSize = 8;
    private const int NexusCount = 2400;
    private const int MaxFilaments = 8000;
    private const double FilamentReach = 8;
    private const double NearestZ = 10;
    private const double Fill = 0.95;
    private const double FieldOfView = 45 * Math.PI / 180;
    private const double LifeAmplitude = 1;
    private const double LifeX = 0.30;
    private const double LifeY = 0.36;
    private const double LifeZ = 0.33;
    private const double RigSlack = 2;
    private const int ShakeStride = 1597;

    private static readonly double CandidateReach = FilamentReach + (2 * Math.Sqrt(3) * LifeAmplitude) + RigSlack;
    private static readonly SKColor Blue = new(76, 168, 232);
    private static readonly SKColor CoreLight = new(216, 243, 255);

    private readonly OrbMark _mark;
    private readonly SKImage _sprite;
    private readonly OrbParticles _particles;
    private readonly OrbRig _rig;
    private readonly OrbOpening _opening;
    private readonly OrbSkin _skin;
    private readonly int[] _filaments;
    private readonly OrbLines _lines;
    private readonly double[] _displacement;
    private readonly double[] _rigged;
    private readonly double[] _position;
    private readonly double[] _lifeStart;
    private readonly double[] _coreSpeed;
    private readonly SKPoint[] _projected = new SKPoint[OrbParticles.SphereCount];
    private readonly double[] _depth = new double[OrbParticles.SphereCount];
    private readonly SKPoint[] _crustProjected = new SKPoint[OrbParticles.CrustCount];
    private readonly SKRect[] _coreRects = new SKRect[OrbParticles.CoreCount];
    private readonly SKRotationScaleMatrix[] _particleTransforms = new SKRotationScaleMatrix[OrbParticles.SphereCount];
    private readonly SKColor[] _particleColors = new SKColor[OrbParticles.SphereCount];
    private readonly SKRotationScaleMatrix[] _crustTransforms = new SKRotationScaleMatrix[OrbParticles.CrustCount];
    private readonly SKColor[] _crustColors = new SKColor[OrbParticles.CrustCount];
    private readonly SKRotationScaleMatrix[] _coreTransforms = new SKRotationScaleMatrix[OrbParticles.CoreCount];
    private readonly SKColor[] _coreAdded = new SKColor[OrbParticles.CoreCount];
    private readonly SKColor[] _coreOver = new SKColor[OrbParticles.CoreCount];
    private readonly SKRect[] _particleRects = new SKRect[OrbParticles.SphereCount];
    private readonly SKRect[] _crustRects = new SKRect[OrbParticles.CrustCount];
    private readonly double[] _spin = new double[3];
    private readonly double[] _spinStart = new double[3];
    private double _motionSeconds;
    private double _lastSeconds = double.NaN;
    private int _tumbleEdge = -1;

    private OrbScene(SKImage sprite, OrbMark mark, OrbMotion motion)
    {
        _sprite = sprite;
        _mark = mark;
        _particles = OrbParticles.Create();
        _rig = motion.Rig;
        _opening = motion.Opening;
        _skin = OrbSkin.Bind(_particles.Rest, _rig.ControlRest);
        _filaments = FilamentCandidates(_particles.Rest);
        _lines = OrbLines.Create(MaxFilaments + (_particles.CrustLinks.Length / 2));
        _displacement = new double[_rig.ControlRest.Length];
        _rigged = new double[_particles.Rest.Length];
        _position = _particles.Rest.ToArray();
        _lifeStart = LifeStart(_particles.Phase);
        _coreSpeed = Enumerable.Range(0, OrbParticles.CoreCount).Select(index => 0.6 + (0.18 * Math.Sin(index))).ToArray();
        var whole = SKRect.Create(SpriteSize, SpriteSize);
        Array.Fill(_particleRects, whole);
        Array.Fill(_crustRects, whole);
        Array.Fill(_coreRects, whole);
    }

    /// <summary>Gets the sine of the half angle the fitted sphere fills.</summary>
    internal static double FitSine { get; } = Math.Sin(Math.Atan(Fill * Math.Tan(FieldOfView / 2)));

    /// <summary>Gets the camera's distance from the orb's centre.</summary>
    internal static double CameraZ { get; } = NearestZ + ((SphereMax + Margin) / FitSine);

    /// <summary>Gets the crust's points: x, y and z for each, in the orb's units.</summary>
    internal ReadOnlySpan<double> CrustPoints => _particles.Crust;

    /// <summary>Gets the crust's links: pairs of crust point indexes, each line drawn from the first to the second.</summary>
    internal ReadOnlySpan<int> CrustLinks => _particles.CrustLinks;

    /// <summary>Gets the stored filament pairs: sphere particle indexes, each pair near enough to ever join.</summary>
    internal ReadOnlySpan<int> FilamentPairs => _filaments;

    /// <inheritdoc />
    public void Dispose() => _sprite.Dispose();

    /// <summary>
    /// Creates the orb over the stored motion embedded in the app, drawing its square sprite once on a surface of the
    /// window's GPU context. Every way the orb draws is then drawn once on that surface, lit, so its native calls are bound
    /// and its GPU programs built before its first frame: its first lit frame draws on time even while the browser loads
    /// (measured on an Intel Mac: without it, the first lit frame waited 1.2 s for the browser's start).
    /// </summary>
    /// <param name="createSurface">Creates a premultiplied surface of the given pixel width and height on the window's GPU context.</param>
    /// <returns>The orb owning its sprite, disposed before the window.</returns>
    internal static OrbScene Create(Func<int, int, SKSurface> createSurface)
    {
        ArgumentNullException.ThrowIfNull(createSurface);
        using SKSurface? sprite = createSurface(SpriteSize, SpriteSize);
        if (sprite is null || sprite.Handle == 0)
        {
            throw new InvalidOperationException("Cannot allocate the orb's sprite on the GPU.");
        }

        sprite.Canvas.Clear(SKColors.White);
        OrbScene? scene = new(sprite.Snapshot(), OrbMark.Aaie, OrbMotion.Stored);
        try
        {
            scene.Draw(sprite.Canvas, 0, SKRect.Create(SpriteSize, SpriteSize), OrbPose.AtRest(OrbLook.Tight with { Morph = 0.5, Jitter = 0.5 }));
            sprite.Flush();
            scene._lastSeconds = double.NaN;
            OrbScene created = scene;
            scene = null;
            return created;
        }
        finally
        {
            scene?.Dispose();
        }
    }

    /// <summary>The slow breath toward and away from the camera at a time of the orb's motion (JARVIS's idle).</summary>
    /// <param name="seconds">The orb's motion time.</param>
    /// <returns>The orb's offset toward the camera.</returns>
    internal static double Breath(double seconds) => Math.Sin(seconds * 0.12) * 2;

    /// <summary>Gets the centered rectangle that fits an image into a target without changing its aspect ratio.</summary>
    /// <param name="imageWidth">The image width.</param>
    /// <param name="imageHeight">The image height.</param>
    /// <param name="width">The target width.</param>
    /// <param name="height">The target height.</param>
    /// <returns>The letterboxed or pillarboxed destination rectangle.</returns>
    internal static SKRect AspectFit(float imageWidth, float imageHeight, float width, float height)
    {
        float scale = Math.Min(width / imageWidth, height / imageHeight);
        return SKRect.Create((width - (imageWidth * scale)) / 2, (height - (imageHeight * scale)) / 2, imageWidth * scale, imageHeight * scale);
    }

    /// <summary>
    /// Clears a target to the scene's ground and draws an image fitted into it (<see cref="AspectFit"/>): 1:1 when the
    /// sizes match, otherwise scaled with bars of the ground.
    /// </summary>
    /// <param name="canvas">The target's canvas.</param>
    /// <param name="image">The image, such as the composed frame.</param>
    /// <param name="width">The target's pixel width.</param>
    /// <param name="height">The target's pixel height.</param>
    /// <param name="sampling">How the image is sampled when it is scaled.</param>
    internal static void DrawFitted(SKCanvas canvas, SKImage image, int width, int height, SKSamplingOptions sampling)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(image);
        canvas.Clear(Ground);
        canvas.DrawImage(image, AspectFit(image.Width, image.Height, width, height), sampling);
    }

    /// <summary>
    /// Maps a point in a window's own input units, origin at the top left, to the scene: the window's content in points,
    /// which is the page's viewport.
    /// </summary>
    /// <param name="x">The horizontal position in the window.</param>
    /// <param name="y">The vertical position from the window's top.</param>
    /// <param name="width">The window width, in the point's units.</param>
    /// <param name="height">The window height, in the point's units.</param>
    /// <param name="scene">The scene's size in points.</param>
    /// <param name="point">The scene coordinates, or (-1, -1) when the window or the scene has no area.</param>
    /// <returns><see langword="false"/> when there is no area to map between.</returns>
    internal static bool TryToScene(double x, double y, double width, double height, SKSizeI scene, out SKPointI point)
    {
        if (!(width > 0 && height > 0) || scene.Width <= 0 || scene.Height <= 0)
        {
            point = new SKPointI(-1, -1);
            return false;
        }

        point = new SKPointI((int)(x * scene.Width / width), (int)(y * scene.Height / height));
        return true;
    }

    /// <summary>
    /// Maps a point in a window's own input units, origin at the top left, to a scene the window shows fitted
    /// (<see cref="AspectFit"/>) with bars: a point inside the window but in a bar maps to nothing; any other point maps
    /// through the fitted rectangle as <see cref="TryToScene"/> maps through the whole window.
    /// </summary>
    /// <param name="x">The horizontal position in the window.</param>
    /// <param name="y">The vertical position from the window's top.</param>
    /// <param name="width">The window width, in the point's units.</param>
    /// <param name="height">The window height, in the point's units.</param>
    /// <param name="scene">The scene's size in points.</param>
    /// <param name="point">The scene coordinates, or (-1, -1) when the point maps to nothing.</param>
    /// <returns><see langword="false"/> when there is no area to map between or the point lies in a bar.</returns>
    internal static bool TryToFittedScene(double x, double y, double width, double height, SKSizeI scene, out SKPointI point)
    {
        if (!(width > 0 && height > 0) || scene.Width <= 0 || scene.Height <= 0)
        {
            point = new SKPointI(-1, -1);
            return false;
        }

        SKRect fitted = AspectFit(scene.Width, scene.Height, (float)width, (float)height);
        bool inWindow = x >= 0 && y >= 0 && x < width && y < height;
        if (inWindow && !(x >= fitted.Left && y >= fitted.Top && x < fitted.Right && y < fitted.Bottom))
        {
            point = new SKPointI(-1, -1);
            return false;
        }

        return TryToScene(x - fitted.Left, y - fitted.Top, fitted.Width, fitted.Height, scene, out point);
    }

    /// <summary>
    /// Draws the orb as the pose says inside its square slot. Unless the look is still, the orb's motion moves on by the
    /// frame's time since the last frame.
    /// </summary>
    /// <param name="canvas">The destination GPU canvas, in scene coordinates.</param>
    /// <param name="seconds">The frame's time in seconds, which animates the core and the particles' life.</param>
    /// <param name="slot">The orb's square slot in the scene.</param>
    /// <param name="pose">What the orb plays in this frame.</param>
    internal void Draw(SKCanvas canvas, double seconds, SKRect slot, in OrbPose pose)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        double width = Math.Min(slot.Width, slot.Height);
        if (!(width > 0))
        {
            return;
        }

        OrbLook look = pose.Look;
        bool tumbling = Play(seconds, pose);
        OrbOpening.JitterDraws draws = tumbling ? _opening.Draws(pose.Route, pose.ClipSeconds) : OrbOpening.JitterDraws.None;
        var frame = new Frame(this, slot, width, look, draws, tumbling ? OrbOpening.Frame(pose.ClipSeconds) * ShakeStride : 0);
        if (frame.Light <= 0.001)
        {
            return;
        }

        // Lines and sprites add their light, as JARVIS's additive WebGL does; the sprites take their colours from the atlas.
        using var lines = new SKPaint { BlendMode = SKBlendMode.Plus, Color = SKColors.White };
        using var sprites = new SKPaint { BlendMode = SKBlendMode.Plus, Color = SKColors.White };
        OrbJerk? jerk = OrbJerk.Of(pose.Degraded);
        double amber = pose.Degraded.Amber;
        ProjectParticles(frame, jerk);
        GatherFilaments(frame, look, amber);
        ProjectCrust(frame, look, jerk, amber);
        _lines.Draw(canvas, lines);
        DrawSphere(canvas, sprites, frame, look, amber);
        DrawSprites(canvas, sprites, _crustRects, _crustTransforms, _crustColors);
        if (look.Core > 0.01 || look.Morph > 0.001)
        {
            DrawCoreMode(canvas, sprites, frame, seconds, look);
        }

        DrawCore(canvas, frame, look);
    }

    private static SKColor Lit(SKColor color, double alpha) => color.WithAlpha(OrbAmber.Alpha(alpha));

    /// <summary>Sets a sprite square of side <paramref name="size"/> centred at the point.</summary>
    private static SKRotationScaleMatrix Square(double x, double y, double size)
    {
        float scale = (float)(size / SpriteSize);
        return new SKRotationScaleMatrix(scale, 0, (float)(x - (size / 2)), (float)(y - (size / 2)));
    }

    /// <summary>
    /// A projected point moved by a Degraded jerk path's shove, which is in the orb's units as seen: points in the scene are
    /// the orb's units times the focal length over the camera's distance.
    /// </summary>
    private static SKPoint Jerked(SKPoint point, in Frame frame, OrbJerk? jerk)
    {
        if (jerk is not { } shoving)
        {
            return point;
        }

        double unit = frame.Focal / CameraZ;
        SKPoint shove = shoving.Shove((point.X - frame.Centre.X) / unit, (frame.Centre.Y - point.Y) / unit);
        return new SKPoint((float)(point.X + (shove.X * unit)), (float)(point.Y - (shove.Y * unit)));
    }

    /// <summary>The dark screen behind the core shift: a disc that dims the sphere where the mark forms.</summary>
    private static void DrawScreen(SKCanvas canvas, in Frame frame, double markSize, double morph)
    {
        Projection centre = frame.Project(0, 0, 0, false);
        float radius = (float)(markSize * frame.Focal / centre.Depth * 1.05);
        var ground = new SKColor(5, 5, 8);
        using var shader = SKShader.CreateTwoPointConicalGradient(
            centre.Point,
            radius * 0.2f,
            centre.Point,
            radius,
            [Lit(ground, 0.88 * morph), Lit(ground, 0.7 * morph), ground.WithAlpha(0)],
            [0, 0.8f, 1],
            SKShaderTileMode.Clamp);
        using var screen = new SKPaint { IsAntialias = true, Shader = shader, BlendMode = SKBlendMode.SrcOver };
        canvas.DrawCircle(centre.Point, radius, screen);
    }

    /// <summary>JARVIS's core: the halo added, then the solid core over it; dimmed while the mark shows.</summary>
    private static void DrawCore(SKCanvas canvas, in Frame frame, in OrbLook look)
    {
        Projection centre = frame.Project(0, 0, 0, false);
        float radius = (float)(1.2 * frame.Scale * frame.Focal / centre.Depth);
        double light = (1 - (look.Morph * 0.85)) * frame.Light;
        using var core = new SKPaint { IsAntialias = true, BlendMode = SKBlendMode.Plus, Color = Lit(CoreLight, 0.25 * light) };
        canvas.DrawCircle(centre.Point, radius * 2.2f, core);
        core.BlendMode = SKBlendMode.SrcOver;
        core.Color = Lit(CoreLight, light);
        canvas.DrawCircle(centre.Point, radius, core);
    }

    /// <summary>
    /// The filaments' stored pairs: every third particle with each later third particle whose rest is near enough that its
    /// rig and life could bring it nearer than 8, in the approved orb's order.
    /// </summary>
    private static int[] FilamentCandidates(ReadOnlySpan<double> rest)
    {
        double reach = CandidateReach * CandidateReach;
        var pairs = new List<int>();
        for (int index = 0; index < OrbParticles.SphereCount; index += 3)
        {
            for (int other = index + 3; other < OrbParticles.SphereCount; other += 3)
            {
                double dx = rest[other * 3] - rest[index * 3];
                double dy = rest[(other * 3) + 1] - rest[(index * 3) + 1];
                double dz = rest[(other * 3) + 2] - rest[(index * 3) + 2];
                if ((dx * dx) + (dy * dy) + (dz * dz) < reach)
                {
                    pairs.Add(index);
                    pairs.Add(other);
                }
            }
        }

        return [.. pairs];
    }

    /// <summary>Each particle's life at the orb's start, so its life starts from its rest.</summary>
    private static double[] LifeStart(ReadOnlySpan<double> phase)
    {
        var start = new double[phase.Length * 3];
        for (int index = 0; index < phase.Length; index++)
        {
            start[index * 3] = Math.Sin(phase[index]);
            start[(index * 3) + 1] = Math.Cos(phase[index] * 1.3);
            start[(index * 3) + 2] = Math.Sin(phase[index] * 0.7);
        }

        return start;
    }

    /// <summary>
    /// Moves the orb's motion on to this frame: a Jitter-to-start clip turns the orb by its stored tumble, and unless the look
    /// is still, the stored clip places the control points and the particles take their ties and their life.
    /// </summary>
    /// <returns>Whether this frame plays a Jitter-to-start clip, whose stored draws knock the orb.</returns>
    private bool Play(double seconds, in OrbPose pose)
    {
        bool tumbling = pose.Edge >= 0 && _rig.Edges[pose.Edge].Clip == OrbClip.JitterToStart;
        if (tumbling)
        {
            if (_tumbleEdge != pose.Edge)
            {
                _spin.CopyTo(_spinStart, 0);
                _tumbleEdge = pose.Edge;
            }

            Span<double> turned = stackalloc double[3];
            _opening.Tumble(pose.Route, pose.ClipSeconds, turned);
            for (int axis = 0; axis < 3; axis++)
            {
                _spin[axis] = _spinStart[axis] + turned[axis];
            }
        }
        else
        {
            _tumbleEdge = -1;
        }

        double step = double.IsNaN(_lastSeconds) ? 0 : Math.Max(0, seconds - _lastSeconds);
        _lastSeconds = seconds;
        if (pose.Look.Still)
        {
            return tumbling;
        }

        _motionSeconds += step;
        if (pose.Edge >= 0)
        {
            _rig.Evaluate(pose.Edge, pose.Route, pose.ClipSeconds, _displacement);
        }
        else
        {
            Array.Clear(_displacement);
        }

        _skin.Pose(_particles.Rest, _displacement, _rigged);
        ReadOnlySpan<double> phase = _particles.Phase;
        double t = _motionSeconds;
        for (int index = 0; index < phase.Length; index++)
        {
            int at = index * 3;
            double p = phase[index];
            _position[at] = _rigged[at] + (LifeAmplitude * (Math.Sin((t * LifeX) + p) - _lifeStart[at]));
            _position[at + 1] = _rigged[at + 1] + (LifeAmplitude * (Math.Cos((t * LifeY) + (p * 1.3)) - _lifeStart[at + 1]));
            _position[at + 2] = _rigged[at + 2] + (LifeAmplitude * (Math.Sin((t * LifeZ) + (p * 0.7)) - _lifeStart[at + 2]));
        }

        return tumbling;
    }

    private void ProjectParticles(in Frame frame, OrbJerk? jerk)
    {
        for (int index = 0; index < OrbParticles.SphereCount; index++)
        {
            int at = index * 3;
            Projection p = frame.Project((_position[at] * frame.Scale) + frame.Shake(index * 2), (_position[at + 1] * frame.Scale) + frame.Shake((index * 2) + 1), _position[at + 2] * frame.Scale, true);
            _projected[index] = Jerked(p.Point, frame, jerk);
            _depth[index] = p.Depth;
        }
    }

    /// <summary>The filaments: JARVIS's connection lines, each stored pair drawn while nearer than 8, at most 8,000, each line added.</summary>
    private void GatherFilaments(in Frame frame, in OrbLook look, double amber)
    {
        if (look.Filaments <= 0.01)
        {
            return;
        }

        const double reach = FilamentReach * FilamentReach;
        double light = look.Filaments * 0.12 * frame.Light;
        float width = (float)frame.LineWidth;
        int drawn = 0;
        for (int pair = 0; pair < _filaments.Length && drawn < MaxFilaments; pair += 2)
        {
            int index = _filaments[pair] * 3;
            int other = _filaments[pair + 1] * 3;
            double dx = _position[other] - _position[index];
            double dy = _position[other + 1] - _position[index + 1];
            double dz = _position[other + 2] - _position[index + 2];
            if ((dx * dx) + (dy * dy) + (dz * dz) < reach)
            {
                _lines.Add(_projected[_filaments[pair]], _projected[_filaments[pair + 1]], width, OrbAmber.Of(drawn, Blue, light, amber));
                drawn++;
            }
        }
    }

    /// <summary>The sphere: JARVIS's dots, their light and size set by the density.</summary>
    private void DrawSphere(SKCanvas canvas, SKPaint sprites, in Frame frame, in OrbLook look, double amber)
    {
        double light = (0.25 + (0.5 * look.Density)) * frame.Light;
        double size = (0.25 + (0.2 * look.Density)) * frame.Half;
        for (int index = 0; index < OrbParticles.SphereCount; index++)
        {
            _particleTransforms[index] = Square(_projected[index].X, _projected[index].Y, Math.Max(1, size / _depth[index]));
            _particleColors[index] = OrbAmber.Of(index, Blue, light, amber);
        }

        DrawSprites(canvas, sprites, _particleRects, _particleTransforms, _particleColors);
    }

    /// <summary>The crust: the sphere's surface, its points lighter at the centre and brighter at the rim, and its links.</summary>
    private void ProjectCrust(in Frame frame, in OrbLook look, OrbJerk? jerk, double amber)
    {
        ReadOnlySpan<double> crust = _particles.Crust;
        double size = (0.2 + (0.15 * look.Density)) * frame.Half / CameraZ;
        int shake = OrbParticles.SphereCount * 2;
        for (int index = 0; index < OrbParticles.CrustCount; index++)
        {
            int at = index * 3;
            Projection p = frame.Project((crust[at] * frame.Scale) + frame.Shake(shake + (index * 2)), (crust[at + 1] * frame.Scale) + frame.Shake(shake + (index * 2) + 1), crust[at + 2] * frame.Scale, true);
            _crustProjected[index] = Jerked(p.Point, frame, jerk);
            double fromCentre = Math.Sqrt(Math.Pow(p.Point.X - frame.Centre.X, 2) + Math.Pow(p.Point.Y - frame.Centre.Y, 2));
            double rim = Math.Pow(Math.Min(1, fromCentre / (OrbParticles.CrustRadius * frame.Scale * frame.Focal / p.Depth)), 3);
            double alpha = Math.Round((0.06 + (0.12 * look.Density) + (0.4 * rim)) * frame.Light * 40) / 40;
            _crustTransforms[index] = Square(_crustProjected[index].X, _crustProjected[index].Y, size);
            _crustColors[index] = OrbAmber.Of(index, Blue, alpha, amber);
        }

        ReadOnlySpan<int> links = _particles.CrustLinks;
        double light = (0.03 + (0.06 * look.Density)) * frame.Light;
        float width = (float)frame.LineWidth;
        for (int link = 0; link < links.Length; link += 2)
        {
            if (links[link] >= 0 && links[link + 1] >= 0)
            {
                _lines.Add(_crustProjected[links[link]], _crustProjected[links[link + 1]], width, OrbAmber.Of(link / 2, Blue, light, amber));
            }
        }
    }

    /// <summary>
    /// The core's activity, made of the same points: the nexus (the living core) and the mark. While the mark forms, a dark
    /// disc dims what is behind it, and the formed mark is drawn opaque over it.
    /// </summary>
    private void DrawCoreMode(SKCanvas canvas, SKPaint sprites, in Frame frame, double t, in OrbLook look)
    {
        double coreRadius = IdleRadius * frame.Scale * 0.45;
        double markSize = IdleRadius * frame.Scale * 0.86;
        double pointSize = 0.22 * frame.Focal / CameraZ * 1.4;
        ReadOnlySpan<double> order = _particles.CoreOrder;
        int shake = (OrbParticles.SphereCount + OrbParticles.CrustCount) * 2;
        for (int index = 0; index < OrbParticles.CoreCount; index++)
        {
            double angle = (index * 2.39996) + (t * _coreSpeed[index]);
            double u = (index + 0.5) / OrbParticles.CoreCount;
            double zz = (2 * u) - 1;
            double ring = Math.Sqrt(1 - (zz * zz));
            double r = (0.65 + (1.9 * (0.5 + (0.5 * Math.Sin((index * 1.7) + (t * 0.9)))))) / 2.55;
            (double sin, double cos) = Math.SinCos(angle);
            double x = r * ring * cos * coreRadius;
            double y = r * ring * sin * coreRadius;
            double z = r * zz * coreRadius;
            double m = 0;
            OrbMark.MarkPoint mark = _mark[index % _mark.Count];
            if (look.Morph > 0)
            {
                m = OrbLook.Smooth((look.Morph - order[index]) / 0.65);
                x += ((mark.X * markSize) - x) * m;
                y += ((-mark.Y * markSize) - y) * m;
                z -= z * m;
            }

            Projection p = frame.Project(x + frame.Shake(shake + (index * 2)), y + frame.Shake(shake + (index * 2) + 1), z, false);
            double step = Math.Round(m * 16) / 16;
            double nexus = index < NexusCount ? 0.4 * look.Core : 0;
            double alpha = Math.Min(32, Math.Round(((nexus * (1 - step)) + step) * frame.Light * 32)) / 32;
            SKColor toward = m > 0 ? mark.Light : CoreLight;
            var color = new SKColor(
                (byte)Math.Round(CoreLight.Red + ((toward.Red - CoreLight.Red) * step)),
                (byte)Math.Round(CoreLight.Green + ((toward.Green - CoreLight.Green) * step)),
                (byte)Math.Round(CoreLight.Blue + ((toward.Blue - CoreLight.Blue) * step)),
                OrbAmber.Alpha(alpha));
            bool formed = step > 0.9;
            _coreTransforms[index] = Square(p.Point.X, p.Point.Y, pointSize * (1 + (step * 0.25)));
            _coreAdded[index] = formed ? SKColors.Transparent : color;
            _coreOver[index] = formed ? color : SKColors.Transparent;
        }

        if (look.Morph > 0.01)
        {
            DrawScreen(canvas, frame, markSize, look.Morph);
        }

        // The formed mark is drawn opaque (source-over), as the review draws its strands; on the way it is added light.
        DrawSprites(canvas, sprites, _coreRects, _coreTransforms, _coreAdded);
        sprites.BlendMode = SKBlendMode.SrcOver;
        DrawSprites(canvas, sprites, _coreRects, _coreTransforms, _coreOver);
        sprites.BlendMode = SKBlendMode.Plus;
    }

    /// <summary>Draws one square sprite per transform, each in its colour (the white sprite modulated by it).</summary>
    private void DrawSprites(SKCanvas canvas, SKPaint sprites, SKRect[] rects, SKRotationScaleMatrix[] transforms, SKColor[] colors) =>
        canvas.DrawAtlas(_sprite, rects, transforms, colors, SKBlendMode.Modulate, new SKSamplingOptions(SKFilterMode.Linear), sprites);

    /// <summary>A projected point: its place in the scene and its depth from the camera.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct Projection(SKPoint Point, double Depth);

    /// <summary>
    /// One frame's projection: the slot's centre and half-width, the camera's focal length, the look's radius scale, the
    /// jitter's stored knock, flicker and shakes, and the tumble (three.js Euler XYZ, a perspective camera at
    /// <see cref="CameraZ"/>).
    /// </summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly struct Frame
    {
        private readonly OrbOpening _opening;
        private readonly double _jitter;
        private readonly int _shakeFrom;
        private readonly double _z;
        private readonly double _cosX;
        private readonly double _sinX;
        private readonly double _cosY;
        private readonly double _sinY;
        private readonly double _cosZ;
        private readonly double _sinZ;

        internal Frame(OrbScene scene, SKRect slot, double width, in OrbLook look, OrbOpening.JitterDraws draws, int shakeFrom)
        {
            _opening = scene._opening;
            _jitter = look.Jitter;
            _shakeFrom = shakeFrom;
            _z = Breath(scene._motionSeconds);
            (_sinX, _cosX) = Math.SinCos(scene._spin[0]);
            (_sinY, _cosY) = Math.SinCos(scene._spin[1]);
            (_sinZ, _cosZ) = Math.SinCos(scene._spin[2]);
            Half = width / 2;
            Focal = Half / Math.Tan(FieldOfView / 2);
            LineWidth = Math.Max(1, width / 640);

            // The jitter: the whole orb knocked about and its light flickering, frame by frame, as power switching on.
            double flicker = 1;
            if (_jitter > 0.05)
            {
                flicker = (draws.Gate < 0.35 * _jitter ? 0.25 : 1) * (1 + (draws.Flicker * 0.6 * _jitter));
            }

            Scale = look.Radius * (1 + (draws.Scale * 0.14 * _jitter));
            double knockX = draws.KnockX * width * 0.05 * _jitter;
            double knockY = draws.KnockY * width * 0.05 * _jitter;
            Centre = new SKPoint((float)(slot.MidX + knockX), (float)(slot.MidY + knockY));
            Light = Math.Clamp(look.Fade, 0, 1) * flicker;
        }

        /// <summary>Gets half the orb's drawn width, in points.</summary>
        internal double Half { get; }

        /// <summary>Gets the camera's focal length, in points.</summary>
        internal double Focal { get; }

        /// <summary>Gets the lines' width, in points.</summary>
        internal double LineWidth { get; }

        /// <summary>Gets the look's radius, knocked by the jitter.</summary>
        internal double Scale { get; }

        /// <summary>Gets the orb's centre in the scene, knocked by the jitter.</summary>
        internal SKPoint Centre { get; }

        /// <summary>Gets the orb's light: its fade, flickered by the jitter.</summary>
        internal double Light { get; }

        /// <summary>Gets a coordinate's stored shake under the jitter, in world units; zero without one.</summary>
        /// <param name="coordinate">The coordinate's own index among every shaken coordinate.</param>
        /// <returns>The shake.</returns>
        internal double Shake(int coordinate) => _jitter > 0 ? _opening.Shake(_shakeFrom + coordinate) * 4 * _jitter : 0;

        /// <summary>Projects a world point into the scene, turned by the tumble when it spins with the sphere.</summary>
        /// <param name="x">The world x.</param>
        /// <param name="y">The world y, up.</param>
        /// <param name="z">The world z, toward the camera.</param>
        /// <param name="spin">Whether the point turns with the sphere's tumble.</param>
        /// <returns>The projection.</returns>
        internal Projection Project(double x, double y, double z, bool spin)
        {
            if (spin)
            {
                double x1 = (x * _cosZ) - (y * _sinZ);
                double y1 = (x * _sinZ) + (y * _cosZ);
                double x2 = (x1 * _cosY) + (z * _sinY);
                double z2 = (-x1 * _sinY) + (z * _cosY);
                double y3 = (y1 * _cosX) - (z2 * _sinX);
                double z3 = (y1 * _sinX) + (z2 * _cosX);
                (x, y, z) = (x2, y3, z3);
            }

            double depth = CameraZ - (z + _z);
            return new Projection(new SKPoint((float)(Centre.X + (Focal * x / depth)), (float)(Centre.Y - (Focal * y / depth))), depth);
        }
    }
}
