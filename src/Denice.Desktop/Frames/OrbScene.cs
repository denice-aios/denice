// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using Denice.Abstractions.Ownership;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// The Denice orb on the window's GPU, drawn into the orb slot in the scene every desktop presents: the window's content in
/// points, which the page covers one CSS pixel to one point. Its idle look is the decided planet (orb-planet.html, Tim:
/// "Okay let's start with this, I may change it later but we'lls tart with this."): the crust (<see cref="OrbCrust"/>), a
/// thin, crisp shell of 5,200 round dots of mixed sizes and brightness with surface features, lit from the upper left and
/// turning as one body once every 25 s about an axis that leans a little right and toward the viewer, its edge always a
/// perfect circle; the fog (<see cref="OrbFog"/>), about 4,000 particles flowing out from the core to the crust in many fine
/// currents, played from its stored lanes on the idle ring's keyframes, drawn only as ribbons of light
/// (<see cref="OrbLines"/>) and turning with the orb once every 38 s; and the
/// idle core, the feeding heart, which is no separate object: near the centre the fog's own ribbons grow wider and brighter
/// and swell as the core pushes out more (Tim: "Feeding heart looks the best."). The active core of the start (12,000
/// points), whose activity is its mode, the living core or a figure (<see cref="OrbFigure"/>: the Adaptive AI Enterprise mark,
/// or what a showing on the orb's stack shows), plays
/// the orb's stored motion (<see cref="OrbMotion"/>) as before: each frame's <see cref="OrbPose"/> names a stored step and
/// the time into it, and the body (<see cref="OrbBody"/>) places its points from the core rig, inside the active core's
/// own turn and breath; the old solid core and its halo show only with it (Tim: "NOT somethign that replaces active but
/// somethign."). The fog and the crust are placed from the frame clock's time and seeds alone, so the same run draws the
/// same frames. The modifiers, Degraded's jerk and amber and the jitter's knocks, apply to every point of the crust, the
/// fog and the core the same way; the jitter's knocks, flicker, shakes and tumble are the clip's stored draws. Lines and
/// ribbons are drawn in batches and points as sprites. It also holds the one mapping from a window's own input units to
/// the scene. Its sprites live on the window's GPU context: the window creates the sprites' surface
/// (<see cref="IWindowFrames.CreateSurface"/>), so this core type holds no GPU-context types. Drawn by one thread at a time;
/// the fog's per-strand work of a frame is split across its workers (<see cref="OrbWorkers"/>), each its own particles,
/// and their ribbons are gathered in the particles' order, so the frame is the same as drawn on one thread.
/// </summary>
internal sealed class OrbScene : IDisposable
{
    /// <summary>The fitted sphere's largest radius.</summary>
    internal const double SphereMax = 30;

    /// <summary>Idle's radius, which the drift pulls the particles inside.</summary>
    internal const double IdleRadius = 28;

    /// <summary>The margin kept between the sphere and the view's edge.</summary>
    internal const double Margin = 0.5;

    /// <summary>The seconds the crust takes to turn once (Tim: "LOOK the spin shoudl be about 25s / revolution.").</summary>
    internal const double CrustTurnSeconds = 25;

    /// <summary>The seconds the fog takes to turn once: with the orb, a little slower (Tim: "it shoudl at least move with the orb a bit.").</summary>
    internal const double FogTurnSeconds = 38;

    /// <summary>The active core's own light: its points' before they become a figure, and a text's.</summary>
    internal static readonly SKColor CoreLight = new(216, 243, 255);

    // The sprites: a square (the active core's points) and a round dot (the crust's), apart so neither bleeds.
    private const int SpriteSize = 8;
    private const int DotSize = 32;
    private const int DotAt = 16;
    private const int NexusCount = OrbParticles.CoreCount * 2 / 5;
    private const double NearestZ = 10;
    private const double Fill = 0.95;
    private const double FieldOfView = 45 * Math.PI / 180;
    private const int ShakeStride = 1597;

    // The active core's steady turn in the base design: one turn in 90 s, "slow and not anoying, and slow enough to not
    // triger someone".
    private const double TurnPerSecond = 2 * Math.PI / 90;

    // The planet's axis leans about 17 degrees right (about z) and 22 degrees toward the viewer (about x).
    private const double TiltZ = -0.30;
    private const double TiltX = 0.38;

    // The fog's light: each ribbon's light (many fine currents' 0.9 of the flow's 0.5), a break-away's more, and its
    // half-width, 0.9 of a pixel on the design's orb, which is 560 CSS pixels wide on Tim's screen.
    private const double FlowLight = 0.5 * 0.9;
    private const double StrayLight = 1.25;
    private const double RibbonHalfWidth = 0.9 / 560;

    // The least light a ribbon's place is drawn with: one step of an 8-bit colour.
    private const double Faint = 1.0 / 255;

    // How far, in points, a ribbon may pass from a place it leaves out: a third of a pixel on Tim's screen.
    private const double RibbonTolerance = 0.3;

    // The feeding heart: the ribbons within 6 of the centre (more as the core pushes) grow wider and brighter.
    private const double HeartReach = 6;
    private const double HeartWider = 1.4;
    private const double HeartBrighter = 0.4;

    // The feeding heart's glow at the centre: its light as the core pushes, as much as the core is idle.
    private const double HeartGlow = 0.35;

    // How much of the shell rig's motion carries the crust's geographic shapes: the shell's work, a little.
    private const float ShellWork = 0.3f;

    // How many pieces a frame's lines may be broken into, on average, by a Degraded jerk's slices.
    private const int Broken = 3;

    // The most outlines and paths of shapes a frame draws, and the most points along one.
    private const int ShapeStrips = 1024 * Broken;
    private const int ShapePlaces = 1024;

    // The most coins whose sorting rooms are kept: a figure's and the one before's, with room to spare.
    private const int MostCoins = 4;

    // The coin shows as the mark is formed: from this share of the morph to the whole of it.
    private const double CoinFrom = 0.6;

    private static readonly SKColor Blue = new(76, 168, 232);

    // Along each ribbon, by the frames behind its head: its light fading and its width narrowing, out to the trail's end.
    private static readonly double[] Fade = [.. Enumerable.Range(0, OrbFog.Places * OrbFog.PlaceFrames).Select(m => Math.Pow(1 - (Behind(m) / (OrbFlow.Trail - 1)), 1.4))];
    private static readonly double[] Taper = [.. Enumerable.Range(0, OrbFog.Places * OrbFog.PlaceFrames).Select(m => 1 - (0.5 * Behind(m) / (OrbFlow.Trail - 1)))];

    private readonly OrbFigure _mark;
    private readonly SKImage _sprite;
    private readonly OrbParticles _particles;
    private readonly OrbCrust _crust;
    private readonly OrbFog _fog;
    private readonly OrbGraph _graph;
    private readonly OrbOpening _opening;
    private readonly OrbBody _body;
    private readonly OrbLines _lines;
    private readonly OrbLines _ribbons;
    private readonly OrbMotion _motion;
    private readonly Dictionary<OrbCoin, OrbCoin.Order> _coinOrders = [];
    private readonly OrbCrustMap _map;
    private readonly OrbLines _shapeLines;
    private readonly ShapePainter _painter;
    private readonly ShapeObject _heart;
    private readonly OrbRigField _fogField;
    private readonly OrbRigField _shellField;
    private readonly double[] _shellDisplacement;
    private readonly float[] _fogX;
    private readonly float[] _fogY;
    private readonly float[] _fogZ;
    private readonly float[] _fogWidth;
    private readonly float[] _fogPlaceX;
    private readonly float[] _fogPlaceY;
    private readonly float[] _fogFront;
    private readonly float[] _fogNear;
    private readonly FogPlaces _fogPlaces;
    private readonly OrbWorkers _workers;
    private readonly WorkShare[] _shares;
    private readonly Action<int> _sharedPart;
    private readonly SKPoint[] _crustProjected = new SKPoint[OrbParticles.CrustCount];
    private readonly SKPoint[] _sliceShoves = new SKPoint[512];
    private readonly double[] _crustLight = new double[OrbParticles.CrustCount];
    private readonly SKRect[] _coreRects = new SKRect[OrbParticles.CoreCount];
    private readonly SKRotationScaleMatrix[] _crustTransforms = new SKRotationScaleMatrix[OrbParticles.CrustCount];
    private readonly SKColor[] _crustColors = new SKColor[OrbParticles.CrustCount];
    private readonly SKRotationScaleMatrix[] _coreTransforms = new SKRotationScaleMatrix[OrbParticles.CoreCount];
    private readonly SKColor[] _coreAdded = new SKColor[OrbParticles.CoreCount];
    private readonly SKColor[] _coreOver = new SKColor[OrbParticles.CoreCount];
    private readonly SKRect[] _crustRects = new SKRect[OrbParticles.CrustCount];
    private readonly double[] _spin = new double[3];
    private readonly double[] _spinStart = new double[3];
    private double _motionSeconds;
    private OrbSlices _slices;
    private double _turn;
    private double _lastSeconds = double.NaN;
    private bool _tumbling;
    private FogGather _fogGather;
    private LinkGather _linkGather;

    private OrbScene([Owned] SKImage sprite, [Owned] OrbFigure mark, OrbMotion motion, int workers)
    {
        try
        {
            _sprite = sprite;
            _mark = mark;
            _motion = motion;
            _map = OrbCrustMap.Create(Blue);
            _fogField = OrbRigField.Create(motion.Core, OrbParticles.CrustRadius + 2);
            _shellField = OrbRigField.Create(motion.Shell, OrbParticles.CrustRadius + 2);
            _shellDisplacement = new double[motion.Shell.ControlRest.Length];
            _heart = new ShapeObject("feeding-heart", ShapeBase.Point(), ShapeDepth.None, new ShapeMaterial(ShapeMaterialKind.Glow, CoreLight, HeartGlow), ShapePlacement.Centred((float)HeartReach), ShapeFacing.Viewer, ShapeMoves.None);
            _particles = OrbParticles.Create();
            _crust = OrbCrust.Create(_particles);
            _fog = OrbFog.Create(motion);
            _graph = motion.Graph;
            _opening = motion.Opening;
            _body = OrbBody.Create(_particles, motion);

            // Room for each line and ribbon broken into pieces by a Degraded jerk's slices.
            _lines = OrbLines.Create(_particles.CrustLinks.Length / 2 * Broken);
            _ribbons = OrbLines.Create(_fog.MostAlive * Broken, OrbFog.Places);
            _shapeLines = OrbLines.Create(ShapeStrips, ShapePlaces);
            _painter = new ShapePainter(_shapeLines);
            int places = ((_fog.MostAlive * OrbFog.Places) + Vector<float>.Count - 1) / Vector<float>.Count * Vector<float>.Count;
            _fogX = new float[places];
            _fogY = new float[places];
            _fogZ = new float[places];
            _fogWidth = new float[places];
            _fogPlaceX = new float[places];
            _fogPlaceY = new float[places];
            _fogFront = new float[places];
            _fogNear = new float[places];
            _fogPlaces = new FogPlaces(_fogX, _fogY, _fogZ, _fogWidth, _fogPlaceX, _fogPlaceY, _fogFront, _fogNear);
            _workers = OrbWorkers.Create(workers);
            int linksEach = ((_particles.CrustLinks.Length / 2) + workers - 1) / workers;
            _shares = [.. Enumerable.Range(0, workers).Select(_ => workers > 1
                ? new WorkShare(OrbStrips.Create(OrbFog.Places, (_fog.MostAlive / workers) + Vector<float>.Count), OrbStrips.Create(2, linksEach * Broken))
                : new WorkShare(null, null))];
            _sharedPart = SharedPart;
            Array.Fill(_crustRects, SKRect.Create(DotAt, 0, DotSize, DotSize));
            Array.Fill(_coreRects, SKRect.Create(SpriteSize, SpriteSize));
        }
        catch
        {
            // No scene owns what the constructor took or had made: it is released here.
            Dispose();
            throw;
        }
    }

    /// <summary>Gets the sine of the half angle the fitted sphere fills.</summary>
    internal static double FitSine { get; } = Math.Sin(Math.Atan(Fill * Math.Tan(FieldOfView / 2)));

    /// <summary>Gets the size of the sprites' surface: the square, a gap, and the round dot.</summary>
    internal static SKSizeI SpriteAtlas { get; } = new(DotAt + DotSize, DotSize);

    /// <summary>Gets the camera's distance from the orb's centre.</summary>
    internal static double CameraZ { get; } = NearestZ + ((SphereMax + Margin) / FitSine);

    /// <summary>Gets the crust's points: x, y and z for each, in the orb's units.</summary>
    internal ReadOnlySpan<double> CrustPoints => _particles.Crust;

    /// <summary>Gets the crust's links: pairs of crust point indexes, each line drawn from the first to the second.</summary>
    internal ReadOnlySpan<int> CrustLinks => _particles.CrustLinks;

    /// <summary>Gets the fog, as the last frame drew it.</summary>
    internal OrbFog Fog => _fog;

    /// <summary>
    /// Gets or sets a value indicating whether every ribbon is drawn through every place it keeps, and every lit link is
    /// drawn, as the design draws them, instead of only what shows: to measure what leaving out costs the look.
    /// </summary>
    internal bool EveryPlace { get; set; }

    /// <summary>Gets the coin's transform into the orb's units as seen, as last drawn: its turn, size and the core's breath.</summary>
    internal Matrix4x4 CoinPlaced { get; private set; }

    /// <summary>
    /// Gets the active core's points as last placed, in the orb's units: the nexus's turned with the core, the mark's turned
    /// with the coin alone, before they are sized and projected.
    /// </summary>
    internal ReadOnlySpan<double> CorePoints => _body.Core;

    /// <summary>Gets or sets what keeps the frames' cost as they are drawn, or <see langword="null"/> to keep none.</summary>
    internal OrbFrameCost? Cost { get; set; }

    /// <inheritdoc />
    /// <remarks>
    /// The one list of what the scene owns. It passes over what is not made yet, as its constructor calls it too when it
    /// fails part way, so what it took and made so far is released.
    /// </remarks>
    public void Dispose()
    {
        _workers?.Dispose();
        _sprite?.Dispose();
        _painter?.Dispose();
        _mark?.Dispose();
        _map?.Dispose();
        _heart?.Dispose();
    }

    /// <summary>
    /// Creates the orb over the stored motion embedded in the app, drawing its sprites (a square and a round dot) once on a
    /// surface of the window's GPU context. Every way the orb draws is then drawn once on that surface, lit, so its native calls are bound
    /// and its GPU programs built before its first frame: its first lit frame draws on time even while the browser loads
    /// (measured on an Intel Mac: without it, the first lit frame waited 1.2 s for the browser's start).
    /// </summary>
    /// <param name="createSurface">Creates a premultiplied surface of the given pixel width and height on the window's GPU context.</param>
    /// <returns>The orb owning its sprite, disposed before the window.</returns>
    internal static OrbScene Create(Func<int, int, SKSurface> createSurface) => Create(createSurface, 1);

    /// <summary>
    /// Creates the orb as <see cref="Create(Func{int, int, SKSurface})"/> does, with its fog's per-strand work split across a
    /// number of workers (<see cref="OrbWorkers.CountFor"/>).
    /// </summary>
    /// <param name="createSurface">Creates a premultiplied surface of the given pixel width and height on the window's GPU context.</param>
    /// <param name="workers">How many workers split the fog's work, the drawing thread among them: 1 draws it on that thread alone.</param>
    /// <returns>The orb owning its sprite and its workers, disposed before the window.</returns>
    internal static OrbScene Create(Func<int, int, SKSurface> createSurface, int workers)
    {
        ArgumentNullException.ThrowIfNull(createSurface);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workers);
        using SKSurface? sprite = createSurface(SpriteAtlas.Width, SpriteAtlas.Height);
        if (sprite is null || sprite.Handle == 0)
        {
            throw new InvalidOperationException("Cannot allocate the orb's sprite on the GPU.");
        }

        DrawSprites(sprite.Canvas);
        OrbFigure mark = OrbFigure.CreateAaie();
        SKImage image;
        try
        {
            image = sprite.Snapshot();
        }
        catch
        {
            // The scene was never made to own the mark.
            mark.Dispose();
            throw;
        }

        OrbScene? scene = new(image, mark, OrbMotion.Stored, workers);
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

    /// <summary>
    /// The active core's slow breath toward and away from the camera at a time of the orb's motion (JARVIS's idle). The
    /// planet has none: it never comes toward the viewer and away (Tim: "THIS is bouncing not breathign.").
    /// </summary>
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
    /// Adds one particle's ribbon in one pass over its places: up to where its fading light falls below <see cref="Faint"/>,
    /// and of those, unless every place must be drawn, its corners and the ends of its straight runs
    /// (<see cref="OrbRibbonPlaces"/>), chosen on its own places before the fog's turn; each place as it is chosen given its
    /// width and light and handed to the ribbon's strip, which is cut at a Degraded jerk's slices as it goes.
    /// </summary>
    /// <param name="ribbons">What builds the fog's ribbons.</param>
    /// <param name="slices">The jerk's slices.</param>
    /// <param name="places">The fog's places this frame.</param>
    /// <param name="look">What the frame's ribbons share.</param>
    /// <param name="from">The particle's first place among the fog's places.</param>
    /// <param name="age">How many frames the particle has been on its way.</param>
    /// <param name="id">The particle's own number.</param>
    /// <param name="light">The ribbon's light at its head.</param>
    internal static void AddRibbon(OrbStripBuilder ribbons, in OrbSlices slices, FogPlaces places, in RibbonLook look, int from, int age, int id, double light)
    {
        int count = OrbFog.Places;
        double peak = light * look.Brightest;
        while (look.LeaveOut && count > 1 && peak * Fade[OrbFog.FramesBehindAt(age, count - 1)] < Faint)
        {
            count--;
        }

        ribbons.Begin(slices);
        if (look.LeaveOut)
        {
            var walk = new OrbRibbonPlaces.Walk(look.Tolerance);
            for (int place = 0; place < count; place++)
            {
                int at = from + place;
                int keep = walk.Next(place, new Vector3(places.X[at], places.Y[at], places.Z[at]), places.Widths[at]);
                if (keep >= 0)
                {
                    Put(ribbons, places, look, from + keep, OrbFog.FramesBehindAt(age, keep), id, light);
                }
            }

            if (count > 1)
            {
                Put(ribbons, places, look, from + count - 1, OrbFog.FramesBehindAt(age, count - 1), id, light);
            }
        }
        else
        {
            for (int place = 0; place < count; place++)
            {
                Put(ribbons, places, look, from + place, OrbFog.FramesBehindAt(age, place), id, light);
            }
        }

        ribbons.End();
    }

    /// <summary>
    /// Gets where a point of the planet shows in a slot at a time of the frame clock, at idle, as a frame draws it: turned
    /// with the crust or with the fog.
    /// </summary>
    /// <param name="slot">The orb's square slot in the scene.</param>
    /// <param name="seconds">The frame clock's time.</param>
    /// <param name="fog">Whether the point turns with the fog; otherwise with the crust.</param>
    /// <param name="x">The point's x, in the orb's units.</param>
    /// <param name="y">The point's y, up.</param>
    /// <param name="z">The point's z, toward the viewer.</param>
    /// <returns>The point in the scene.</returns>
    internal SKPoint PlaceOnPlanet(SKRect slot, double seconds, bool fog, double x, double y, double z)
    {
        var frame = new Frame(this, slot, Math.Min(slot.Width, slot.Height), OrbLook.Idle, OrbOpening.JitterDraws.None, 0, seconds);
        return frame.Place(fog ? frame.FogTurn : frame.CrustTurn, x, y, z, 0).Point;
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
        OrbOpening.JitterDraws draws = tumbling ? _opening.Draws(pose.Variation, pose.ClipSeconds) : OrbOpening.JitterDraws.None;
        var frame = new Frame(this, slot, width, look, draws, tumbling ? OrbOpening.Frame(pose.ClipSeconds) * ShakeStride : 0, seconds);
        if (frame.Light <= 0.001)
        {
            return;
        }

        // Lines, ribbons and sprites add their light, as the design's additive WebGL does; the sprites take their colours from the atlas.
        using var lines = new SKPaint { BlendMode = SKBlendMode.Plus, Color = SKColors.White };
        using var sprites = new SKPaint { BlendMode = SKBlendMode.Plus, Color = SKColors.White };
        _slices = new OrbSlices(OrbJerk.Of(pose.Degraded, pose.Pace), frame.Centre, frame.Focal / CameraZ).Worked(_sliceShoves, frame.Half * 2);
        double amber = pose.Degraded.Amber;
        Cost?.Start();
        _fog.MoveTo(seconds, pose.Faster);
        Cost?.Lap(OrbFrameStage.Flow);
        _crust.Feed(_fog, (2 * Math.PI / FogTurnSeconds) - (2 * Math.PI / CrustTurnSeconds));
        Cost?.Lap(OrbFrameStage.Glow);
        _painter.Reset();
        var view = new ShapeView(frame.Centre, frame.Focal, CameraZ) { Slices = _slices };
        ProjectCrust(frame, look, amber);
        DrawMap(frame, view, amber);
        Cost?.Lap(OrbFrameStage.Crust);
        GatherFog(frame, look, amber);
        BuildShared();
        Cost?.Lap(OrbFrameStage.Ribbons);
        _lines.Draw(canvas, lines);
        _shapeLines.Draw(canvas, lines);
        _ribbons.Draw(canvas, lines);
        DrawSprites(canvas, sprites, _crustRects, _crustTransforms, _crustColors);
        double heart = (1 - Math.Clamp(look.Core, 0, 1)) * _fog.Drive() * frame.Light;
        _painter.Draw(canvas, _heart, _heart.Placement.World(Quaternion.Identity) * Matrix4x4.CreateScale((float)frame.Scale), view, heart, (float)frame.LineWidth, amber, 0);
        Cost?.Lap(OrbFrameStage.HandOff);

        bool active = DrawActive(canvas, lines, sprites, frame, pose, view);
        Cost?.Lap(OrbFrameStage.Core);
        Cost?.End(
            _lines.Handed + _shapeLines.Handed + _ribbons.Handed + _painter.Handed,
            _crustRects.Length + (active ? 2 * _coreRects.Length : 0),
            _lines.Drawn + _shapeLines.Drawn + _ribbons.Drawn,
            _lines.DrawnPlaces + _shapeLines.DrawnPlaces + _ribbons.DrawnPlaces);
    }

    /// <summary>Hands one kept place of a fog ribbon to its strip: where it shows, its width and its light.</summary>
    private static void Put(OrbStripBuilder ribbons, FogPlaces places, in RibbonLook look, int at, int behind, int id, double light)
    {
        double front = places.Front[at];
        double near = places.Near[at];
        ribbons.Put(
            new SKPoint(places.PlaceX[at], places.PlaceY[at]),
            (float)(look.HalfWidth * places.Widths[at] * (0.65 + (0.5 * front)) * Taper[behind] * (1 + (HeartWider * near))),
            look.Tint.At(id, light * Fade[behind] * (0.5 + (0.5 * front)) * (1 + (HeartBrighter * near * near))));
    }

    private static SKColor Lit(SKColor color, double alpha) => color.WithAlpha(OrbAmber.Alpha(alpha));

    private static double Behind(int frames) => Math.Min(frames, OrbFlow.Trail - 1);

    /// <summary>Sets a sprite of side <paramref name="size"/> centred at the point, from the atlas's sprite of side <paramref name="side"/>.</summary>
    private static SKRotationScaleMatrix Square(double x, double y, double size, int side = SpriteSize)
    {
        float scale = (float)(size / side);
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

    /// <summary>
    /// The sprites, drawn once: a white square for the active core's points and a round white dot for the crust's, crisp
    /// with only its rim smoothed (the design's 0.45 edge: full light out to 0.55 of its radius, then a smoothstep to none).
    /// </summary>
    private static void DrawSprites(SKCanvas canvas)
    {
        canvas.Clear(SKColors.Transparent);
        using var white = new SKPaint { Color = SKColors.White };
        canvas.DrawRect(SKRect.Create(SpriteSize, SpriteSize), white);
        const float half = DotSize / 2f;
        using var rim = SKShader.CreateRadialGradient(
            new SKPoint(DotAt + half, half),
            half,
            [SKColors.White, SKColors.White, SKColors.White.WithAlpha(215), SKColors.White.WithAlpha(128), SKColors.White.WithAlpha(40), SKColors.White.WithAlpha(0)],
            [0, 0.55f, 0.6625f, 0.775f, 0.8875f, 1],
            SKShaderTileMode.Clamp);
        using var dot = new SKPaint { IsAntialias = true, Shader = rim };
        canvas.DrawCircle(DotAt + half, half, half, dot);
    }

    /// <summary>
    /// JARVIS's core: the halo added, then the solid core over it; dimmed while the mark shows. It is the active core's, so
    /// it shows as much as the core is active and is gone at idle, where the feeding heart is the core.
    /// </summary>
    private static void DrawCore(SKCanvas canvas, in Frame frame, in OrbLook look)
    {
        Projection centre = frame.Project(0, 0, 0, false);
        float radius = (float)(1.2 * frame.Scale * frame.Focal / centre.Depth);
        double light = (1 - (look.Morph * 0.85)) * frame.Light * Math.Clamp(look.Core, 0, 1);
        if (light <= 0.001)
        {
            return;
        }

        using var core = new SKPaint { IsAntialias = true, BlendMode = SKBlendMode.Plus, Color = Lit(CoreLight, 0.25 * light) };
        canvas.DrawCircle(centre.Point, radius * 2.2f, core);
        core.BlendMode = SKBlendMode.SrcOver;
        core.Color = Lit(CoreLight, light);
        canvas.DrawCircle(centre.Point, radius, core);
    }

    /// <summary>
    /// Moves the orb's motion on to this frame: a jitter-to-start clip turns the orb by its stored tumble, the active core
    /// turns on at its steady pace, and the body places the core's points from the stored step.
    /// </summary>
    /// <returns>Whether this frame plays a jitter-to-start clip, whose stored draws knock the orb.</returns>
    private bool Play(double seconds, in OrbPose pose)
    {
        bool tumbling = pose.Edge >= 0 && _graph.Edges[pose.Edge].Clip == OrbClip.JitterToStart;
        if (tumbling)
        {
            if (!_tumbling)
            {
                _spin.CopyTo(_spinStart, 0);
            }

            Span<double> turned = stackalloc double[3];
            _opening.Tumble(pose.Variation, pose.ClipSeconds, turned);
            for (int axis = 0; axis < 3; axis++)
            {
                _spin[axis] = _spinStart[axis] + turned[axis];
            }
        }

        _tumbling = tumbling;
        double step = double.IsNaN(_lastSeconds) ? 0 : Math.Max(0, seconds - _lastSeconds);
        _lastSeconds = seconds;
        _motionSeconds += step;
        _turn += step * TurnPerSecond * pose.Pace;
        _body.Move(pose);
        _fogField.Take(_body.Displacement);
        if (pose.ShellEdge >= 0)
        {
            _motion.Shell.Evaluate(pose.ShellEdge, pose.ShellRoute, pose.Seconds, _shellDisplacement);
        }
        else
        {
            Array.Clear(_shellDisplacement);
        }

        _shellField.Take(_shellDisplacement);
        return tumbling;
    }

    /// <summary>
    /// A projected point moved by a Degraded jerk path's shove, which is in the orb's units as seen: points in the scene are
    /// the orb's units times the focal length over the camera's distance.
    /// </summary>
    private SKPoint Jerked(SKPoint point) => _slices.Shoved(point);

    /// <summary>
    /// The crust: each dot lit by the fixed light, its surface feature and the flow's feeding, dimmer and smaller on the far
    /// side, with the edge's glow (brighter on the day side, never gone on the night side); and what its faint links share,
    /// for the workers to build them (<see cref="GatherLinksPart"/>).
    /// </summary>
    private void ProjectCrust(in Frame frame, in OrbLook look, double amber)
    {
        ReadOnlySpan<double> crust = _crust.Points;
        ReadOnlySpan<double> land = _crust.Land;
        ReadOnlySpan<double> fed = _crust.Fed;
        ReadOnlySpan<double> dots = _crust.Size;
        ReadOnlySpan<double> brightness = _crust.Brightness;
        double size = (0.2 + (0.15 * look.Density)) * frame.Half / CameraZ * OrbCrust.Dot;
        double radius = OrbParticles.CrustRadius * frame.Scale;
        int shake = OrbParticles.SphereCount * 2;
        Turn turn = frame.CrustTurn;
        OrbAmber.Tint tint = OrbAmber.TintOf(Blue, amber);
        for (int index = 0; index < OrbParticles.CrustCount; index++)
        {
            Placed p = frame.Place(turn, crust, index, shake);
            _crustProjected[index] = p.Point;
            SKPoint shown = Jerked(p.Point);
            double front = ((p.Z / radius) + 1) / 2;
            double day = OrbCrust.Lit(p.X, p.Y, p.Z);
            double light = day * land[index] * (1 - (OrbCrust.DepthLight * 2 * (0.5 - front)));
            light = (light * (1 + (0.6 * fed[index]))) + (0.08 * fed[index]);
            _crustLight[index] = light;
            double dx = p.Point.X - frame.Centre.X;
            double dy = p.Point.Y - frame.Centre.Y;
            double edge = Math.Min(1, Math.Sqrt((dx * dx) + (dy * dy)) / (radius * frame.Focal / p.Depth));

            // The edge's glow is the edge's nearness to the 16th power: inside half the radius it is below a hundred-thousandth.
            double limb = edge < 0.5 ? 0 : Math.Pow(edge, OrbCrust.RimPower) * OrbCrust.Rim * (OrbCrust.RimNight + ((1 - OrbCrust.RimNight) * Math.Min(1, day)));
            double side = size * dots[index] * (1 - (OrbCrust.DepthSize / 2) + (OrbCrust.DepthSize * front));
            double alpha = ((OrbCrust.Surface * light) + limb) * brightness[index] * Math.Min(1, side * side) * frame.Light;
            _crustTransforms[index] = Square(shown.X, shown.Y, side, DotSize);
            _crustColors[index] = tint.At(index, alpha);
        }

        _linkGather = new LinkGather((0.03 + (0.06 * look.Density)) * OrbCrust.Links * frame.Light, (float)frame.LineWidth, tint);
    }

    /// <summary>
    /// One worker's part of the crust's faint links (<see cref="BuildShared"/>): its own run of links, each lit by its two
    /// dots and cut at a Degraded jerk's slices, built into the frame's lines directly when one worker does it all, or held
    /// for the drawing thread to gather in order.
    /// </summary>
    /// <param name="part">The worker's part.</param>
    private void GatherLinksPart(int part)
    {
        WorkShare share = _shares[part];
        share.Links?.Clear();
        OrbStripBuilder lines = share.Links ?? (OrbStripBuilder)_lines;
        ReadOnlySpan<int> links = _particles.CrustLinks;
        int count = links.Length / 2;
        int step = (count + _shares.Length - 1) / _shares.Length;
        int first = Math.Min(count, part * step);
        int end = Math.Min(count, first + step);
        ref readonly LinkGather gather = ref _linkGather;
        for (int link = first; link < end; link++)
        {
            int from = links[2 * link];
            int to = links[(2 * link) + 1];
            if (from < 0 || to < 0)
            {
                continue;
            }

            // A link no brighter than one 8-bit step of light (most of the night side and the far side's) is not handed to Skia.
            SKColor color = gather.Tint.At(link, gather.Light * (_crustLight[from] + _crustLight[to]) / 2);
            if (color.Alpha > (EveryPlace ? 0 : 1))
            {
                lines.Add(_crustProjected[from], _crustProjected[to], gather.LineWidth, color, _slices);
            }
        }
    }

    /// <summary>
    /// The fog: each particle's ribbon, from its head back along its path, brightest at its head and fading behind, its width
    /// its own changing thickness, narrowing behind. It fades in as it leaves the core and dims in its last stretch, as it
    /// is taken into the crust; a break-away is a little brighter. The feeding heart is the same ribbons near the centre,
    /// wider and brighter as the core pushes, as much as the core is idle (the active core shows instead). The ribbons are
    /// as bright as the orb is dense, the same as idle's at idle's density. Sets what the workers' parts of the fog share;
    /// they build it (<see cref="BuildShared"/>).
    /// </summary>
    private void GatherFog(in Frame frame, in OrbLook look, double amber)
    {
        double heart = 1 - Math.Clamp(look.Core, 0, 1);
        double gain = FlowLight * (0.25 + (0.5 * look.Density)) / (0.25 + (0.5 * OrbLook.Idle.Density)) * frame.Light;
        double push = _fog.Drive();
        double heartReach = HeartReach * (0.85 + (0.15 * push));
        double halfWidth = RibbonHalfWidth * 2 * frame.Half;

        // The brightest a place is raised above its ribbon's light, by the heart at its centre and by the amber; and how far,
        // in the orb's units, a ribbon may pass from a place it leaves out: RibbonTolerance where the orb is nearest the camera.
        double brightest = (1 + (HeartBrighter * push * heart * push * heart)) * (1 + (OrbAmber.Brighter * amber));
        float tolerance = (float)(RibbonTolerance * (CameraZ - (OrbParticles.CrustRadius * frame.Scale)) / (frame.Scale * frame.Focal));
        var ribbon = new RibbonLook(halfWidth, brightest, amber, tolerance, !EveryPlace);
        _fogGather = new FogGather(frame, heartReach * heartReach, push * heart, gain, ribbon);
    }

    /// <summary>
    /// Builds the crust's links and the fog's ribbons, split across the workers (<see cref="SharedPart"/>), then gathers each
    /// worker's in its links' and particles' order: the same strips, in the same batches, as one thread's.
    /// </summary>
    private void BuildShared()
    {
        _workers.Run(_sharedPart);
        if (_workers.Count > 1)
        {
            foreach (WorkShare share in _shares)
            {
                _lines.Add(share.Links!);
                _ribbons.Add(share.Ribbons!);
            }
        }
    }

    /// <summary>One worker's part of the frame's shared work: its run of the crust's links, then its run of the fog.</summary>
    /// <param name="part">The worker's part.</param>
    private void SharedPart(int part)
    {
        GatherLinksPart(part);
        GatherFogPart(part);
    }

    /// <summary>
    /// One worker's part of the fog (<see cref="BuildShared"/>): its own run of particles, each particle's places and ribbon
    /// its own. Its ribbons are read, carried by the core and fog layer's rig, placed and built, each into the ribbons
    /// directly when one worker does it all, or held for the drawing thread to gather in order.
    /// </summary>
    /// <param name="part">The worker's part.</param>
    private void GatherFogPart(int part)
    {
        WorkShare share = _shares[part];
        share.Ribbons?.Clear();
        OrbStripBuilder ribbons = share.Ribbons ?? (OrbStripBuilder)_ribbons;

        // Each part's run of particles starts a whole number of vectors of places in, so no two parts' vectors overlap.
        int many = Vector<float>.Count;
        int step = ((((_fog.Count + _shares.Length) - 1) / _shares.Length) + many - 1) / many * many;
        int first = Math.Min(_fog.Count, part * step);
        int end = Math.Min(_fog.Count, first + step);
        if (first == end)
        {
            return;
        }

        for (int particle = first; particle < end; particle++)
        {
            int from = particle * OrbFog.Places;
            _fog.Trail(particle, _fogX.AsSpan(from, OrbFog.Places), _fogY.AsSpan(from, OrbFog.Places), _fogZ.AsSpan(from, OrbFog.Places), _fogWidth.AsSpan(from, OrbFog.Places), share.Window);
        }

        // The fog's routes: its strings carried by the core and fog layer's rig, a small offset on its control points.
        int start = first * OrbFog.Places;
        int places = (end - first) * OrbFog.Places;
        _fogField.Move(_fogX.AsSpan(start, places), _fogY.AsSpan(start, places), _fogZ.AsSpan(start, places), 1, share.Scratch);
        ref readonly FogGather gather = ref _fogGather;
        PlaceFog(gather.Frame, gather.Reach, gather.HeartPush, start, start + places);
        for (int particle = first; particle < end; particle++)
        {
            int from = particle * OrbFog.Places;
            double light = gather.Gain * OrbLook.Smooth(_fog.Age(particle) * OrbFlow.TickSeconds / 0.1)
                * (1 - (0.75 * OrbLook.Smooth((Math.Sqrt((_fogX[from] * _fogX[from]) + (_fogY[from] * _fogY[from]) + (_fogZ[from] * _fogZ[from])) - 22.5) / (OrbFlow.Taken - 22.5))))
                * (_fog.Stray(particle) ? StrayLight : 1);
            AddRibbon(ribbons, _slices, _fogPlaces, gather.Ribbon, from, _fog.Age(particle), _fog.Id(particle), light);
        }
    }

    /// <summary>
    /// Places every place of the fog's ribbons many at a time (<see cref="Vector{T}"/>), as <see cref="Frame.Place(in Turn, double, double, double, int)"/>
    /// places one: sized, shaken by the jitter (each ribbon as one), turned by the fog's turn and projected; with how far
    /// toward the viewer each is (0 at the back of the crust, 1 at its front) and how much of the feeding heart is there. A run
    /// of places from a whole number of vectors in, to its end, the last run's end rounded up to a whole vector.
    /// </summary>
    private void PlaceFog(in Frame frame, double reach, double heartPush, int first, int end)
    {
        SizeFog(frame, first, end);
        Turn turn = frame.FogTurn;
        var xx = new Vector<float>((float)turn[0]);
        var xy = new Vector<float>((float)turn[1]);
        var xz = new Vector<float>((float)turn[2]);
        var yx = new Vector<float>((float)turn[3]);
        var yy = new Vector<float>((float)turn[4]);
        var yz = new Vector<float>((float)turn[5]);
        var zx = new Vector<float>((float)turn[6]);
        var zy = new Vector<float>((float)turn[7]);
        var zz = new Vector<float>((float)turn[8]);

        var scale = new Vector<float>((float)frame.Scale);
        var focal = new Vector<float>((float)frame.Focal);
        var cameraZ = new Vector<float>((float)CameraZ);
        var centreX = new Vector<float>(frame.Centre.X);
        var centreY = new Vector<float>(frame.Centre.Y);
        var halfOverRadius = new Vector<float>((float)(0.5 / (OrbParticles.CrustRadius * frame.Scale)));
        var half = new Vector<float>(0.5f);
        var overReach = new Vector<float>((float)(1 / reach));
        var heart = new Vector<float>((float)heartPush);
        var three = new Vector<float>(3);
        for (int at = first; at < end; at += Vector<float>.Count)
        {
            var x = new Vector<float>(_fogPlaceX.AsSpan(at));
            var y = new Vector<float>(_fogPlaceY.AsSpan(at));
            var z = new Vector<float>(_fogZ.AsSpan(at)) * scale;
            Vector<float> tx = (xx * x) + (xy * y) + (xz * z);
            Vector<float> ty = (yx * x) + (yy * y) + (yz * z);
            Vector<float> tz = (zx * x) + (zy * y) + (zz * z);
            Vector<float> lens = focal / (cameraZ - tz);
            (centreX + (tx * lens)).CopyTo(_fogPlaceX.AsSpan(at));
            (centreY - (ty * lens)).CopyTo(_fogPlaceY.AsSpan(at));
            ((tz * halfOverRadius) + half).CopyTo(_fogFront.AsSpan(at));
            var ox = new Vector<float>(_fogX.AsSpan(at));
            var oy = new Vector<float>(_fogY.AsSpan(at));
            var oz = new Vector<float>(_fogZ.AsSpan(at));
            Vector<float> u = Vector.Min(Vector<float>.One, Vector.SquareRoot(((ox * ox) + (oy * oy) + (oz * oz)) * overReach));
            ((Vector<float>.One - (u * u * (three - u - u))) * heart).CopyTo(_fogNear.AsSpan(at));
        }
    }

    /// <summary>A run of the fog's places sized by the look, x and y shaken by the jitter, into the places they are turned from.</summary>
    private void SizeFog(in Frame frame, int first, int end)
    {
        float scale = (float)frame.Scale;
        for (int at = first; at < end; at++)
        {
            _fogPlaceX[at] = _fogX[at] * scale;
            _fogPlaceY[at] = _fogY[at] * scale;
        }

        if (frame.Shaking)
        {
            for (int at = first; at < end; at++)
            {
                int shaken = _fog.Id(at / OrbFog.Places) * 2;
                _fogPlaceX[at] += (float)frame.Shake(shaken);
                _fogPlaceY[at] += (float)frame.Shake(shaken + 1);
            }
        }
    }

    /// <summary>
    /// The active core, worked out only while it shows (once it has faded, only its rig moves, for the fog): its points and
    /// the coin, then JARVIS's solid core.
    /// </summary>
    /// <returns>Whether the active core showed.</returns>
    private bool DrawActive(SKCanvas canvas, SKPaint lines, SKPaint sprites, in Frame frame, in OrbPose pose, in ShapeView view)
    {
        OrbLook look = pose.Look;
        bool active = look.Core > 0.01 || look.Morph > 0.001;
        if (active)
        {
            // The figure turns by its coin's turns and its sway alone: neither the core's steady turn nor the jitter's tumble moves it.
            var figure = new FigurePlace(pose.Figure ?? _mark, pose.CoinTurns, pose.Sway);
            _body.Place(look.Morph, frame.CoreRotation, figure, pose.Previous, pose.Change);
            DrawCoreMode(canvas, sprites, frame, look, pose.Degraded.Amber, view, figure, pose.Previous, pose.Change);
            _shapeLines.Draw(canvas, lines);
        }

        DrawCore(canvas, frame, look);
        return active;
    }

    /// <summary>
    /// The crust's geographic shapes (<see cref="OrbCrustMap"/>): wrapped onto the shell, carried a little by the shell
    /// layer's rig, turned with the crust, lit by the fixed light and drawn as lines with the crust's links.
    /// </summary>
    private void DrawMap(in Frame frame, in ShapeView view, double amber)
    {
        Matrix4x4 turn = frame.CrustTurn.Matrix;
        var outline = new ShapePainter.Outline(frame.Light, (float)frame.LineWidth, amber, 0);
        for (int shape = 0; shape < _map.Shapes.Count; shape++)
        {
            ShapeObject map = _map.Shapes[shape];
            Matrix4x4 local = map.Placement.World(Quaternion.Identity) * Matrix4x4.CreateScale((float)frame.Scale);
            _painter.DrawCarried(map, local, turn, view, outline with { Index = shape }, _shellField, ShellWork);
        }
    }

    /// <summary>
    /// The core's activity, made of the same points: the nexus (the living core) and the figure, placed by the core rig inside
    /// the shell's turn and size. While the figure forms, a dark disc dims what is behind it, and the formed figure is drawn
    /// opaque over it; a logo's coin shows under it, and while one figure becomes the next, the one before's coin fades out
    /// as the next one's fades in. Degraded's jerk and amber move and colour the core's points as they do the shell's.
    /// </summary>
    private void DrawCoreMode(SKCanvas canvas, SKPaint sprites, in Frame frame, in OrbLook look, double amber, in ShapeView view, in FigurePlace figure, FigurePlace? before, double change)
    {
        double coin = OrbLook.Smooth((look.Morph - CoinFrom) / (1 - CoinFrom));
        double markSize = OrbBody.MarkSize * frame.Scale;
        double pointSize = 0.22 * frame.Focal / CameraZ * 1.4;
        ReadOnlySpan<double> core = _body.Core;
        ReadOnlySpan<double> morph = _body.CoreMorph;
        ReadOnlySpan<SKColor> lights = _body.FigureLight;
        int shake = (OrbParticles.SphereCount + OrbParticles.CrustCount) * 2;
        for (int index = 0; index < OrbParticles.CoreCount; index++)
        {
            Projection p = frame.Project(core, index, shake, spin: false);
            SKPoint point = Jerked(p.Point);
            double m = morph[index];
            double step = Math.Round(m * 16) / 16;
            double nexus = index < NexusCount ? 0.4 * look.Core : 0;
            double alpha = Math.Min(32, Math.Round(((nexus * (1 - step)) + (step * (1 - (0.75 * coin)))) * frame.Light * 32)) / 32;
            SKColor toward = m > 0 ? lights[index] : CoreLight;
            var own = new SKColor(
                (byte)Math.Round(CoreLight.Red + ((toward.Red - CoreLight.Red) * step)),
                (byte)Math.Round(CoreLight.Green + ((toward.Green - CoreLight.Green) * step)),
                (byte)Math.Round(CoreLight.Blue + ((toward.Blue - CoreLight.Blue) * step)));
            SKColor color = OrbAmber.Of(index, own, alpha, amber);
            bool formed = step > 0.9;
            _coreTransforms[index] = Square(point.X, point.Y, pointSize * (1 + (step * 0.25)));
            _coreAdded[index] = formed ? SKColors.Transparent : color;
            _coreOver[index] = formed ? color : SKColors.Transparent;
        }

        if (look.Morph > 0.01)
        {
            DrawScreen(canvas, frame, markSize, look.Morph);
        }

        // The coin, turned by its own turns alone at the core's place and breath, under the points gathering onto it.
        if (coin > 0.001)
        {
            if (before is { Figure.Coin: { } beforeCoin } was && change < 1)
            {
                DrawCoin(canvas, beforeCoin, was.Turns, frame, view, coin * (1 - change), amber);
            }

            if (figure.Figure.Coin is { } shown)
            {
                CoinPlaced = DrawCoin(canvas, shown, figure.Turns, frame, view, coin * change, amber);
            }
        }

        // The formed mark is drawn opaque (source-over), as the review draws its strands; on the way it is added light.
        DrawSprites(canvas, sprites, _coreRects, _coreTransforms, _coreAdded);
        sprites.BlendMode = SKBlendMode.SrcOver;
        DrawSprites(canvas, sprites, _coreRects, _coreTransforms, _coreOver);
        sprites.BlendMode = SKBlendMode.Plus;
    }

    /// <summary>Draws a coin turned by its turns alone at the core's place and breath, in its own sorting room.</summary>
    /// <returns>The coin's transform into the orb's units as seen.</returns>
    private Matrix4x4 DrawCoin(SKCanvas canvas, OrbCoin coin, double turns, in Frame frame, in ShapeView view, double light, double amber)
    {
        Matrix4x4 placed = Matrix4x4.CreateFromQuaternion(OrbCoin.Turn(turns)) * Matrix4x4.CreateScale((float)(OrbBody.MarkSize * frame.Scale)) * frame.CoreBreath;
        if (!_coinOrders.TryGetValue(coin, out OrbCoin.Order? order))
        {
            // Only the coins of the figures shown now are drawn: the rooms of those shown before are let go.
            if (_coinOrders.Count >= MostCoins)
            {
                _coinOrders.Clear();
            }

            order = coin.NewOrder();
            _coinOrders.Add(coin, order);
        }

        coin.Draw(canvas, _painter, order, placed, view, light * frame.Light, (float)frame.LineWidth, amber);
        return placed;
    }

    /// <summary>Draws one square sprite per transform, each in its colour (the white sprite modulated by it).</summary>
    private void DrawSprites(SKCanvas canvas, SKPaint sprites, SKRect[] rects, SKRotationScaleMatrix[] transforms, SKColor[] colors) =>
        canvas.DrawAtlas(_sprite, rects, transforms, colors, SKBlendMode.Modulate, new SKSamplingOptions(SKFilterMode.Linear), sprites);

    /// <summary>What a frame's fog ribbons share.</summary>
    /// <param name="HalfWidth">A ribbon's half-width, in scene points, before its own width, depth, taper and the heart.</param>
    /// <param name="Brightest">The most a place is raised above its ribbon's light, by the heart and the amber.</param>
    /// <param name="Amber">How amber Degraded turns the light.</param>
    /// <param name="Tolerance">How far, in the orb's units, a ribbon may pass from a place it leaves out.</param>
    /// <param name="LeaveOut">Whether what does not show is left out; if not, every place is drawn.</param>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    internal readonly record struct RibbonLook(double HalfWidth, double Brightest, double Amber, float Tolerance, bool LeaveOut)
    {
        /// <summary>Gets the ribbons' tint, as far as the amber has come in.</summary>
        internal OrbAmber.Tint Tint { get; } = OrbAmber.TintOf(Blue, Amber);
    }

    /// <summary>What every worker's part of a frame's fog shares, set before the parts run (<see cref="GatherFogPart"/>).</summary>
    /// <param name="Frame">The frame.</param>
    /// <param name="Reach">The feeding heart's reach, squared.</param>
    /// <param name="HeartPush">How hard the feeding heart pushes.</param>
    /// <param name="Gain">The ribbons' light before each one's own.</param>
    /// <param name="Ribbon">What the frame's ribbons share.</param>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct FogGather(Frame Frame, double Reach, double HeartPush, double Gain, RibbonLook Ribbon);

    /// <summary>What every worker's part of a frame's crust links shares, set before the parts run (<see cref="GatherLinksPart"/>).</summary>
    /// <param name="Light">The links' light before their dots'.</param>
    /// <param name="LineWidth">The links' width.</param>
    /// <param name="Tint">The links' tint, as far as Degraded's amber has come in.</param>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct LinkGather(double Light, float LineWidth, OrbAmber.Tint Tint);

    /// <summary>A projected point: its place in the scene and its depth from the camera.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct Projection(SKPoint Point, double Depth);

    /// <summary>A point of the planet placed for a frame: its place in the scene, its depth from the camera, and where it is once turned, in the orb's units.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct Placed(SKPoint Point, double Depth, double X, double Y, double Z);

    /// <summary>A point once turned, in the orb's units.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct Turned(double X, double Y, double Z);

    /// <summary>
    /// A turn of the planet for a frame, as one rotation: about the upright axis by its angle, then the axis's lean, then
    /// the jitter's tumble (three.js Euler XYZ), as the active core's points are tumbled.
    /// </summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly struct Turn
    {
        private readonly double _xx;
        private readonly double _xy;
        private readonly double _xz;
        private readonly double _yx;
        private readonly double _yy;
        private readonly double _yz;
        private readonly double _zx;
        private readonly double _zy;
        private readonly double _zz;

        internal Turn(double angle, ReadOnlySpan<double> spin)
        {
            (_xx, _yx, _zx) = Apply(1, 0, 0, angle, spin);
            (_xy, _yy, _zy) = Apply(0, 1, 0, angle, spin);
            (_xz, _yz, _zz) = Apply(0, 0, 1, angle, spin);
        }

        /// <summary>Gets the turn as a transform of points (row vectors).</summary>
        internal Matrix4x4 Matrix => new((float)_xx, (float)_yx, (float)_zx, 0, (float)_xy, (float)_yy, (float)_zy, 0, (float)_xz, (float)_yz, (float)_zz, 0, 0, 0, 0, 1);

        /// <summary>Gets one of the turn's nine numbers, row by row: x's from x, y and z, then y's, then z's.</summary>
        /// <param name="index">The number, 0 to 8.</param>
        internal double this[int index] => index switch
        {
            0 => _xx,
            1 => _xy,
            2 => _xz,
            3 => _yx,
            4 => _yy,
            5 => _yz,
            6 => _zx,
            7 => _zy,
            _ => _zz,
        };

        /// <summary>Turns a point.</summary>
        internal Turned Of(double x, double y, double z) =>
            new((_xx * x) + (_xy * y) + (_xz * z), (_yx * x) + (_yy * y) + (_yz * z), (_zx * x) + (_zy * y) + (_zz * z));

        private static Turned Apply(double x, double y, double z, double angle, ReadOnlySpan<double> spin)
        {
            (double sin, double cos) = Math.SinCos(angle);
            (x, z) = ((x * cos) + (z * sin), (-x * sin) + (z * cos));
            (sin, cos) = Math.SinCos(TiltZ);
            (x, y) = ((x * cos) - (y * sin), (x * sin) + (y * cos));
            (sin, cos) = Math.SinCos(TiltX);
            (y, z) = ((y * cos) - (z * sin), (y * sin) + (z * cos));
            (sin, cos) = Math.SinCos(spin[2]);
            (x, y) = ((x * cos) - (y * sin), (x * sin) + (y * cos));
            (sin, cos) = Math.SinCos(spin[1]);
            (x, z) = ((x * cos) + (z * sin), (-x * sin) + (z * cos));
            (sin, cos) = Math.SinCos(spin[0]);
            (y, z) = ((y * cos) - (z * sin), (y * sin) + (z * cos));
            return new Turned(x, y, z);
        }
    }

    /// <summary>
    /// One frame's projection: the slot's centre and half-width, the camera's focal length, the look's radius scale, the
    /// jitter's stored knock, flicker and shakes, the active core's turn and breath with the tumble (three.js Euler XYZ, a
    /// perspective camera at <see cref="CameraZ"/>), and the planet's turns, the crust's and the fog's, at the frame's time.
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

        internal Frame(OrbScene scene, SKRect slot, double width, in OrbLook look, OrbOpening.JitterDraws draws, int shakeFrom, double seconds)
        {
            CrustTurn = new Turn(2 * Math.PI * seconds / CrustTurnSeconds, scene._spin);
            FogTurn = new Turn(2 * Math.PI * seconds / FogTurnSeconds, scene._spin);
            _opening = scene._opening;
            _jitter = look.Jitter;
            _shakeFrom = shakeFrom;
            _z = Breath(scene._motionSeconds);
            (_sinX, _cosX) = Math.SinCos(scene._spin[0]);
            (_sinY, _cosY) = Math.SinCos(scene._spin[1] + scene._turn);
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

        /// <summary>Gets the active core's turn with the tumble, as <see cref="Project(double, double, double, bool)"/> turns a point, as a transform.</summary>
        internal Matrix4x4 CoreRotation =>
            new Matrix4x4((float)_cosZ, (float)_sinZ, 0, 0, (float)-_sinZ, (float)_cosZ, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1)
            * new Matrix4x4((float)_cosY, 0, (float)-_sinY, 0, 0, 1, 0, 0, (float)_sinY, 0, (float)_cosY, 0, 0, 0, 0, 1)
            * new Matrix4x4(1, 0, 0, 0, 0, (float)_cosX, (float)_sinX, 0, 0, (float)-_sinX, (float)_cosX, 0, 0, 0, 0, 1);

        /// <summary>Gets the active core's breath, as <see cref="Project(double, double, double, bool)"/> moves a point, as a transform.</summary>
        internal Matrix4x4 CoreBreath => Matrix4x4.CreateTranslation(0, 0, (float)_z);

        /// <summary>Gets the orb's light: its fade, flickered by the jitter.</summary>
        internal double Light { get; }

        /// <summary>Gets the crust's turn at the frame's time: once every <see cref="CrustTurnSeconds"/>.</summary>
        internal Turn CrustTurn { get; }

        /// <summary>Gets the fog's turn at the frame's time: once every <see cref="FogTurnSeconds"/>.</summary>
        internal Turn FogTurn { get; }

        /// <summary>Gets a value indicating whether the jitter shakes the points.</summary>
        internal bool Shaking => _jitter > 0;

        /// <summary>Gets a coordinate's stored shake under the jitter, in world units; zero without one.</summary>
        /// <param name="coordinate">The coordinate's own index among every shaken coordinate.</param>
        /// <returns>The shake.</returns>
        internal double Shake(int coordinate) => _jitter > 0 ? _opening.Shake(_shakeFrom + coordinate) * 4 * _jitter : 0;

        /// <summary>
        /// Projects one of a group of points into the scene: sized by the look, shaken by the jitter, and turned with the
        /// active core's turn only when asked (the active core's points are already turned, each in its own frame).
        /// </summary>
        /// <param name="points">The group's points, in the orb's units: x, y and z for each.</param>
        /// <param name="index">The point's index in its group.</param>
        /// <param name="shake">The group's first shaken coordinate among every shaken coordinate.</param>
        /// <param name="spin">Whether the point turns with the active core's turn and the tumble.</param>
        /// <returns>The projection.</returns>
        internal Projection Project(ReadOnlySpan<double> points, int index, int shake, bool spin)
        {
            int at = index * 3;
            int shaken = shake + (index * 2);
            return Project((points[at] * Scale) + Shake(shaken), (points[at + 1] * Scale) + Shake(shaken + 1), points[at + 2] * Scale, spin);
        }

        /// <summary>Projects a world point into the scene, turned by the active core's turn and the tumble when it spins, with its breath.</summary>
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

        /// <summary>
        /// Places one of a group of the planet's points (the crust's or a place on the fog's ribbons): sized by the look,
        /// shaken by the jitter, turned by the planet's turn, and projected, with no breath.
        /// </summary>
        /// <param name="turn">The turn: the crust's or the fog's.</param>
        /// <param name="points">The group's points, in the orb's units: x, y and z for each.</param>
        /// <param name="index">The point's index in its group.</param>
        /// <param name="shake">The group's first shaken coordinate among every shaken coordinate.</param>
        /// <returns>The placed point.</returns>
        internal Placed Place(in Turn turn, ReadOnlySpan<double> points, int index, int shake) =>
            Place(turn, points[index * 3], points[(index * 3) + 1], points[(index * 3) + 2], shake + (index * 2));

        /// <summary>Places a point of the planet, as <see cref="Place(in Turn, ReadOnlySpan{double}, int, int)"/>.</summary>
        /// <param name="turn">The turn: the crust's or the fog's.</param>
        /// <param name="x">The point's x, in the orb's units.</param>
        /// <param name="y">The point's y, up.</param>
        /// <param name="z">The point's z, toward the camera.</param>
        /// <param name="shaken">The point's first shaken coordinate.</param>
        /// <returns>The placed point.</returns>
        internal Placed Place(in Turn turn, double x, double y, double z, int shaken)
        {
            (double tx, double ty, double tz) = turn.Of((x * Scale) + Shake(shaken), (y * Scale) + Shake(shaken + 1), z * Scale);
            double depth = CameraZ - tz;
            return new Placed(new SKPoint((float)(Centre.X + (Focal * tx / depth)), (float)(Centre.Y - (Focal * ty / depth))), depth, tx, ty, tz);
        }
    }

    /// <summary>
    /// The fog's places for a frame, each particle's <see cref="OrbFog.Places"/> one after another: where each is (in the
    /// orb's units, before the fog's turn) and its width; where it shows in the scene; how far toward the viewer it is (0 at
    /// the back of the crust, 1 at its front); and how much of the feeding heart is there.
    /// </summary>
    /// <param name="X">The x of each place.</param>
    /// <param name="Y">The y of each place.</param>
    /// <param name="Z">The z of each place.</param>
    /// <param name="Widths">The ribbon's own width at each place.</param>
    /// <param name="PlaceX">Where each place shows in the scene: its x.</param>
    /// <param name="PlaceY">Its y.</param>
    /// <param name="Front">How far toward the viewer each place is.</param>
    /// <param name="Near">How much of the feeding heart is at each place.</param>
    internal sealed record FogPlaces(float[] X, float[] Y, float[] Z, float[] Widths, float[] PlaceX, float[] PlaceY, float[] Front, float[] Near);

    /// <summary>
    /// One worker's own room for its part of the frame's shared work, kept from frame to frame: the window its ribbons are
    /// read through, the scratch its places are carried in, and, when the work is split, the ribbons and crust links it
    /// builds for the drawing thread to gather.
    /// </summary>
    /// <param name="ribbons">Its ribbons, or <see langword="null"/> when one worker builds them straight into the frame's.</param>
    /// <param name="links">Its crust links, or <see langword="null"/> when one worker builds them straight into the frame's.</param>
    private sealed class WorkShare(OrbStrips? ribbons, OrbStrips? links)
    {
        internal float[] Window { get; } = new float[OrbFog.WindowLength];

        internal OrbRigField.Scratch Scratch { get; } = new();

        internal OrbStrips? Ribbons { get; } = ribbons;

        internal OrbStrips? Links { get; } = links;
    }
}
