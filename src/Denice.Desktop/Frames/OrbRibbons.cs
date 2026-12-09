// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// The fog's ribbons for a frame, built from its stored lanes (<see cref="OrbFog"/>): each live particle's ribbon, from
/// its head back along its path, brightest at its head and fading behind, its width its own changing thickness, narrowing
/// behind. It fades in as it leaves the core and dims in its last stretch, as it is taken into the crust; a break-away is
/// a little brighter. The feeding heart is the same ribbons near the centre, wider and brighter as the core pushes, as
/// much as the core is idle. Each ribbon has <see cref="Places"/> places, evenly along the flow's trail of 36 frames. The
/// places are read from the lanes into flat arrays, then turned, projected, widened and lit all at once, several places to
/// each instruction (<see cref="Vector{T}"/>); the GPU feathers and colours them (<see cref="OrbLines"/>). Used by one
/// thread at a time.
/// </summary>
internal sealed class OrbRibbons
{
    /// <summary>Each ribbon's places, head to tail.</summary>
    internal const int Places = 23;

    // Each ribbon's light (many fine currents' 0.9 of the flow's 0.5), a break-away's more, and its half-width, 0.9 of a
    // pixel on the design's orb, which is 560 CSS pixels wide on Tim's screen.
    private const double FlowLight = 0.5 * 0.9;
    private const double StrayLight = 1.25;
    private const double HalfWidth = 0.9 / 560;

    // The feeding heart: the ribbons within 6 of the centre (more as the core pushes) grow wider and brighter.
    private const double HeartReach = 6;
    private const float HeartWider = 1.4f;
    private const float HeartBrighter = 0.4f;

    private const double Step = (OrbFlow.Trail - 1.0) / (Places - 1);

    private readonly OrbFog _fog;
    private readonly int[] _lane;
    private readonly bool[] _amber;
    private readonly float[] _x;
    private readonly float[] _y;
    private readonly float[] _z;
    private readonly float[] _thickness;
    private readonly float[] _particleLight;
    private readonly float[] _fade;
    private readonly float[] _taper;
    private readonly float[] _shakeX;
    private readonly float[] _shakeY;
    private readonly float[] _sceneX;
    private readonly float[] _sceneY;
    private readonly float[] _width;
    private readonly float[] _light;
    private int _count;
    private bool _shaken;

    private OrbRibbons(OrbFog fog)
    {
        _fog = fog;
        int capacity = fog.Lanes * (1 + (fog.Frames.ToArray().Max() / OrbFog.Ring));
        int size = ((capacity * Places) + Vector<float>.Count - 1) / Vector<float>.Count * Vector<float>.Count;
        _lane = new int[capacity];
        _amber = new bool[capacity];
        _x = new float[size];
        _y = new float[size];
        _z = new float[size];
        _thickness = new float[size];
        _particleLight = new float[size];
        _fade = new float[size];
        _taper = new float[size];
        _shakeX = new float[size];
        _shakeY = new float[size];
        _sceneX = new float[size];
        _sceneY = new float[size];
        _width = new float[size];
        _light = new float[size];
        for (int at = 0; at < capacity * Places; at++)
        {
            double along = (double)(at % Places) / (Places - 1);
            _fade[at] = (float)Math.Pow(1 - along, 1.4);
            _taper[at] = (float)(1 - (0.5 * along));
        }
    }

    /// <summary>Gets the most ribbons a frame builds: each lane's particles at once.</summary>
    internal int Capacity => _lane.Length;

    /// <summary>Creates room for the fog's ribbons.</summary>
    /// <param name="fog">The fog's lanes.</param>
    /// <returns>The ribbons, none built.</returns>
    internal static OrbRibbons Create(OrbFog fog)
    {
        ArgumentNullException.ThrowIfNull(fog);
        return new OrbRibbons(fog);
    }

    /// <summary>
    /// Builds the frame's ribbons: every live particle's places read from its lane, then turned, projected, widened and
    /// lit, and moved by Degraded's jerk.
    /// </summary>
    /// <param name="view">The frame's view of the fog.</param>
    /// <param name="shake">Each lane's shake under the jitter, in the orb's units, x and y for each; empty without one.</param>
    /// <param name="jerk">Moves a placed point by Degraded's jerk, or <see langword="null"/> when none jerks.</param>
    internal void Build(in RibbonView view, ReadOnlySpan<float> shake, Func<SKPoint, SKPoint>? jerk)
    {
        Read(view.Frame, view.Light);
        Shake(shake);
        Project(view);
        if (jerk is not null)
        {
            for (int at = 0; at < _count * Places; at++)
            {
                SKPoint moved = jerk(new SKPoint(_sceneX[at], _sceneY[at]));
                _sceneX[at] = moved.X;
                _sceneY[at] = moved.Y;
            }
        }
    }

    /// <summary>Hands the built ribbons to the strips that draw them.</summary>
    /// <param name="strips">The strips, made with <see cref="Places"/> places each.</param>
    internal void AddTo(OrbLines strips)
    {
        ArgumentNullException.ThrowIfNull(strips);
        int places = _count * Places;
        strips.Add(_sceneX.AsSpan(0, places), _sceneY.AsSpan(0, places), _width.AsSpan(0, places), _light.AsSpan(0, places), _amber.AsSpan(0, _count));
    }

    /// <summary>Reads each live particle's places from its lane, and its own light from its head.</summary>
    private void Read(double now, double gain)
    {
        _count = 0;
        ReadOnlySpan<int> trips = _fog.Frames;
        for (int lane = 0; lane < _fog.Lanes; lane++)
        {
            for (long born = _fog.LastBorn(lane, now); now - born < trips[lane] && _count < _lane.Length; born -= OrbFog.Ring)
            {
                int at = _count * Places;
                double age = now - born;
                bool stray = _fog.Ribbon(lane, born, age, Step, new OrbFog.RibbonSpans(_x.AsSpan(at, Places), _y.AsSpan(at, Places), _z.AsSpan(at, Places), _thickness.AsSpan(at, Places)));
                double radius = Math.Sqrt((_x[at] * _x[at]) + (_y[at] * _y[at]) + (_z[at] * _z[at]));
                double light = gain * OrbLook.Smooth(age / OrbOpening.FramesPerSecond / 0.1)
                    * (1 - (0.75 * OrbLook.Smooth((radius - 22.5) / (OrbFlow.Taken - 22.5))))
                    * (stray ? StrayLight : 1);
                _particleLight.AsSpan(at, Places).Fill((float)light);
                _amber[_count] = OrbAmber.Turns(lane);
                _lane[_count++] = lane;
            }
        }
    }

    /// <summary>Each place's shake under the jitter: its lane's.</summary>
    private void Shake(ReadOnlySpan<float> shake)
    {
        if (shake.IsEmpty)
        {
            if (_shaken)
            {
                Array.Clear(_shakeX);
                Array.Clear(_shakeY);
                _shaken = false;
            }

            return;
        }

        for (int ribbon = 0; ribbon < _count; ribbon++)
        {
            int lane = _lane[ribbon];
            _shakeX.AsSpan(ribbon * Places, Places).Fill(shake[lane * 2]);
            _shakeY.AsSpan(ribbon * Places, Places).Fill(shake[(lane * 2) + 1]);
        }

        _shaken = true;
    }

    /// <summary>Turns, projects, widens and lights every place, as many at once as the CPU's vectors hold.</summary>
    private void Project(in RibbonView view)
    {
        ReadOnlySpan<float> turn = view.Turn;
        var xx = new Vector<float>(turn[0]);
        var yx = new Vector<float>(turn[1]);
        var zx = new Vector<float>(turn[2]);
        var xy = new Vector<float>(turn[3]);
        var yy = new Vector<float>(turn[4]);
        var zy = new Vector<float>(turn[5]);
        var xz = new Vector<float>(turn[6]);
        var yz = new Vector<float>(turn[7]);
        var zz = new Vector<float>(turn[8]);
        var scale = new Vector<float>((float)view.Scale);
        var centreX = new Vector<float>(view.Centre.X);
        var centreY = new Vector<float>(view.Centre.Y);
        var focal = new Vector<float>((float)view.Focal);
        var cameraZ = new Vector<float>((float)view.CameraZ);
        var outward = new Vector<float>((float)(0.5 / view.Radius));
        var reach = new Vector<float>((float)(1 / Math.Pow(HeartReach * (0.85 + (0.15 * view.Push)), 2)));
        var heart = new Vector<float>((float)(view.Push * view.Heart));
        var halfWidth = new Vector<float>((float)(HalfWidth * 2 * view.Half));
        var half = new Vector<float>(0.5f);
        int count = _count * Places;
        for (int at = 0; at < count; at += Vector<float>.Count)
        {
            var x = new Vector<float>(_x, at);
            var y = new Vector<float>(_y, at);
            var z = new Vector<float>(_z, at);
            Vector<float> sx = (x * scale) + new Vector<float>(_shakeX, at);
            Vector<float> sy = (y * scale) + new Vector<float>(_shakeY, at);
            Vector<float> sz = z * scale;
            Vector<float> tx = (xx * sx) + (xy * sy) + (xz * sz);
            Vector<float> ty = (yx * sx) + (yy * sy) + (yz * sz);
            Vector<float> tz = (zx * sx) + (zy * sy) + (zz * sz);
            Vector<float> projected = focal / (cameraZ - tz);
            (centreX + (tx * projected)).CopyTo(_sceneX, at);
            (centreY - (ty * projected)).CopyTo(_sceneY, at);
            Vector<float> front = (tz * outward) + half;

            // The heart's nearness: 1 at the centre, easing to 0 at its reach and beyond.
            Vector<float> q = Vector.SquareRoot(Vector.Min(((x * x) + (y * y) + (z * z)) * reach, Vector<float>.One));
            Vector<float> near = (Vector<float>.One - (q * q * (new Vector<float>(3) - (q + q)))) * heart;
            (halfWidth * new Vector<float>(_thickness, at) * (new Vector<float>(0.65f) + (front * half)) * new Vector<float>(_taper, at) * (Vector<float>.One + (near * HeartWider))).CopyTo(_width, at);
            (new Vector<float>(_particleLight, at) * new Vector<float>(_fade, at) * (half + (front * half)) * (Vector<float>.One + (near * near * HeartBrighter))).CopyTo(_light, at);
        }
    }

    /// <summary>
    /// A frame's view of the fog: the fog's turn (column by column), the look's radius scale, the orb's centre, the
    /// camera's focal length and distance, the crust's radius at the scale, half the orb's drawn width, how hard the core
    /// pushes, how idle the core is (the heart's share), the fog's light, and the frame clock's time in frames.
    /// </summary>
    /// <param name="Turn">The fog's turn, column by column: where x, y and z go.</param>
    /// <param name="Scale">The look's radius.</param>
    /// <param name="Centre">The orb's centre in the scene.</param>
    /// <param name="Focal">The camera's focal length.</param>
    /// <param name="CameraZ">The camera's distance from the orb's centre.</param>
    /// <param name="Radius">The crust's radius at the scale.</param>
    /// <param name="Half">Half the orb's drawn width.</param>
    /// <param name="Push">How hard the core pushes, about 1.</param>
    /// <param name="Heart">How idle the core is, 0..1: the feeding heart's share.</param>
    /// <param name="Light">The ribbons' light at their brightest.</param>
    /// <param name="Frame">The frame clock's time, in frames.</param>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    internal readonly record struct RibbonView(
        float[] Turn,
        double Scale,
        SKPoint Centre,
        double Focal,
        double CameraZ,
        double Radius,
        double Half,
        double Push,
        double Heart,
        double Light,
        double Frame)
    {
        /// <summary>Gets the ribbons' light for a look: as bright as the orb is dense, the same as idle's at idle's density.</summary>
        /// <param name="look">The look.</param>
        /// <param name="light">The orb's light.</param>
        /// <returns>The light.</returns>
        internal static double LightOf(in OrbLook look, double light) =>
            FlowLight * (0.25 + (0.5 * look.Density)) / (0.25 + (0.5 * OrbLook.Idle.Density)) * light;
    }
}
