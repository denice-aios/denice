// Copyright (c) Denice.ai. All rights reserved.

using System.Text.Json;

namespace Denice.Desktop.Boot;

/// <summary>
/// The boot show's data files, embedded in this assembly, one file each: the AAIE mark's points (<see cref="Mark"/>), the
/// Inviting sound and its reduced-motion form (<see cref="InvitingSound"/>, <see cref="InvitingReducedSound"/>), rendered
/// from the approved design page by eng/boot-show/render-boot-data.mjs, the orb's stored motion (<see cref="OrbMotion"/>),
/// baked from the approved orb's math by Frames.OrbMotionBake, and the screen's layout numbers
/// (<see cref="LayoutNumbers"/>), whose one file is Denice.Engine/Screen/layout-data.json.
/// </summary>
internal static class BootAssets
{
    /// <summary>The AAIE mark's points.</summary>
    internal const string Mark = "aaie-mark.json";

    /// <summary>The Inviting sound: the jitter and the opening that follows it.</summary>
    internal const string InvitingSound = "inviting.wav";

    /// <summary>The Inviting sound's reduced-motion form: the opening's swell alone.</summary>
    internal const string InvitingReducedSound = "inviting-reduced.wav";

    /// <summary>The orb's stored motion: its rig, motion graph and boot channels, baked by OrbMotionBake.</summary>
    internal const string OrbMotion = "orb-motion.bin";

    /// <summary>The screen's layout numbers.</summary>
    internal const string LayoutNumbers = "layout-data.json";

    /// <summary>Reads an embedded boot file's bytes.</summary>
    /// <param name="name">The file's name, one of this class's names.</param>
    /// <returns>The file's bytes.</returns>
    /// <exception cref="InvalidOperationException">The file is not embedded.</exception>
    internal static byte[] Read(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        string resource = "Denice.Desktop.Boot." + name;
        using Stream stream = typeof(BootAssets).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Denice is missing its embedded boot file {resource}.");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }

    /// <summary>Parses an embedded boot JSON file.</summary>
    /// <param name="name">The file's name, one of this class's JSON names.</param>
    /// <returns>The parsed document, disposed by the caller.</returns>
    /// <exception cref="InvalidOperationException">The file is not embedded.</exception>
    /// <exception cref="JsonException">The file is not JSON.</exception>
    internal static JsonDocument ReadJson(string name) => JsonDocument.Parse(Read(name));

    /// <summary>Reads a required number of a boot JSON object.</summary>
    /// <param name="parent">The object.</param>
    /// <param name="property">The number's property name.</param>
    /// <returns>The number.</returns>
    /// <exception cref="InvalidDataException">The property is missing, not a number, or not finite.</exception>
    internal static double Number(JsonElement parent, string property)
    {
        if (parent.ValueKind != JsonValueKind.Object
            || !parent.TryGetProperty(property, out JsonElement value)
            || value.ValueKind != JsonValueKind.Number
            || !double.IsFinite(value.GetDouble()))
        {
            throw new InvalidDataException($"The boot data is missing its number '{property}'.");
        }

        return value.GetDouble();
    }
}
