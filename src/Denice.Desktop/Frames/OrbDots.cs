// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// The crust's dots, lit on the GPU. The CPU only places each dot for the frame (its turned, projected centre, moved by
/// Degraded's jerk, and its size) and hands Skia one square for it; each square's texture coordinates name the dot and
/// the corner. A program on the GPU (<see cref="OrbShaders"/>) does everything else, for each pixel of each dot, from the
/// crust's stored data uploaded once (<see cref="OrbCrust"/>: each dot's direction, distance from the centre, surface
/// feature, brightness, size and whether it turns amber) and the frame's uniforms: the round dot's crisp edge; the fixed
/// light's day and night sides; its surface feature; the far side dimmer; the edge's glow; the flow's feeding where the
/// fog's lanes land (<see cref="OrbLandings"/>); and Degraded's amber. The dots add their light as the orb's points do.
/// Every dot's square goes to Skia in one call: 5,200 dots take 20,800 vertices, which 16-bit indexes reach.
/// </summary>
internal sealed class OrbDots : IDisposable
{
    private const int Corners = 4;
    private const int DotTexels = 2;

    // The dot's light, as the CPU drew it (OrbScene's crust), for the pixel at its coordinates.
    private static readonly string Source = $$"""
        {{OrbShaders.Reading}}
        uniform float3x3 turn;
        uniform float4 view;
        uniform float4 sizes;
        layout(color) uniform half4 colour;
        layout(color) uniform half4 amber;

        {{OrbCrust.LitFunction}}
        {{OrbLandings.Function}}

        // The round dot's rim: full light out to 0.55 of its radius, then down to none at its edge.
        float rim(float d) {
            if (d < 0.55) {
                return 1;
            }

            if (d < 0.6625) {
                return mix(1, 0.8431, (d - 0.55) / 0.1125);
            }

            if (d < 0.775) {
                return mix(0.8431, 0.502, (d - 0.6625) / 0.1125);
            }

            if (d < 0.8875) {
                return mix(0.502, 0.1569, (d - 0.775) / 0.1125);
            }

            return d < 1 ? mix(0.1569, 0, (d - 0.8875) / 0.1125) : 0;
        }

        half4 main(float2 at) {
            float which = floor(at.x / 4);
            float d = length(float2(at.x - (which * 4) - 1, at.y));
            float shape = rim(d);
            if (shape <= 0) {
                return half4(0);
            }

            half4 own = texel(which * {{OrbShaders.Number(DotTexels)}});
            half4 more = texel((which * {{OrbShaders.Number(DotTexels)}}) + 1);
            float3 direction = float3(own.xyz);
            float3 p = turn * (direction * float(more.w) * sizes.x);
            float front = ((p.z / sizes.y) + 1) / 2;
            float day = lit(p);
            float light = day * float(own.w) * (1 - ({{OrbShaders.Number(OrbCrust.DepthLight * 2)}} * (0.5 - front)));
            float feed = fed(direction);
            light = (light * (1 + (0.6 * feed))) + (0.08 * feed);
            float edge = min(1, length(p.xy) / sizes.y);
            float limb = pow(edge, {{OrbShaders.Number(OrbCrust.RimPower)}}) * {{OrbShaders.Number(OrbCrust.Rim)}} * ({{OrbShaders.Number(OrbCrust.RimNight)}} + ({{OrbShaders.Number(1 - OrbCrust.RimNight)}} * min(1, day)));
            float side = sizes.z * float(more.y) * (1 - {{OrbShaders.Number(OrbCrust.DepthSize / 2)}} + ({{OrbShaders.Number(OrbCrust.DepthSize)}} * front));
            float alpha = (({{OrbShaders.Number(OrbCrust.Surface)}} * light) + limb) * float(more.x) * min(1, side * side) * sizes.w;
            half turned = more.z > 0.5 ? half(landing.w) : 0;
            half shown = half(clamp(alpha * (1 + ({{OrbShaders.Number(OrbAmber.Brighter)}} * turned)), 0, 1)) * half(shape);
            return half4(mix(colour.rgb, amber.rgb, turned) * shown, shown);
        }
        """;

    private static readonly Lazy<SKRuntimeEffect> Effect = new(() => OrbShaders.Compile(Source));

    private readonly SKShader _data;
    private readonly SKPoint3 _landingAt;
    private readonly SKPoint[] _positions = new SKPoint[OrbParticles.CrustCount * Corners];
    private readonly SKPoint[] _coordinates = new SKPoint[OrbParticles.CrustCount * Corners];
    private readonly ushort[] _indices = new ushort[OrbParticles.CrustCount * 6];

    private OrbDots(OrbCrust crust, OrbFog fog)
    {
        float[] dots = Texels(crust);
        OrbLandings.Sorted landings = OrbLandings.Sort(fog, dots.Length / 4);
        _landingAt = landings.At;
        _data = OrbShaders.Data([.. dots, .. landings.Texels]);
        for (int dot = 0; dot < OrbParticles.CrustCount; dot++)
        {
            for (int corner = 0; corner < Corners; corner++)
            {
                // x names the dot and runs across it (0..2 from its left), y runs down it (-1..1).
                _coordinates[(dot * Corners) + corner] = new SKPoint((dot * 4) + ((corner & 1) * 2), (corner & 2) - 1);
            }
        }

        ReadOnlySpan<int> quad = [0, 1, 2, 1, 3, 2];
        for (int dot = 0; dot < OrbParticles.CrustCount; dot++)
        {
            for (int at = 0; at < quad.Length; at++)
            {
                _indices[(dot * quad.Length) + at] = (ushort)((dot * Corners) + quad[at]);
            }
        }
    }

    /// <summary>Gets the vertices a frame hands Skia: four for each dot.</summary>
    internal static int Vertices => OrbParticles.CrustCount * Corners;

    /// <inheritdoc />
    public void Dispose() => _data.Dispose();

    /// <summary>Creates the crust's dots, their stored data made ready for the GPU.</summary>
    /// <param name="crust">The crust's dots and their stored data.</param>
    /// <param name="fog">The fog's lanes, whose landings feed the crust.</param>
    /// <returns>The dots.</returns>
    internal static OrbDots Create(OrbCrust crust, OrbFog fog)
    {
        ArgumentNullException.ThrowIfNull(crust);
        ArgumentNullException.ThrowIfNull(fog);
        return new OrbDots(crust, fog);
    }

    /// <summary>Places a dot for the frame: its centre in the scene and its side.</summary>
    /// <param name="dot">The dot.</param>
    /// <param name="centre">Its centre, in scene coordinates.</param>
    /// <param name="side">Its side, in scene coordinates.</param>
    internal void Place(int dot, SKPoint centre, float side)
    {
        float half = side / 2;
        int at = dot * Corners;
        _positions[at] = new SKPoint(centre.X - half, centre.Y - half);
        _positions[at + 1] = new SKPoint(centre.X + half, centre.Y - half);
        _positions[at + 2] = new SKPoint(centre.X - half, centre.Y + half);
        _positions[at + 3] = new SKPoint(centre.X + half, centre.Y + half);
    }

    /// <summary>Draws the placed dots, adding their light.</summary>
    /// <param name="canvas">The destination canvas, in scene coordinates.</param>
    /// <param name="frame">The frame's uniforms.</param>
    internal void Draw(SKCanvas canvas, in DotFrame frame)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        using var uniforms = new SKRuntimeEffectUniforms(Effect.Value)
        {
            ["turn"] = frame.Turn,
            ["view"] = new[] { frame.Centre.X, frame.Centre.Y, (float)frame.Focal, (float)frame.CameraZ },
            ["sizes"] = new[] { (float)frame.Scale, (float)frame.Radius, (float)frame.DotSize, (float)frame.Light },
            ["colour"] = frame.Colour,
            ["amber"] = OrbAmber.Amber,
            ["landingAt"] = _landingAt,
            ["landing"] = new[] { (float)frame.RingFrame, (float)frame.Between, (float)frame.BetweenPerFrame, (float)frame.Amber },
        };
        using var children = new SKRuntimeEffectChildren(Effect.Value) { ["data"] = _data };
        using SKShader shader = Effect.Value.ToShader(uniforms, children);
        using var paint = new SKPaint { BlendMode = SKBlendMode.Plus, Shader = shader };
        canvas.DrawVertices(SKVertexMode.Triangles, _positions, _coordinates, null, _indices, paint);
    }

    /// <summary>Each dot's two texels: its direction and surface feature; its brightness, size, amber turn and distance.</summary>
    private static float[] Texels(OrbCrust crust)
    {
        float[] texels = new float[OrbParticles.CrustCount * DotTexels * 4];
        ReadOnlySpan<double> directions = crust.Directions;
        ReadOnlySpan<double> points = crust.Points;
        for (int dot = 0; dot < OrbParticles.CrustCount; dot++)
        {
            int at = dot * DotTexels * 4;
            int p = dot * 3;
            texels[at] = (float)directions[p];
            texels[at + 1] = (float)directions[p + 1];
            texels[at + 2] = (float)directions[p + 2];
            texels[at + 3] = (float)crust.Land[dot];
            texels[at + 4] = (float)crust.Brightness[dot];
            texels[at + 5] = (float)crust.Size[dot];
            texels[at + 6] = OrbAmber.Turns(dot) ? 1 : 0;
            texels[at + 7] = (float)Math.Sqrt((points[p] * points[p]) + (points[p + 1] * points[p + 1]) + (points[p + 2] * points[p + 2]));
        }

        return texels;
    }

    /// <summary>The frame's uniforms for the dots.</summary>
    /// <param name="Turn">The crust's turn, column by column (where x, y and z go).</param>
    /// <param name="Centre">The orb's centre in the scene.</param>
    /// <param name="Focal">The camera's focal length.</param>
    /// <param name="CameraZ">The camera's distance from the orb's centre.</param>
    /// <param name="Scale">The look's radius.</param>
    /// <param name="Radius">The crust's radius at that scale.</param>
    /// <param name="DotSize">A dot's size before its own size and depth.</param>
    /// <param name="Light">The orb's light.</param>
    /// <param name="Colour">The dots' colour.</param>
    /// <param name="Amber">How far Degraded has turned the dots that turn amber.</param>
    /// <param name="RingFrame">The frame clock's time in frames, within the fog's ring.</param>
    /// <param name="Between">How far the fog has turned ahead of the crust now, in radians within one turn.</param>
    /// <param name="BetweenPerFrame">How far the fog turns ahead of the crust a frame, in radians.</param>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    internal readonly record struct DotFrame(
        float[] Turn,
        SKPoint Centre,
        double Focal,
        double CameraZ,
        double Scale,
        double Radius,
        double DotSize,
        double Light,
        SKColor Colour,
        double Amber,
        double RingFrame,
        double Between,
        double BetweenPerFrame);
}
