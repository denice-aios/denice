// Copyright (c) Denice.ai. All rights reserved.

using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// The orb's GPU programs and the stored data they read. Each program is Skia's own shading language (SkSL) run as a
/// shader, which Skia builds for whichever GPU the window has (Metal, Direct3D, Vulkan or OpenGL) and also runs on a CPU
/// canvas. Stored data reaches a program as an image of 16-bit floats, four to a texel, read exactly as stored: no
/// colour conversion, no blending between texels. The image is made once from memory; Skia uploads it to the GPU on its
/// first draw and keeps it there, so each frame hands the program only its uniforms.
/// </summary>
internal static class OrbShaders
{
    /// <summary>The texels in each row of a data image.</summary>
    internal const int DataWidth = 256;

    /// <summary>
    /// SkSL that reads texel <c>k</c> of a data image bound as <c>uniform shader data</c>: <c>texel(k)</c>, and an index stored
    /// split across two numbers (high and low, each exact in 16 bits): <c>index(high, low)</c>.
    /// </summary>
    internal static readonly string Reading = $$"""
        uniform shader data;

        half4 texel(float k) {
            float row = floor(k / {{Number(DataWidth)}});
            return data.eval(float2(k - (row * {{Number(DataWidth)}}) + 0.5, row + 0.5));
        }

        float index(half high, half low) {
            return (float(high) * {{Number(Split)}}) + float(low);
        }
        """;

    // An index is stored as two numbers each under this, exact in 16-bit floats.
    private const int Split = 1024;

    /// <summary>Writes a number for SkSL: always with a decimal point, so it is a float, in the invariant culture.</summary>
    /// <param name="value">The number.</param>
    /// <returns>Its SkSL.</returns>
    internal static string Number(double value) => value.ToString("0.0###########", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Compiles an SkSL shader.</summary>
    /// <param name="source">The shader's SkSL.</param>
    /// <returns>The compiled effect.</returns>
    /// <exception cref="InvalidOperationException">Skia does not compile the shader.</exception>
    internal static SKRuntimeEffect Compile(string source)
    {
        SKRuntimeEffect effect = SKRuntimeEffect.CreateShader(source, out string? errors);
        return string.IsNullOrEmpty(errors) ? effect : throw new InvalidOperationException($"The orb's GPU program does not compile: {errors}");
    }

    /// <summary>Splits an index into its two stored numbers, as <c>index(high, low)</c> joins them.</summary>
    /// <param name="value">The index, under 1,048,576.</param>
    /// <param name="high">Its high number.</param>
    /// <param name="low">Its low number.</param>
    internal static void SplitIndex(int value, out float high, out float low)
    {
        high = Math.DivRem(value, Split, out int remainder);
        low = remainder;
    }

    /// <summary>Makes a data image from its texels, four 16-bit floats each, in rows of <see cref="DataWidth"/>.</summary>
    /// <param name="texels">The texels' numbers, four for each texel.</param>
    /// <returns>The image, read exactly as stored.</returns>
    internal static SKShader Data(ReadOnlySpan<float> texels)
    {
        int count = (texels.Length + 3) / 4;
        int rows = Math.Max(1, (count + DataWidth - 1) / DataWidth);
        var info = new SKImageInfo(DataWidth, rows, SKColorType.RgbaF16, SKAlphaType.Unpremul, null);
        byte[] pixels = new byte[info.BytesSize];
        for (int at = 0; at < texels.Length; at++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteHalfLittleEndian(pixels.AsSpan(at * sizeof(ushort)), (Half)texels[at]);
        }

        using SKImage image = SKImage.FromPixelCopy(info, pixels) ?? throw new InvalidOperationException("Cannot make the orb's data image.");
        return image.ToRawShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, new SKSamplingOptions(SKFilterMode.Nearest));
    }
}
