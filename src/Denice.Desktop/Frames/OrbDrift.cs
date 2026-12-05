// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// The approved orb's drift (denice-orb.js, from JARVIS's orb.ts at idle speed), stepped once a frame: each particle pushed
/// by its phase, pulled inside idle's radius and held inside the fitted radius. Only the bake runs it
/// (<see cref="OrbMotionBake"/>), to take the keyframes from the approved orb's own motion; the app plays what it stored.
/// </summary>
internal sealed class OrbDrift
{
    private const double Speed = 0.05;
    private readonly double[] _position;
    private readonly double[] _velocity;
    private readonly double[] _phase;

    private OrbDrift(OrbParticles particles)
    {
        _position = particles.Rest.ToArray();
        _velocity = new double[_position.Length];
        _phase = particles.Phase.ToArray();
    }

    /// <summary>Gets the particles' positions: x, y and z for each, in the orb's units.</summary>
    internal ReadOnlySpan<double> Positions => _position;

    /// <summary>Starts the drift from the particles' starting ball, at rest.</summary>
    /// <param name="particles">The orb's particles.</param>
    /// <returns>The drift.</returns>
    internal static OrbDrift Start(OrbParticles particles)
    {
        ArgumentNullException.ThrowIfNull(particles);
        return new OrbDrift(particles);
    }

    /// <summary>Moves the particles one frame at a time of the drift.</summary>
    /// <param name="t">The frame's time in seconds.</param>
    internal void Step(double t)
    {
        double maxRadius = Math.Min(OrbScene.SphereMax, ((OrbScene.CameraZ - OrbScene.Breath(t)) * OrbScene.FitSine) - OrbScene.Margin);
        for (int index = 0; index < _phase.Length; index++)
        {
            int at = index * 3;
            double x = _position[at];
            double y = _position[at + 1];
            double z = _position[at + 2];
            double phase = _phase[index];
            _velocity[at] += Math.Sin((t * 0.05) + phase) * 0.001 * Speed;
            _velocity[at + 1] += Math.Cos((t * 0.06) + (phase * 1.3)) * 0.001 * Speed;
            _velocity[at + 2] += Math.Sin((t * 0.055) + (phase * 0.7)) * 0.001 * Speed;
            _velocity[at] += Math.Sin((t * 0.02) + (phase * 2.1) + (y * 0.1)) * 0.0008 * Speed;
            _velocity[at + 1] += Math.Cos((t * 0.025) + (phase * 1.7) + (z * 0.1)) * 0.0008 * Speed;
            _velocity[at + 2] += Math.Sin((t * 0.022) + (phase * 0.9) + (x * 0.1)) * 0.0008 * Speed;
            double length = Math.Sqrt((x * x) + (y * y) + (z * z));
            double distance = length > 0 ? length : 0.01;
            double pull = (Math.Max(0, distance - OrbScene.IdleRadius) * 0.002) + (0.001 * Speed);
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
}
