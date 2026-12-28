// Copyright (c) Denice.ai. All rights reserved.

using System.Numerics;
using System.Text.Json;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// Reads objects (<see cref="ShapeObject"/>) from their data, so a new shape is a new entry and never new code:
/// <c>{"name": ..., "base": {...}, "depth": {"kind": "extrude", "amount": 0.1}, "at": [x, y, z], "size": 1, "facing":
/// "space", "moves": "turns", "material": {"kind": "solid", "opacity": 0.9}}</c> with its colour given by the caller.
/// Depth, placement, facing and moves may be left out: no depth, at the centre, its own size, turning in space, still.
/// </summary>
internal static class ShapeData
{
    /// <summary>Reads one object.</summary>
    /// <param name="data">The object's JSON.</param>
    /// <param name="units">The transform from its SVG data's units to its base's, y up.</param>
    /// <param name="color">Its colour.</param>
    /// <returns>The object.</returns>
    /// <exception cref="InvalidDataException">The data is not an object of the shape model.</exception>
    internal static ShapeObject Read(JsonElement data, SKMatrix units, SKColor color) => Read(data, units, color, Quaternion.Identity);

    /// <summary>Reads one object turned about its owner's centre: its place turned, and its facing turned with it.</summary>
    /// <param name="data">The object's JSON.</param>
    /// <param name="units">The transform from its SVG data's units to its base's, y up.</param>
    /// <param name="color">Its colour.</param>
    /// <param name="turn">The turn.</param>
    /// <returns>The object.</returns>
    /// <exception cref="InvalidDataException">The data is not an object of the shape model.</exception>
    internal static ShapeObject Read(JsonElement data, SKMatrix units, SKColor color, Quaternion turn)
    {
        try
        {
            string name = data.GetProperty("name").GetString() ?? string.Empty;
            ShapeDepth depth = data.TryGetProperty("depth", out JsonElement d) ? Depth(d) : ShapeDepth.None;
            JsonElement m = data.GetProperty("material");
            var material = new ShapeMaterial(Enum.Parse<ShapeMaterialKind>(m.GetProperty("kind").GetString() ?? string.Empty, ignoreCase: true), color, m.GetProperty("opacity").GetDouble());
            Vector3 at = data.TryGetProperty("at", out JsonElement a) ? new Vector3(a[0].GetSingle(), a[1].GetSingle(), a[2].GetSingle()) : Vector3.Zero;
            float size = data.TryGetProperty("size", out JsonElement s) ? s.GetSingle() : 1;
            ShapeFacing facing = data.TryGetProperty("facing", out JsonElement f) ? Enum.Parse<ShapeFacing>(f.GetString() ?? string.Empty, ignoreCase: true) : ShapeFacing.Space;
            ShapeMoves moves = data.TryGetProperty("moves", out JsonElement v) ? Enum.Parse<ShapeMoves>(v.GetString() ?? string.Empty, ignoreCase: true) : ShapeMoves.None;
            JsonElement shapeBase = data.GetProperty("base");
            return new ShapeObject(name, ShapeBase.FromData(shapeBase, units), depth, material, new ShapePlacement(Vector3.Transform(at, turn), turn, size), facing, moves);
        }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException or IndexOutOfRangeException)
        {
            throw new InvalidDataException("An object's data is not of the shape model.", exception);
        }
    }

    private static ShapeDepth Depth(JsonElement data)
    {
        var kind = Enum.Parse<ShapeDepthKind>(data.GetProperty("kind").GetString() ?? string.Empty, ignoreCase: true);
        float amount = data.TryGetProperty("amount", out JsonElement a) ? a.GetSingle() : 0;
        float narrow = data.TryGetProperty("narrow", out JsonElement n) ? n.GetSingle() : 1;
        int steps = data.TryGetProperty("steps", out JsonElement s) ? s.GetInt32() : 24;
        Vector3[]? path = data.TryGetProperty("path", out JsonElement p)
            ? [.. Enumerable.Range(0, p.GetArrayLength() / 3).Select(at => new Vector3(p[at * 3].GetSingle(), p[(at * 3) + 1].GetSingle(), p[(at * 3) + 2].GetSingle()))]
            : null;
        return new ShapeDepth(kind, amount, narrow, steps, path);
    }
}
