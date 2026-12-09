// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>
/// A small bank of shared motions: <see cref="Count"/> curves over the frames or samples between two keyframes, from which
/// every stored route's own wander from its keyframes' path is made as a weighted sum. The keyframes themselves are stored
/// exactly and the curves are only between them, so every route still starts and ends on its keyframes. The curves are
/// the principal components of the baked routes' wanders (<see cref="Fit"/>), orthonormal, so a route's weights are its
/// wander's dot product with each curve and the bake keeps the most of each wander that so few curves can carry.
/// </summary>
internal sealed class OrbBasis
{
    private const int Sweeps = 64;

    private readonly float[] _curves;

    private OrbBasis(int length, float[] curves)
    {
        Length = length;
        _curves = curves;
    }

    /// <summary>Gets the frames or samples between two keyframes that each curve covers.</summary>
    internal int Length { get; }

    /// <summary>Gets the shared curves.</summary>
    internal int Count => _curves.Length / Length;

    /// <summary>Gets the curves, one after another, each <see cref="Length"/> values.</summary>
    internal ReadOnlySpan<float> Curves => _curves;

    /// <summary>Creates a bank from its stored curves, checking that they line up.</summary>
    /// <param name="length">The values in each curve.</param>
    /// <param name="curves">The curves, one after another.</param>
    /// <returns>The bank.</returns>
    /// <exception cref="InvalidDataException">The curves do not line up.</exception>
    internal static OrbBasis Create(int length, float[] curves)
    {
        ArgumentNullException.ThrowIfNull(curves);
        return length > 0 && curves.Length > 0 && curves.Length % length == 0 && curves.Length / length <= length
            ? new OrbBasis(length, curves)
            : throw new InvalidDataException("The orb's shared motions do not line up.");
    }

    /// <summary>
    /// Fits the bank to the wanders it will carry: the <paramref name="count"/> curves along which they wander most (the
    /// top eigenvectors of their second moments), each signed so its largest value is positive.
    /// </summary>
    /// <param name="wanders">The wanders, one after another, each <paramref name="length"/> values.</param>
    /// <param name="length">The values in each wander.</param>
    /// <param name="count">The curves to keep.</param>
    /// <returns>The bank.</returns>
    internal static OrbBasis Fit(ReadOnlySpan<float> wanders, int length, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, length);
        var moments = new double[length * length];
        for (int row = 0; row + length <= wanders.Length; row += length)
        {
            for (int i = 0; i < length; i++)
            {
                double a = wanders[row + i];
                for (int j = 0; j < length; j++)
                {
                    moments[(i * length) + j] += a * wanders[row + j];
                }
            }
        }

        Eigens eigen = Eigen(moments, length);
        double[] values = eigen.Values;
        double[] vectors = eigen.Vectors;
        int[] order = [.. Enumerable.Range(0, length).OrderByDescending(at => values[at]).ThenBy(at => at)];
        var curves = new float[count * length];
        for (int curve = 0; curve < count; curve++)
        {
            int column = order[curve];
            int largest = 0;
            for (int i = 1; i < length; i++)
            {
                largest = Math.Abs(vectors[(i * length) + column]) > Math.Abs(vectors[(largest * length) + column]) ? i : largest;
            }

            double sign = vectors[(largest * length) + column] < 0 ? -1 : 1;
            for (int i = 0; i < length; i++)
            {
                curves[(curve * length) + i] = (float)(sign * vectors[(i * length) + column]);
            }
        }

        return new OrbBasis(length, curves);
    }

    /// <summary>Weighs a wander: its dot product with each curve, the weights that make it best.</summary>
    /// <param name="wander">The wander, <see cref="Length"/> values.</param>
    /// <param name="weights">Each curve's weight.</param>
    internal void Weigh(ReadOnlySpan<float> wander, Span<float> weights)
    {
        for (int curve = 0; curve < Count; curve++)
        {
            double dot = 0;
            for (int i = 0; i < Length; i++)
            {
                dot += _curves[(curve * Length) + i] * (double)wander[i];
            }

            weights[curve] = (float)dot;
        }
    }

    /// <summary>Gets a wander's value at one of its frames or samples: the weighted sum of the curves there.</summary>
    /// <param name="weights">Each curve's weight, as <see cref="Weigh"/> gave them.</param>
    /// <param name="at">The frame or sample, from 0.</param>
    /// <returns>The wander's value.</returns>
    internal float At(ReadOnlySpan<float> weights, int at)
    {
        float sum = 0;
        for (int curve = 0; curve < Count; curve++)
        {
            sum += weights[curve] * _curves[(curve * Length) + at];
        }

        return sum;
    }

    /// <summary>The eigenvalues and eigenvectors (as columns) of a symmetric matrix, by Jacobi's rotations.</summary>
    private static Eigens Eigen(double[] matrix, int size)
    {
        double[] a = (double[])matrix.Clone();
        var v = new double[size * size];
        for (int i = 0; i < size; i++)
        {
            v[(i * size) + i] = 1;
        }

        for (int sweep = 0; sweep < Sweeps; sweep++)
        {
            double off = 0;
            for (int p = 0; p < size; p++)
            {
                for (int q = p + 1; q < size; q++)
                {
                    off += a[(p * size) + q] * a[(p * size) + q];
                }
            }

            if (off < 1e-30)
            {
                break;
            }

            for (int p = 0; p < size; p++)
            {
                for (int q = p + 1; q < size; q++)
                {
                    Rotate(a, v, size, p, q);
                }
            }
        }

        return new Eigens([.. Enumerable.Range(0, size).Select(i => a[(i * size) + i])], v);
    }

    /// <summary>One Jacobi rotation, zeroing the matrix's entry at (p, q) and keeping the vectors.</summary>
    private static void Rotate(double[] a, double[] v, int size, int p, int q)
    {
        double apq = a[(p * size) + q];
        if (Math.Abs(apq) < 1e-300)
        {
            return;
        }

        double theta = (a[(q * size) + q] - a[(p * size) + p]) / (2 * apq);
        double t = Math.Sign(theta == 0 ? 1 : theta) / (Math.Abs(theta) + Math.Sqrt((theta * theta) + 1));
        double c = 1 / Math.Sqrt((t * t) + 1);
        double s = t * c;
        for (int k = 0; k < size; k++)
        {
            double akp = a[(k * size) + p];
            double akq = a[(k * size) + q];
            a[(k * size) + p] = (c * akp) - (s * akq);
            a[(k * size) + q] = (s * akp) + (c * akq);
        }

        for (int k = 0; k < size; k++)
        {
            double apk = a[(p * size) + k];
            double aqk = a[(q * size) + k];
            a[(p * size) + k] = (c * apk) - (s * aqk);
            a[(q * size) + k] = (s * apk) + (c * aqk);
        }

        for (int k = 0; k < size; k++)
        {
            double vkp = v[(k * size) + p];
            double vkq = v[(k * size) + q];
            v[(k * size) + p] = (c * vkp) - (s * vkq);
            v[(k * size) + q] = (s * vkp) + (c * vkq);
        }
    }

    /// <summary>A symmetric matrix's eigenvalues and its eigenvectors, as the columns of a square matrix.</summary>
    /// <param name="Values">The eigenvalues.</param>
    /// <param name="Vectors">The eigenvectors, row after row.</param>
    private sealed record Eigens(double[] Values, double[] Vectors);
}
