// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using System.Text.Json;
using Denice.Desktop.Boot;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// The Adaptive AI Enterprise mark as a coin, read from its one file (aaie-coin.json) of shapes (<see cref="ShapeData"/>):
/// the mark split into its parts (Tim: "we need the logo really split up into it's parts to provide a 3D (think coin)
/// shape.  That way it can rotate."), each part's outline a symbol extruded into the coin's face, the icons raised above the
/// leaves, all standing on the coin's glass body, the enterprise circle. It turns about its upright axis by the boot
/// show's turns alone (<see cref="BootShow.CoinTurnsAt"/>), never by the core's steady turn or the jitter's tumble; the core's points gather onto its face and turn with it
/// (<see cref="OrbBody"/>). Its parts are drawn far to near each frame. Its units are the mark's half-width, y up.
/// </summary>
internal sealed class OrbCoin
{
    /// <summary>How far in front of the coin's centre its face lies, where the core's points gather, in its units.</summary>
    internal const float Face = 0.085f;

    private static readonly Lazy<OrbCoin> Embedded = new(Load);
    private readonly ShapeObject[] _parts;
    private readonly float[] _depths;
    private readonly int[] _order;

    private OrbCoin(ShapeObject[] parts)
    {
        _parts = parts;
        _depths = new float[parts.Length];
        _order = new int[parts.Length];
    }

    /// <summary>Gets the coin embedded in the app.</summary>
    internal static OrbCoin Aaie => Embedded.Value;

    /// <summary>Gets the coin's parts: its body first, then the mark's parts.</summary>
    internal IReadOnlyList<ShapeObject> Parts => _parts;

    /// <summary>Reads the coin from its embedded file.</summary>
    /// <returns>The coin.</returns>
    internal static OrbCoin Load()
    {
        using JsonDocument data = BootAssets.ReadJson(BootAssets.Coin);
        return Read(data.RootElement);
    }

    /// <summary>Reads a coin: its centre and half-width in the art's units, each colour's light, and its parts as shapes.</summary>
    /// <param name="coin">The coin's JSON object.</param>
    /// <returns>The coin.</returns>
    /// <exception cref="InvalidDataException">The file is not a coin.</exception>
    internal static OrbCoin Read(JsonElement coin)
    {
        float centre = (float)BootAssets.Number(coin, "centre");
        float half = (float)BootAssets.Number(coin, "half");
        if (!(half > 0) || !coin.TryGetProperty("light", out JsonElement light) || !coin.TryGetProperty("parts", out JsonElement parts) || parts.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("The coin file has no light or no parts.");
        }

        // The art's units, y down from its top left, to the coin's: its half-width, y up from its centre.
        var units = new SKMatrix(1 / half, 0, -centre / half, 0, -1 / half, centre / half, 0, 0, 1);
        return new OrbCoin([.. parts.EnumerateArray().Select(part => ShapeData.Read(part, units, Light(light, part)))]);
    }

    /// <summary>Gets the coin's turn about its upright axis, as a stored number of turns.</summary>
    /// <param name="turns">The turns.</param>
    /// <returns>The turn.</returns>
    internal static Quaternion Turn(double turns) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)(2 * Math.PI * turns));

    /// <summary>Draws the coin's parts far to near.</summary>
    /// <param name="canvas">The canvas, in scene coordinates.</param>
    /// <param name="painter">The painter.</param>
    /// <param name="coin">The coin's transform into the orb's units as seen: its size, its turn, the core's turn.</param>
    /// <param name="view">How the frame sees it.</param>
    /// <param name="light">How much of the coin shows, 0 to 1.</param>
    /// <param name="lineWidth">Its lines' half-width, in points.</param>
    /// <param name="jerk">A Degraded jerk, or <see langword="null"/>.</param>
    /// <param name="amber">How far Degraded has come in.</param>
    internal void Draw(SKCanvas canvas, ShapePainter painter, Matrix4x4 coin, in ShapeView view, double light, float lineWidth, OrbJerk? jerk, double amber)
    {
        ArgumentNullException.ThrowIfNull(painter);
        for (int part = 0; part < _parts.Length; part++)
        {
            _depths[part] = Vector3.Transform(_parts[part].Placement.Position, coin).Z;
            _order[part] = part;
        }

        Array.Sort(_depths, _order);
        foreach (int part in _order)
        {
            Matrix4x4 world = _parts[part].Placement.World(Quaternion.Identity) * coin;
            painter.Draw(canvas, _parts[part], world, view, light, lineWidth, jerk, amber, part);
        }
    }

    private static SKColor Light(JsonElement light, JsonElement part)
    {
        string colour = part.GetProperty("light").GetString() ?? string.Empty;
        if (!light.TryGetProperty(colour, out JsonElement rgb) || rgb.ValueKind != JsonValueKind.Array || rgb.GetArrayLength() != 3)
        {
            throw new InvalidDataException($"The coin's colour '{colour}' has no light.");
        }

        return new SKColor(rgb[0].GetByte(), rgb[1].GetByte(), rgb[2].GetByte());
    }
}
