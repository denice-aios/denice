// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// The Denice orb on the window's GPU, drawn into the orb slot in the scene every desktop presents: the window's content in
/// points, which the page covers one CSS pixel to one point. It is the approved orb (denice-orb.js), ported from JARVIS's
/// orb with its numbers: the sphere (2,000 drifting particles), its filaments (the lines joining near particles, the
/// sphere's material), its crust (2,600 points on a thin shell, every second one joined to each of its two nearest neighbours, brighter at the rim)
/// and its core, whose activity is its mode: the living core, or the Adaptive AI Enterprise mark (<see cref="OrbMark"/>).
/// Each frame shows an <see cref="OrbLook"/>. Its seeded start and jitter make every orb the same orb. It also holds the
/// one mapping from a window's own input units to the scene. Its square sprite lives on the window's GPU context: the
/// window creates the sprite's surface (<see cref="IDesktopWindow.CreateSurface"/>), so this core type holds no
/// GPU-context types. Drawn on the desktop's main thread only.
/// </summary>
internal sealed class OrbScene : IDisposable
{
    /// <summary>The window's initial content width in points.</summary>
    internal const int Width = 1024;

    /// <summary>The window's initial content height in points.</summary>
    internal const int Height = 768;

    private const int SpriteSize = 8;
    private const int ParticleCount = 2000;
    private const int CrustCount = 2600;
    private const int CorePointCount = 6000;
    private const int NexusCount = 2400;
    private const int MaxFilaments = 8000;
    private const double SphereMax = 30;
    private const double NearestZ = 10;
    private const double Fill = 0.95;
    private const double Margin = 0.5;
    private const double FieldOfView = 45 * Math.PI / 180;
    private const double IdleRadius = 28;
    private const double CrustRadius = 25.5;
    private const uint OrbSeed = 11;
    private const uint JitterSeed = 7;
    private static readonly SKColor Blue = new(76, 168, 232);
    private static readonly SKColor CoreLight = new(216, 243, 255);
    private static readonly double FitSine = Math.Sin(Math.Atan(Fill * Math.Tan(FieldOfView / 2)));
    private static readonly double CameraZ = NearestZ + ((SphereMax + Margin) / FitSine);

    private readonly OrbMark _mark;
    private readonly SKImage _sprite;
    private readonly SeededRandom _jitterRandom = new(JitterSeed);
    private readonly double[] _position = new double[ParticleCount * 3];
    private readonly double[] _velocity = new double[ParticleCount * 3];
    private readonly double[] _phase = new double[ParticleCount];
    private readonly double[] _crust = new double[CrustCount * 3];
    private readonly int[] _crustLinks;
    private readonly double[] _coreOrder = new double[CorePointCount];
    private readonly SKPoint[] _projected = new SKPoint[ParticleCount];
    private readonly double[] _depth = new double[ParticleCount];
    private readonly SKPoint[] _crustProjected = new SKPoint[CrustCount];
    private readonly SKRect[] _coreRects = new SKRect[CorePointCount];
    private readonly SKRotationScaleMatrix[] _particleTransforms = new SKRotationScaleMatrix[ParticleCount];
    private readonly SKColor[] _particleColors = new SKColor[ParticleCount];
    private readonly SKRotationScaleMatrix[] _crustTransforms = new SKRotationScaleMatrix[CrustCount];
    private readonly SKColor[] _crustColors = new SKColor[CrustCount];
    private readonly SKRotationScaleMatrix[] _coreTransforms = new SKRotationScaleMatrix[CorePointCount];
    private readonly SKColor[] _coreAdded = new SKColor[CorePointCount];
    private readonly SKColor[] _coreOver = new SKColor[CorePointCount];
    private readonly SKRect[] _particleRects = new SKRect[ParticleCount];
    private readonly SKRect[] _crustRects = new SKRect[CrustCount];
    private double _z;
    private double _zVelocity;
    private double _spinX;
    private double _spinY;
    private double _spinZ;
    private double _energy;
    private bool _jittered;
    private double _lastStep = double.NaN;

    private OrbScene(SKImage sprite, OrbMark mark)
    {
        _sprite = sprite;
        _mark = mark;
        var whole = SKRect.Create(SpriteSize, SpriteSize);
        Array.Fill(_particleRects, whole);
        Array.Fill(_crustRects, whole);
        Array.Fill(_coreRects, whole);
        var random = new SeededRandom(OrbSeed);
        Seed(random);
        _crustLinks = LinkCrust();
    }

    /// <summary>Gets the crust's points: x, y and z for each, in the orb's units.</summary>
    internal ReadOnlySpan<double> CrustPoints => _crust;

    /// <summary>Gets the crust's links: pairs of crust point indexes, each line drawn from the first to the second.</summary>
    internal ReadOnlySpan<int> CrustLinks => _crustLinks;

    /// <inheritdoc />
    public void Dispose() => _sprite.Dispose();

    /// <summary>Creates the orb, drawing its square sprite once on a surface of the window's GPU context.</summary>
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
        return new OrbScene(sprite.Snapshot(), OrbMark.Aaie);
    }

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
    /// Draws the orb with the given look inside its square slot. Unless the look is still, each new frame time moves the
    /// particles one step, as the approved orb moves them once a frame.
    /// </summary>
    /// <param name="canvas">The destination GPU canvas, in scene coordinates.</param>
    /// <param name="seconds">The frame's time in seconds, which animates the core and the drift.</param>
    /// <param name="slot">The orb's square slot in the scene.</param>
    /// <param name="look">How the orb looks in this frame.</param>
    internal void Draw(SKCanvas canvas, double seconds, SKRect slot, in OrbLook look)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        double width = Math.Min(slot.Width, slot.Height);
        if (!(width > 0))
        {
            return;
        }

        UpdateMotion(seconds, look);
        var frame = new Frame(this, slot, width, look);
        if (frame.Light <= 0.001)
        {
            return;
        }

        // Lines and sprites add their light, as JARVIS's additive WebGL does; the sprites take their colours from the atlas.
        using var lines = new SKPaint { IsAntialias = true, BlendMode = SKBlendMode.Plus, Style = SKPaintStyle.Stroke, StrokeWidth = (float)frame.LineWidth };
        using var sprites = new SKPaint { BlendMode = SKBlendMode.Plus, Color = SKColors.White };
        ProjectParticles(frame);
        DrawFilaments(canvas, lines, frame, look);
        DrawSphere(canvas, sprites, frame, look);
        DrawCrust(canvas, lines, sprites, frame, look);
        if (look.Core > 0.01 || look.Morph > 0.001)
        {
            DrawCoreMode(canvas, sprites, frame, seconds, look);
        }

        DrawCore(canvas, frame, look);
    }

    private static byte Alpha(double alpha) => (byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255);

    private static SKColor Lit(SKColor color, double alpha) => color.WithAlpha(Alpha(alpha));

    /// <summary>Sets a sprite square of side <paramref name="size"/> centred at the point.</summary>
    private static SKRotationScaleMatrix Square(double x, double y, double size)
    {
        float scale = (float)(size / SpriteSize);
        return new SKRotationScaleMatrix(scale, 0, (float)(x - (size / 2)), (float)(y - (size / 2)));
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

    /// <summary>The starting ball (orb.ts), each particle's drift phase, the crust's shell and each core point's stagger.</summary>
    private void Seed(SeededRandom random)
    {
        for (int index = 0; index < ParticleCount; index++)
        {
            double theta = random.Next() * Math.PI * 2;
            double phi = Math.Acos((2 * random.Next()) - 1);
            double radius = Math.Pow(random.Next(), 0.5) * 25;
            _position[index * 3] = radius * Math.Sin(phi) * Math.Cos(theta);
            _position[(index * 3) + 1] = radius * Math.Sin(phi) * Math.Sin(theta);
            _position[(index * 3) + 2] = radius * Math.Cos(phi);
            _phase[index] = random.Next() * 1000;
        }

        for (int index = 0; index < CrustCount; index++)
        {
            double y = 1 - ((index + 0.5) / CrustCount * 2);
            double ring = Math.Sqrt(1 - (y * y));
            double theta = index * 2.399963;
            double radius = CrustRadius * (0.97 + (random.Next() * 0.03));
            _crust[index * 3] = Math.Cos(theta) * ring * radius;
            _crust[(index * 3) + 1] = y * radius;
            _crust[(index * 3) + 2] = Math.Sin(theta) * ring * radius;
        }

        for (int index = 0; index < CorePointCount; index++)
        {
            _coreOrder[index] = random.Next() * 0.35;
        }
    }

    /// <summary>Joins every second crust point to each of its two nearest neighbours, once: pairs of (point, neighbour).</summary>
    private int[] LinkCrust()
    {
        var links = new int[CrustCount * 2];
        for (int index = 0; index < CrustCount; index += 2)
        {
            int nearest = -1;
            int second = -1;
            double nearestDistance = double.MaxValue;
            double secondDistance = double.MaxValue;
            for (int other = 0; other < CrustCount; other++)
            {
                if (other == index)
                {
                    continue;
                }

                double dx = _crust[index * 3] - _crust[other * 3];
                double dy = _crust[(index * 3) + 1] - _crust[(other * 3) + 1];
                double dz = _crust[(index * 3) + 2] - _crust[(other * 3) + 2];
                double distance = (dx * dx) + (dy * dy) + (dz * dz);
                if (distance < nearestDistance)
                {
                    (second, secondDistance) = (nearest, nearestDistance);
                    (nearest, nearestDistance) = (other, distance);
                }
                else if (distance < secondDistance)
                {
                    (second, secondDistance) = (other, distance);
                }
            }

            // denice-orb.js: links.push(i, a, i, b), two pairs that each start at this point; the index steps by two, so its
            // four slots never meet the next point's.
            links[index * 2] = index;
            links[(index * 2) + 1] = nearest;
            links[(index * 2) + 2] = index;
            links[(index * 2) + 3] = second;
        }

        return links;
    }

    /// <summary>One frame's motion: the tumble a jitter starts, the slow breath, and the particles' drift (orb.ts at idle speed).</summary>
    private void UpdateMotion(double t, in OrbLook look)
    {
        // A change of look starts JARVIS's transition tumble (energy 1, x .985 a frame); the jitter is one.
        if (look.Jitter > 0.5 && !_jittered)
        {
            _energy = 1;
            _jittered = true;
        }
        else if (look.Jitter <= 0)
        {
            _jittered = false;
        }

        if (look.Still || t.Equals(_lastStep))
        {
            return;
        }

        _lastStep = t;
        _energy *= 0.985;
        if (_energy > 0.05)
        {
            _spinX += _energy * 0.012 * Math.Sin(t * 1.7);
            _spinY += _energy * 0.015;
            _spinZ += _energy * 0.008 * Math.Cos(t * 1.3);
        }

        // Idle: a slow breath toward and away from the camera.
        double target = Math.Sin(t * 0.12) * 2;
        _zVelocity += (target - _z) * 0.008;
        _zVelocity *= 0.94;
        _z += _zVelocity;
        Drift(t);
    }

    /// <summary>The particles' drift at idle speed (orb.ts), pulled inside idle's radius and held inside the fitted radius.</summary>
    private void Drift(double t)
    {
        const double speed = 0.05;
        double maxRadius = Math.Min(SphereMax, ((CameraZ - _z) * FitSine) - Margin);
        for (int index = 0; index < ParticleCount; index++)
        {
            int at = index * 3;
            double x = _position[at];
            double y = _position[at + 1];
            double z = _position[at + 2];
            double phase = _phase[index];
            _velocity[at] += Math.Sin((t * 0.05) + phase) * 0.001 * speed;
            _velocity[at + 1] += Math.Cos((t * 0.06) + (phase * 1.3)) * 0.001 * speed;
            _velocity[at + 2] += Math.Sin((t * 0.055) + (phase * 0.7)) * 0.001 * speed;
            _velocity[at] += Math.Sin((t * 0.02) + (phase * 2.1) + (y * 0.1)) * 0.0008 * speed;
            _velocity[at + 1] += Math.Cos((t * 0.025) + (phase * 1.7) + (z * 0.1)) * 0.0008 * speed;
            _velocity[at + 2] += Math.Sin((t * 0.022) + (phase * 0.9) + (x * 0.1)) * 0.0008 * speed;
            double length = Math.Sqrt((x * x) + (y * y) + (z * z));
            double distance = length > 0 ? length : 0.01;
            double pull = (Math.Max(0, distance - IdleRadius) * 0.002) + (0.001 * speed);
            for (int axis = 0; axis < 3; axis++)
            {
                _velocity[at + axis] -= _position[at + axis] / distance * pull;
                _velocity[at + axis] *= 0.992;
                _position[at + axis] += _velocity[at + axis];
            }

            double radius = Math.Sqrt((_position[at] * _position[at]) + (_position[at + 1] * _position[at + 1]) + (_position[at + 2] * _position[at + 2]));
            if (radius > maxRadius)
            {
                double scale = maxRadius / radius;
                _position[at] *= scale;
                _position[at + 1] *= scale;
                _position[at + 2] *= scale;
            }
        }
    }

    private void ProjectParticles(in Frame frame)
    {
        for (int index = 0; index < ParticleCount; index++)
        {
            int at = index * 3;
            Projection p = frame.Project((_position[at] * frame.Scale) + frame.Shake(), (_position[at + 1] * frame.Scale) + frame.Shake(), _position[at + 2] * frame.Scale, true);
            _projected[index] = p.Point;
            _depth[index] = p.Depth;
        }
    }

    /// <summary>The filaments: JARVIS's connection lines, every third particle joined to others nearer than 8, each line added.</summary>
    private void DrawFilaments(SKCanvas canvas, SKPaint lines, in Frame frame, in OrbLook look)
    {
        if (look.Filaments <= 0.01)
        {
            return;
        }

        double reach = 8 * frame.Scale;
        double reachSquared = reach * reach;
        lines.Color = Lit(Blue, look.Filaments * 0.12 * frame.Light);
        int drawn = 0;
        for (int index = 0; index < ParticleCount && drawn < MaxFilaments; index += 3)
        {
            for (int other = index + 3; other < ParticleCount && drawn < MaxFilaments; other += 3)
            {
                double dx = (_position[other * 3] - _position[index * 3]) * frame.Scale;
                double dy = (_position[(other * 3) + 1] - _position[(index * 3) + 1]) * frame.Scale;
                double dz = (_position[(other * 3) + 2] - _position[(index * 3) + 2]) * frame.Scale;
                if ((dx * dx) + (dy * dy) + (dz * dz) < reachSquared)
                {
                    canvas.DrawLine(_projected[index], _projected[other], lines);
                    drawn++;
                }
            }
        }
    }

    /// <summary>The sphere: JARVIS's dots, their light and size set by the density.</summary>
    private void DrawSphere(SKCanvas canvas, SKPaint sprites, in Frame frame, in OrbLook look)
    {
        SKColor color = Lit(Blue, (0.25 + (0.5 * look.Density)) * frame.Light);
        double size = (0.25 + (0.2 * look.Density)) * frame.Half;
        for (int index = 0; index < ParticleCount; index++)
        {
            _particleTransforms[index] = Square(_projected[index].X, _projected[index].Y, Math.Max(1, size / _depth[index]));
            _particleColors[index] = color;
        }

        DrawSprites(canvas, sprites, _particleRects, _particleTransforms, _particleColors);
    }

    /// <summary>The crust: the sphere's surface, its links and points, lighter at the centre and brighter at the rim.</summary>
    private void DrawCrust(SKCanvas canvas, SKPaint lines, SKPaint sprites, in Frame frame, in OrbLook look)
    {
        double size = (0.2 + (0.15 * look.Density)) * frame.Half / CameraZ;
        for (int index = 0; index < CrustCount; index++)
        {
            int at = index * 3;
            Projection p = frame.Project((_crust[at] * frame.Scale) + frame.Shake(), (_crust[at + 1] * frame.Scale) + frame.Shake(), _crust[at + 2] * frame.Scale, true);
            _crustProjected[index] = p.Point;
            double fromCentre = Math.Sqrt(Math.Pow(p.Point.X - frame.Centre.X, 2) + Math.Pow(p.Point.Y - frame.Centre.Y, 2));
            double rim = Math.Pow(Math.Min(1, fromCentre / (CrustRadius * frame.Scale * frame.Focal / p.Depth)), 3);
            double alpha = Math.Round((0.06 + (0.12 * look.Density) + (0.4 * rim)) * frame.Light * 40) / 40;
            _crustTransforms[index] = Square(p.Point.X, p.Point.Y, size);
            _crustColors[index] = Lit(Blue, alpha);
        }

        lines.Color = Lit(Blue, (0.03 + (0.06 * look.Density)) * frame.Light);
        for (int link = 0; link < _crustLinks.Length; link += 2)
        {
            if (_crustLinks[link] >= 0 && _crustLinks[link + 1] >= 0)
            {
                canvas.DrawLine(_crustProjected[_crustLinks[link]], _crustProjected[_crustLinks[link + 1]], lines);
            }
        }

        DrawSprites(canvas, sprites, _crustRects, _crustTransforms, _crustColors);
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
        for (int index = 0; index < CorePointCount; index++)
        {
            double angle = (index * 2.39996) + (t * (0.6 + (0.18 * Math.Sin(index))));
            double u = (index + 0.5) / CorePointCount;
            double zz = (2 * u) - 1;
            double ring = Math.Sqrt(1 - (zz * zz));
            double r = (0.65 + (1.9 * (0.5 + (0.5 * Math.Sin((index * 1.7) + (t * 0.9)))))) / 2.55;
            double x = r * ring * Math.Cos(angle) * coreRadius;
            double y = r * ring * Math.Sin(angle) * coreRadius;
            double z = r * zz * coreRadius;
            double m = 0;
            OrbMark.MarkPoint mark = _mark[index % _mark.Count];
            if (look.Morph > 0)
            {
                m = OrbLook.Smooth((look.Morph - _coreOrder[index]) / 0.65);
                x += ((mark.X * markSize) - x) * m;
                y += ((-mark.Y * markSize) - y) * m;
                z -= z * m;
            }

            Projection p = frame.Project(x + frame.Shake(), y + frame.Shake(), z, false);
            double step = Math.Round(m * 16) / 16;
            double nexus = index < NexusCount ? 0.4 * look.Core : 0;
            double alpha = Math.Min(32, Math.Round(((nexus * (1 - step)) + step) * frame.Light * 32)) / 32;
            SKColor toward = m > 0 ? mark.Light : CoreLight;
            var color = new SKColor(
                (byte)Math.Round(CoreLight.Red + ((toward.Red - CoreLight.Red) * step)),
                (byte)Math.Round(CoreLight.Green + ((toward.Green - CoreLight.Green) * step)),
                (byte)Math.Round(CoreLight.Blue + ((toward.Blue - CoreLight.Blue) * step)),
                Alpha(alpha));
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
    /// jitter's knock and flicker, and the tumble (three.js Euler XYZ, a perspective camera at <see cref="CameraZ"/>).
    /// </summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly struct Frame
    {
        private readonly SeededRandom _random;
        private readonly double _jitter;
        private readonly double _z;
        private readonly double _cosX;
        private readonly double _sinX;
        private readonly double _cosY;
        private readonly double _sinY;
        private readonly double _cosZ;
        private readonly double _sinZ;

        internal Frame(OrbScene scene, SKRect slot, double width, in OrbLook look)
        {
            _random = scene._jitterRandom;
            _jitter = look.Jitter;
            _z = scene._z;
            (_sinX, _cosX) = Math.SinCos(scene._spinX);
            (_sinY, _cosY) = Math.SinCos(scene._spinY);
            (_sinZ, _cosZ) = Math.SinCos(scene._spinZ);
            Half = width / 2;
            Focal = Half / Math.Tan(FieldOfView / 2);
            LineWidth = Math.Max(1, width / 640);

            // The jitter: the whole orb knocked about and its light flickering, frame by frame, as power switching on.
            double flicker = 1;
            if (_jitter > 0.05)
            {
                flicker = (_random.Next() < 0.35 * _jitter ? 0.25 : 1) * (1 + (_random.NextCentered() * 0.6 * _jitter));
            }

            Scale = look.Radius * (1 + (_random.NextCentered() * 0.14 * _jitter));
            double knockX = _random.NextCentered() * width * 0.05 * _jitter;
            double knockY = _random.NextCentered() * width * 0.05 * _jitter;
            Centre = new SKPoint((float)(slot.MidX + knockX), (float)(slot.MidY + knockY));
            Light = Math.Clamp(look.Fade, 0, 1) * flicker;
        }

        /// <summary>Gets half the orb's drawn width, in points.</summary>
        internal double Half { get; }

        /// <summary>Gets the camera's focal length, in points.</summary>
        internal double Focal { get; }

        /// <summary>Gets the filaments' line width, in points.</summary>
        internal double LineWidth { get; }

        /// <summary>Gets the look's radius, knocked by the jitter.</summary>
        internal double Scale { get; }

        /// <summary>Gets the orb's centre in the scene, knocked by the jitter.</summary>
        internal SKPoint Centre { get; }

        /// <summary>Gets the orb's light: its fade, flickered by the jitter.</summary>
        internal double Light { get; }

        /// <summary>Gets a point's shake under the jitter, in world units; zero without one.</summary>
        /// <returns>The shake.</returns>
        internal double Shake() => _jitter > 0 ? _random.NextCentered() * 4 * _jitter : 0;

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
