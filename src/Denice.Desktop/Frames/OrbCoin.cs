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
/// (<see cref="OrbBody"/>). Its parts are drawn far to near each frame, sorted in the drawer's own room
/// (<see cref="Order"/>), so it holds nothing a frame changes. Each coin is read for one owner, which disposes it: the orb's
/// own mark's coin is its scene's, a figure's coin is its figure's (<see cref="OrbFigure"/>); the coin owns its parts and
/// their curves, and no part is shared with another coin. Its units are the mark's half-width, y up.
/// </summary>
internal sealed class OrbCoin : IDisposable
{
    /// <summary>How far in front of the coin's centre its face lies, where the core's points gather, in its units.</summary>
    internal const float Face = 0.085f;

    private readonly ShapeObject[] _parts;

    private OrbCoin(ShapeObject[] parts) => _parts = parts;

    /// <summary>Gets the coin's parts: its body first, then the mark's parts.</summary>
    internal IReadOnlyList<ShapeObject> Parts => _parts;

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (ShapeObject part in _parts)
        {
            part.Dispose();
        }
    }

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
    internal static OrbCoin Read(JsonElement coin) => Read(coin, back: null);

    /// <summary>
    /// Reads a coin with a second coin's mark on its back, for a logo that flips into a second logo: the first coin's body
    /// and parts, then the second's parts (its own body left out, the first's serving both) read again from its data, each
    /// turned half a turn about the upright axis, so they face out of the back and read the right way round once the coin
    /// has turned. Every part is read anew, so the coin owns all its parts and shares no base with another coin.
    /// </summary>
    /// <param name="front">The first coin's JSON object.</param>
    /// <param name="back">The JSON object of the coin whose mark goes on the back.</param>
    /// <returns>The coin with two faces.</returns>
    /// <exception cref="InvalidDataException">Either file is not a coin.</exception>
    internal static OrbCoin Flip(JsonElement front, JsonElement back) => Read(front, back);

    /// <summary>Gets the coin's turn about its upright axis, as a stored number of turns.</summary>
    /// <param name="turns">The turns.</param>
    /// <returns>The turn.</returns>
    internal static Quaternion Turn(double turns) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)(2 * Math.PI * turns));

    /// <summary>Creates the room one drawer of the coin sorts its parts in (<see cref="Draw"/>), kept from frame to frame.</summary>
    /// <returns>The room.</returns>
    internal Order NewOrder() => new(_parts.Length);

    /// <summary>Draws the coin's parts far to near.</summary>
    /// <param name="canvas">The canvas, in scene coordinates.</param>
    /// <param name="painter">The painter.</param>
    /// <param name="order">The drawer's own room its parts are sorted in (<see cref="NewOrder"/>).</param>
    /// <param name="coin">The coin's transform into the orb's units as seen: its size, its turn, the core's turn.</param>
    /// <param name="view">How the frame sees it.</param>
    /// <param name="light">How much of the coin shows, 0 to 1.</param>
    /// <param name="lineWidth">Its lines' half-width, in points.</param>
    /// <param name="amber">How far Degraded has come in.</param>
    internal void Draw(SKCanvas canvas, ShapePainter painter, Order order, Matrix4x4 coin, in ShapeView view, double light, float lineWidth, double amber)
    {
        ArgumentNullException.ThrowIfNull(painter);
        ArgumentNullException.ThrowIfNull(order);
        for (int part = 0; part < _parts.Length; part++)
        {
            order.Depths[part] = Vector3.Transform(_parts[part].Placement.Position, coin).Z;
            order.Parts[part] = part;
        }

        Array.Sort(order.Depths, order.Parts);
        foreach (int part in order.Parts)
        {
            Matrix4x4 world = _parts[part].Placement.World(Quaternion.Identity) * coin;
            painter.Draw(canvas, _parts[part], world, view, light, lineWidth, amber, part);
        }
    }

    // Reads a coin's parts, then, for a coin that flips, the back coin's parts but its body, turned half a turn.
    private static OrbCoin Read(JsonElement coin, JsonElement? back)
    {
        var read = new List<ShapeObject>();
        try
        {
            ReadParts(coin, Quaternion.Identity, skip: 0, read);
            if (back is { } second)
            {
                ReadParts(second, Turn(0.5), skip: 1, read);
            }

            var made = new OrbCoin([.. read]);
            read.Clear();
            return made;
        }
        finally
        {
            // A part that fails to read leaves the ones read before it to be released here.
            read.ForEach(part => part.Dispose());
        }
    }

    // Reads a coin's parts, from its centre and half-width in the art's units and each colour's light, turned about its centre.
    private static void ReadParts(JsonElement coin, Quaternion turn, int skip, List<ShapeObject> read)
    {
        float centre = (float)BootAssets.Number(coin, "centre");
        float half = (float)BootAssets.Number(coin, "half");
        if (!(half > 0) || !coin.TryGetProperty("light", out JsonElement light) || !coin.TryGetProperty("parts", out JsonElement parts) || parts.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("The coin file has no light or no parts.");
        }

        // The art's units, y down from its top left, to the coin's: its half-width, y up from its centre.
        var units = new SKMatrix(1 / half, 0, -centre / half, 0, -1 / half, centre / half, 0, 0, 1);
        foreach (JsonElement part in parts.EnumerateArray().Skip(skip))
        {
            read.Add(ShapeData.Read(part, units, Light(light, part), turn));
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

    /// <summary>
    /// The room one drawer of the coin sorts its parts in, far to near, kept from frame to frame: each drawer its own, so
    /// orbs drawn at once never sort in each other's.
    /// </summary>
    /// <param name="parts">The coin's parts.</param>
    internal sealed class Order(int parts)
    {
        /// <summary>Gets each part's depth this frame, sorted with <see cref="Parts"/>.</summary>
        internal float[] Depths { get; } = new float[parts];

        /// <summary>Gets the parts, far to near once sorted.</summary>
        internal int[] Parts { get; } = new int[parts];
    }
}
