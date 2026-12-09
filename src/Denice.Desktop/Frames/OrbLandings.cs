// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// Where the fog's lanes (<see cref="OrbFog"/>) are taken in by the crust, sorted for the GPU so the crust's program
/// (<see cref="OrbDots"/>) brightens each dot by the landings near it (<see cref="OrbCrust"/>'s feeding) without the CPU
/// touching a landing. The fog and the crust turn about the same axis at different speeds, so a landing stays at its
/// height (latitude about that axis) and only its longitude slides between their two turns: the landings are sorted into
/// bands of latitude and, in each band, cells of longitude about <see cref="OrbCrust.FeedAngle"/> wide. For a dot, the
/// program looks through the bands beside its own and, in each, the cells its longitude has slid across over the last
/// <see cref="OrbFlow.LandingSeconds"/>; each lane's landing, a ring apart for each particle along it, feeds the dot as
/// <see cref="OrbCrust"/> always fed it. Its data are texels of the program's data image from an offset: one per band
/// (its first cell, its cells, its narrowest cosine), one per cell (its first landing, its landings), one per landing
/// (the lane's direction before the fog's turn, and the frame of the ring it lands at).
/// </summary>
internal static class OrbLandings
{
    /// <summary>The most cells of a band the program looks through.</summary>
    internal const int MostCells = 10;

    /// <summary>The most landings a cell may hold.</summary>
    internal const int MostInCell = 24;

    private static readonly int Bands = (int)Math.Ceiling(Math.PI / OrbCrust.FeedAngle);

    /// <summary>
    /// Gets the SkSL function <c>fed(c)</c>: how much the landings feed a dot at a direction c of the crust's own, 0..1. It
    /// reads the data image through <see cref="OrbShaders.Reading"/> and needs the uniforms <c>landingAt</c> (the band,
    /// cell and landing texels' first texels) and <c>landing</c> (the frame of the ring, the fog's angle ahead of the
    /// crust now, its change a frame, and one more number the caller uses).
    /// </summary>
    internal static string Function { get; } = $$"""
        uniform float3 landingAt;
        uniform float4 landing;

        float fed(float3 c) {
            const float pi = 3.14159265;
            float lat = asin(clamp(c.y, -1, 1));
            float lon = atan(c.z, c.x) + landing.y + min(0, -landing.z * {{OrbShaders.Number(LandingFrames)}});
            float span = abs(landing.z) * {{OrbShaders.Number(LandingFrames)}};
            float home = floor((lat + (pi / 2)) / {{OrbShaders.Number(OrbCrust.FeedAngle)}});
            float sum = 0;
            for (int near = -1; near <= 1; near++) {
                float band = home + float(near);
                if (band < 0 || band >= {{OrbShaders.Number(Bands)}}) {
                    continue;
                }

                half4 bandTexel = texel(landingAt.x + band);
                float cells = float(bandTexel.z);
                float reach = {{OrbShaders.Number(OrbCrust.FeedAngle)}} / max(float(bandTexel.w), 0.05);
                float first = floor((lon - reach + pi) / (2 * pi) * cells);
                float last = floor((lon + span + reach + pi) / (2 * pi) * cells);
                float looked = min(cells, last - first + 1);
                float cellsAt = landingAt.y + index(bandTexel.x, bandTexel.y);
                for (int k = 0; k < {{MostCells}}; k++) {
                    if (float(k) >= looked) {
                        break;
                    }

                    half4 cell = texel(cellsAt + mod(first + float(k), cells));
                    float landingsAt = landingAt.z + index(cell.x, cell.y);
                    for (int e = 0; e < {{MostInCell}}; e++) {
                        if (float(e) >= float(cell.z)) {
                            break;
                        }

                        half4 lane = texel(landingsAt + float(e));
                        float age = mod(landing.x - float(lane.w), {{OrbShaders.Number(OrbFog.Ring)}});
                        for (int ring = 0; ring < 2; ring++) {
                            float a = age + float(ring * {{OrbFog.Ring}});
                            if (a < {{OrbShaders.Number(LandingFrames)}}) {
                                float turned = landing.y - (landing.z * a);
                                float s = sin(turned);
                                float co = cos(turned);
                                float facing = dot(c, float3((lane.x * co) + (lane.z * s), lane.y, (-lane.x * s) + (lane.z * co)));
                                if (facing > {{OrbShaders.Number(OrbCrust.FeedReach)}}) {
                                    sum += (facing - {{OrbShaders.Number(OrbCrust.FeedReach)}}) * {{OrbShaders.Number(OrbCrust.FeedGain / (1 - OrbCrust.FeedReach))}} * exp(-a / {{OrbShaders.Number(OrbCrust.FeedSeconds * OrbOpening.FramesPerSecond)}});
                                }
                            }
                        }
                    }
                }
            }

            return min(sum, 1);
        }
        """;

    private static double LandingFrames => OrbFlow.LandingSeconds * OrbOpening.FramesPerSecond;

    /// <summary>Gets the landings' texels for the data image, from a texel offset, and where each part starts.</summary>
    /// <param name="fog">The fog's lanes.</param>
    /// <param name="offset">The texel the landings' texels start at.</param>
    /// <returns>The texels and their parts' first texels.</returns>
    /// <exception cref="InvalidDataException">A cell would hold more landings than the program looks through.</exception>
    internal static Sorted Sort(OrbFog fog, int offset)
    {
        ArgumentNullException.ThrowIfNull(fog);
        int[] firstCell = new int[Bands + 1];
        for (int band = 0; band < Bands; band++)
        {
            firstCell[band + 1] = firstCell[band] + CellsIn(band);
        }

        int cells = firstCell[Bands];
        ReadOnlySpan<float> directions = fog.Landings;
        int[] cellOf = new int[fog.Lanes];
        int[] count = new int[cells];
        for (int lane = 0; lane < fog.Lanes; lane++)
        {
            int band = BandOf(directions[(lane * 3) + 1]);
            double lon = Math.Atan2(directions[(lane * 3) + 2], directions[lane * 3]);
            int cell = Math.Clamp((int)Math.Floor((lon + Math.PI) / (2 * Math.PI) * CellsIn(band)), 0, CellsIn(band) - 1);
            cellOf[lane] = firstCell[band] + cell;
            count[cellOf[lane]]++;
        }

        if (count.Max() > MostInCell)
        {
            throw new InvalidDataException($"A cell of the crust's landings holds {count.Max()}, more than its program reads.");
        }

        int[] firstLanding = new int[cells + 1];
        for (int cell = 0; cell < cells; cell++)
        {
            firstLanding[cell + 1] = firstLanding[cell] + count[cell];
        }

        float[] texels = new float[(Bands + cells + fog.Lanes) * 4];
        for (int band = 0; band < Bands; band++)
        {
            OrbShaders.SplitIndex(firstCell[band], out texels[band * 4], out texels[(band * 4) + 1]);
            texels[(band * 4) + 2] = CellsIn(band);
            texels[(band * 4) + 3] = (float)Math.Cos(Math.Max(Math.Abs(Latitude(band)), Math.Abs(Latitude(band + 1))));
        }

        for (int cell = 0; cell < cells; cell++)
        {
            int t = (Bands + cell) * 4;
            OrbShaders.SplitIndex(firstLanding[cell], out texels[t], out texels[t + 1]);
            texels[t + 2] = count[cell];
        }

        int[] filled = new int[cells];
        for (int lane = 0; lane < fog.Lanes; lane++)
        {
            int t = (Bands + cells + firstLanding[cellOf[lane]] + filled[cellOf[lane]]++) * 4;
            texels[t] = directions[lane * 3];
            texels[t + 1] = directions[(lane * 3) + 1];
            texels[t + 2] = directions[(lane * 3) + 2];
            texels[t + 3] = fog.LandsAt(lane);
        }

        return new Sorted(texels, new SkiaSharp.SKPoint3(offset, offset + Bands, offset + Bands + cells));
    }

    private static double Latitude(int band) => (-Math.PI / 2) + (band * OrbCrust.FeedAngle);

    private static int BandOf(double y) => Math.Clamp((int)Math.Floor((Math.Asin(Math.Clamp(y, -1, 1)) + (Math.PI / 2)) / OrbCrust.FeedAngle), 0, Bands - 1);

    /// <summary>A band's cells of longitude: about <see cref="OrbCrust.FeedAngle"/> wide at its middle, at least one.</summary>
    private static int CellsIn(int band) =>
        Math.Max(1, (int)Math.Ceiling(2 * Math.PI * Math.Cos((Latitude(band) + Latitude(band + 1)) / 2) / OrbCrust.FeedAngle));

    /// <summary>The landings sorted for the data image.</summary>
    /// <param name="Texels">The texels' numbers, four for each texel.</param>
    /// <param name="At">The band, cell and landing texels' first texels: the program's <c>landingAt</c>.</param>
    internal sealed record Sorted(float[] Texels, SkiaSharp.SKPoint3 At);
}
