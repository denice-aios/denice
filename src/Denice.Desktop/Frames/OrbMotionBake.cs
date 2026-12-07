// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// Bakes the orb's stored motion (<see cref="OrbMotion"/>) ahead of time from the approved orb's math, with fixed seeds, so
/// the app only plays it. Tim: "THis is now jsut playing not computeing any more as we do the math up front and just store
/// it." The keyframes are the approved drift's (<see cref="OrbDrift"/>) own poses, fitted to the rig's control points: the
/// start at 0 s, the mark at the mark's minimum hold's end, and the idle ring every <see cref="IdleSeconds"/> after the show's
/// end. Between them each clip's routes are drawn at random about the smooth path, and the boot clips' looks, jitter draws and
/// tumbles are sampled from the approved boot show (<see cref="BootShow.LookAt"/>) and orb at 60 Hz. The embedded file is
/// this bake's output; a test holds the two together.
/// </summary>
internal static class OrbMotionBake
{
    /// <summary>
    /// The length of each idle clip, in seconds: 10 frames, the idle ring's keyframes 10 frames apart (Tim: "BETWEEN each of
    /// those 10 frames, there would be 10 rountes (randomly drawn)"; "KeyFrames every 10 frames").
    /// </summary>
    internal const double IdleSeconds = (double)IdleFrames / OrbOpening.FramesPerSecond;

    /// <summary>The frames of each idle clip: every idle route is 10 frames long.</summary>
    internal const int IdleFrames = 10;

    /// <summary>The idle ring's keyframes.</summary>
    internal const int IdleKeys = 10;

    /// <summary>The shortest mark loop, in frames.</summary>
    internal const int LoopFramesMin = 10;

    /// <summary>The longest mark loop, in frames.</summary>
    internal const int LoopFramesMax = 30;

    private const int StartKey = 0;
    private const int MarkKey = 1;
    private const int FirstIdleKey = 2;
    private const int LeadInRoutes = 4;
    private const int LoopRoutes = 8;
    private const int JitterRoutes = 4;
    private const int IdleRoutes = 10;
    private const int JitterFrames = 24;
    private const int ShakeCount = 4096;
    private const double RouteSpread = 0.35;
    private const double RouteFloor = 0.25;
    private const double TumbleSettle = 1.5;
    private const uint RouteSeed = 17;
    private const uint JitterSeed = 7;

    /// <summary>Bakes the stored motion.</summary>
    /// <returns>The motion.</returns>
    internal static OrbMotion Bake()
    {
        OrbParticles particles = OrbParticles.Create();
        float[] controlRest = ControlRest();
        OrbSkin skin = OrbSkin.Bind(particles.Rest, controlRest);
        double[][] poses = Keyframes(particles, skin, controlRest.Length);
        double[][] tangents = Tangents(poses);
        var random = new SeededRandom(RouteSeed);
        var edges = new List<OrbEdge>();
        var seconds = new List<float>();
        var mids = new List<float>();
        var midTangents = new List<float>();
        void AddEdge(OrbClip clip, int from, int to, int routes, Func<double> length)
        {
            edges.Add(new OrbEdge(clip, from, to, seconds.Count, routes));
            for (int route = 0; route < routes; route++)
            {
                double clipSeconds = length();
                seconds.Add((float)clipSeconds);
                AddRoute(random, poses[from], tangents[from], poses[to], tangents[to], clipSeconds, mids, midTangents);
            }
        }

        AddEdge(OrbClip.LeadIn, StartKey, MarkKey, LeadInRoutes, () => BootShow.JitterFrom);
        AddEdge(OrbClip.Loop, MarkKey, MarkKey, LoopRoutes, () => (LoopFramesMin + Math.Floor(random.Next() * (LoopFramesMax - LoopFramesMin + 1))) / OrbOpening.FramesPerSecond);
        AddEdge(OrbClip.JitterToStart, MarkKey, FirstIdleKey, JitterRoutes, () => BootShow.End - BootShow.JitterFrom);
        for (int key = 0; key < IdleKeys; key++)
        {
            AddEdge(OrbClip.Idle, FirstIdleKey + key, FirstIdleKey + ((key + 1) % IdleKeys), IdleRoutes, () => IdleSeconds);
        }

        OrbRig rig = OrbRig.Create(controlRest, Flatten(poses), Flatten(tangents), [.. edges], [.. seconds], [.. mids], [.. midTangents]);
        return OrbMotion.Create(rig, Opening());
    }

    /// <summary>The control points at rest: the centre, 12 on an inner shell and 35 on an outer one (fibonacci shells).</summary>
    private static float[] ControlRest()
    {
        var points = new List<float> { 0, 0, 0 };
        Shell(points, 12, 10);
        Shell(points, 35, 20);
        return [.. points];
    }

    private static void Shell(List<float> points, int count, double radius)
    {
        for (int index = 0; index < count; index++)
        {
            double y = 1 - ((index + 0.5) / count * 2);
            double ring = Math.Sqrt(1 - (y * y));
            double theta = index * 2.399963;
            points.Add((float)(Math.Cos(theta) * ring * radius));
            points.Add((float)(y * radius));
            points.Add((float)(Math.Sin(theta) * ring * radius));
        }
    }

    /// <summary>Runs the approved drift and fits the control points to it at each keyframe's time.</summary>
    private static double[][] Keyframes(OrbParticles particles, OrbSkin skin, int pose)
    {
        var times = new List<double> { 0, BootShow.JitterFrom };
        for (int key = 0; key < IdleKeys; key++)
        {
            times.Add(BootShow.End + (key * IdleSeconds));
        }

        var poses = new double[times.Count][];
        OrbDrift drift = OrbDrift.Start(particles);
        ReadOnlySpan<double> rest = particles.Rest;
        var moved = new double[rest.Length];
        int frame = 0;
        for (int key = 0; key < times.Count; key++)
        {
            int keyFrame = (int)Math.Round(times[key] * OrbOpening.FramesPerSecond);
            while (frame < keyFrame)
            {
                frame++;
                drift.Step((double)frame / OrbOpening.FramesPerSecond);
            }

            ReadOnlySpan<double> positions = drift.Positions;
            for (int at = 0; at < moved.Length; at++)
            {
                moved[at] = positions[at] - rest[at];
            }

            poses[key] = new double[pose];
            skin.Fit(moved, poses[key]);
        }

        return poses;
    }

    /// <summary>
    /// Each keyframe's one tangent: still at the start; through the mark from the start toward the idle ring; around the
    /// ring, from the keyframe before to the one after (Catmull-Rom).
    /// </summary>
    private static double[][] Tangents(double[][] poses)
    {
        var tangents = new double[poses.Length][];
        int pose = poses[0].Length;
        tangents[StartKey] = new double[pose];
        tangents[MarkKey] = Slope(poses[StartKey], poses[FirstIdleKey], BootShow.End);
        for (int key = 0; key < IdleKeys; key++)
        {
            double[] before = poses[FirstIdleKey + ((key + IdleKeys - 1) % IdleKeys)];
            double[] after = poses[FirstIdleKey + ((key + 1) % IdleKeys)];
            tangents[FirstIdleKey + key] = Slope(before, after, 2 * IdleSeconds);
        }

        return tangents;
    }

    private static double[] Slope(double[] from, double[] to, double seconds) =>
        from.Select((value, at) => (to[at] - value) / seconds).ToArray();

    /// <summary>One route: the smooth path's mid point and tangent, each moved by a random draw about its size.</summary>
    private static void AddRoute(SeededRandom random, double[] from, double[] fromTangent, double[] to, double[] toTangent, double seconds, List<float> mids, List<float> midTangents)
    {
        for (int point = 0; point < from.Length; point += 3)
        {
            double travel = 0;
            for (int axis = 0; axis < 3; axis++)
            {
                travel += Math.Pow(to[point + axis] - from[point + axis], 2);
            }

            double spread = (RouteSpread * Math.Sqrt(travel)) + RouteFloor;
            for (int axis = 0; axis < 3; axis++)
            {
                int at = point + axis;
                double mid = ((from[at] + to[at]) / 2) + ((fromTangent[at] - toTangent[at]) * seconds / 8);
                double midTangent = (1.5 * (to[at] - from[at]) / seconds) - ((fromTangent[at] + toTangent[at]) / 4);
                mids.Add((float)(mid + (random.NextCentered() * 2 * spread)));
                midTangents.Add((float)(midTangent + (random.NextCentered() * 2 * spread / seconds)));
            }
        }
    }

    /// <summary>The boot clips' looks, and each Jitter-to-start route's jitter draws and tumble, at 60 Hz.</summary>
    private static OrbOpening Opening()
    {
        double jitterSeconds = BootShow.End - BootShow.JitterFrom;
        var looks = new float[OrbOpening.BootClips * 2][];
        foreach (bool reduced in new[] { false, true })
        {
            int motion = reduced ? 1 : 0;
            looks[((int)OrbClip.LeadIn * 2) + motion] = Looks(t => BootShow.LookAt(t, reduced), BootShow.JitterFrom - (1.0 / OrbOpening.FramesPerSecond));
            looks[((int)OrbClip.Loop * 2) + motion] = Looks(_ => BootShow.HoldLook(reduced), 0);
            looks[((int)OrbClip.JitterToStart * 2) + motion] = Looks(t => BootShow.LookAt(BootShow.JitterFrom + t, reduced), jitterSeconds);
        }

        var random = new SeededRandom(JitterSeed);
        var shakes = new float[ShakeCount];
        for (int at = 0; at < shakes.Length; at++)
        {
            shakes[at] = (float)random.NextCentered();
        }

        var jitter = new float[JitterRoutes][];
        var spin = new float[JitterRoutes][];
        for (int route = 0; route < JitterRoutes; route++)
        {
            jitter[route] = new float[JitterFrames * OrbOpening.JitterChannels];
            for (int at = 0; at < jitter[route].Length; at += OrbOpening.JitterChannels)
            {
                jitter[route][at] = (float)random.Next();
                for (int channel = 1; channel < OrbOpening.JitterChannels; channel++)
                {
                    jitter[route][at + channel] = (float)random.NextCentered();
                }
            }

            spin[route] = Tumble(route * 0.37, jitterSeconds);
        }

        return OrbOpening.Create(looks, jitter, spin, shakes);
    }

    private static float[] Looks(Func<double, OrbLook> look, double seconds)
    {
        int frames = (int)Math.Round(seconds * OrbOpening.FramesPerSecond) + 1;
        var track = new float[frames * OrbOpening.LookChannels];
        for (int frame = 0; frame < frames; frame++)
        {
            OrbLook at = look((double)frame / OrbOpening.FramesPerSecond);
            int index = frame * OrbOpening.LookChannels;
            track[index] = (float)at.Radius;
            track[index + 1] = (float)at.Density;
            track[index + 2] = (float)at.Filaments;
            track[index + 3] = (float)at.Core;
            track[index + 4] = (float)at.Morph;
            track[index + 5] = (float)at.Jitter;
            track[index + 6] = (float)at.Fade;
        }

        return track;
    }

    /// <summary>
    /// The tumble the jitter starts (JARVIS's transition: energy 1, x .985 a frame), its phase moved by the route, settled to
    /// rest over the clip's last second so the clip ends on its keyframe.
    /// </summary>
    private static float[] Tumble(double phase, double seconds)
    {
        int frames = (int)Math.Round(seconds * OrbOpening.FramesPerSecond) + 1;
        var track = new float[frames * OrbOpening.SpinChannels];
        double energy = 1;
        double x = 0;
        double y = 0;
        double z = 0;
        for (int frame = 1; frame < frames; frame++)
        {
            double t = phase + BootShow.JitterFrom + ((double)frame / OrbOpening.FramesPerSecond);
            double settle = 1 - OrbLook.Smooth((((double)frame / OrbOpening.FramesPerSecond) - TumbleSettle) / (seconds - TumbleSettle));
            energy *= 0.985;
            if (energy > 0.05)
            {
                x += energy * settle * 0.012 * Math.Sin(t * 1.7);
                y += energy * settle * 0.015;
                z += energy * settle * 0.008 * Math.Cos(t * 1.3);
            }

            track[frame * 3] = (float)x;
            track[(frame * 3) + 1] = (float)y;
            track[(frame * 3) + 2] = (float)z;
        }

        return track;
    }

    private static float[] Flatten(double[][] rows) => rows.SelectMany(row => row.Select(value => (float)value)).ToArray();
}
