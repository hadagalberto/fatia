using System.Numerics.Tensors;
using System.Text;

namespace Fatia.Vectors;

internal sealed class VectorData
{
    private const int MaximumCode = sbyte.MaxValue;
    private const float SmallDistance = 1e-18f;
    private const float SmallDot = 1e-36f;
    internal const double MinimumScale = (double)float.Epsilon / MaximumCode;
    internal const double MaximumScale = (double)float.MaxValue / MaximumCode;

    internal static UTF8Encoding StrictUtf8 { get; } = new(false, true);

    internal VectorData(float[] coordinates) => Coordinates = coordinates;

    internal VectorData(sbyte[] codes, double scale)
    {
        Codes = codes;
        Scale = scale;
        long squares = 0;
        foreach (int code in codes)
        {
            squares += code * code;
        }

        CodeNorm = Math.Sqrt(squares);
    }

    internal float[]? Coordinates { get; }
    internal sbyte[]? Codes { get; }
    internal double Scale { get; }
    private double CodeNorm { get; }

    internal static void ValidateId(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        try
        {
            StrictUtf8.GetByteCount(id);
        }
        catch (EncoderFallbackException exception)
        {
            throw new ArgumentException("The ID must contain well-formed UTF-16.", nameof(id), exception);
        }
    }

    internal static bool Measure(ReadOnlySpan<float> vector, out double lengthSquared, out double max)
    {
        lengthSquared = 0;
        max = 0;
        foreach (double value in vector)
        {
            if (!double.IsFinite(value))
            {
                return false;
            }

            lengthSquared += value * value;
            max = Math.Max(max, Math.Abs(value));
        }

        return true;
    }

    internal static VectorData Prepare(ReadOnlySpan<float> vector, int dimensions, VectorMetric metric, bool useInt8 = false)
    {
        if (vector.Length != dimensions || !Measure(vector, out double lengthSquared, out double max))
        {
            throw new ArgumentException("The vector must have the index dimensions and finite coordinates.", nameof(vector));
        }

        if (metric == VectorMetric.Cosine && lengthSquared == 0)
        {
            throw new ArgumentException("A cosine vector must have a nonzero norm.", nameof(vector));
        }

        if (useInt8)
        {
            var codes = new sbyte[dimensions];
            double scale = max / MaximumCode;
            if (scale != 0)
            {
                for (int i = 0; i < codes.Length; i++)
                {
                    codes[i] = (sbyte)Math.Round(vector[i] / scale, MidpointRounding.ToEven);
                }
            }

            return new VectorData(codes, scale);
        }

        var coordinates = vector.ToArray();
        if (metric == VectorMetric.Cosine)
        {
            double norm = Math.Sqrt(lengthSquared);
            for (int i = 0; i < coordinates.Length; i++)
            {
                coordinates[i] = (float)(coordinates[i] / norm);
            }
        }

        return new VectorData(coordinates);
    }

    internal double Cost(VectorData other, VectorMetric metric)
    {
        if (Coordinates is null)
        {
            return QuantizedCost(Codes!, other, metric);
        }

        return other.Coordinates is float[] coordinates
            ? FloatCost(Coordinates, coordinates, metric)
            : other.CostFromFloat(Coordinates, metric);
    }

    private double CostFromFloat(ReadOnlySpan<float> query, VectorMetric metric)
    {
        var codes = Codes!;
        double total = 0;
        if (metric == VectorMetric.L2)
        {
            for (int i = 0; i < codes.Length; i++)
            {
                double delta = query[i] - (codes[i] * Scale);
                total += delta * delta;
            }

            return Math.Sqrt(total);
        }

        for (int i = 0; i < codes.Length; i++)
        {
            total += (double)query[i] * codes[i];
        }

        return metric == VectorMetric.Dot ? -(total * Scale) : -Math.Clamp(total / CodeNorm, -1, 1);
    }

    private static double FloatCost(ReadOnlySpan<float> left, ReadOnlySpan<float> right, VectorMetric metric)
    {
        if (metric == VectorMetric.Cosine)
        {
            return -Math.Clamp(TensorPrimitives.Dot(left, right), -1, 1);
        }

        // The float SIMD kernels can overflow or underflow in the intermediate
        // sums, even when the corresponding double result is representable.
        float value = metric == VectorMetric.L2
            ? TensorPrimitives.Distance(left, right)
            : TensorPrimitives.Dot(left, right);
        if (float.IsFinite(value) && Math.Abs(value) >= (metric == VectorMetric.L2 ? SmallDistance : SmallDot))
        {
            return metric == VectorMetric.L2 ? value : -value;
        }

        double total = 0;
        if (metric == VectorMetric.Dot)
        {
            for (int i = 0; i < left.Length; i++)
            {
                total += (double)left[i] * right[i];
            }

            return -total;
        }

        for (int i = 0; i < left.Length; i++)
        {
            double delta = (double)left[i] - right[i];
            total += delta * delta;
        }

        return Math.Sqrt(total);
    }

    private double QuantizedCost(sbyte[] left, VectorData other, VectorMetric metric)
    {
        var right = other.Codes!;
        if (metric == VectorMetric.L2)
        {
            double squares = 0;
            for (int i = 0; i < left.Length; i++)
            {
                double delta = (left[i] * Scale) - (right[i] * other.Scale);
                squares += delta * delta;
            }

            return Math.Sqrt(squares);
        }

        long dot = 0;
        for (int i = 0; i < left.Length; i++)
        {
            dot += left[i] * right[i];
        }

        return metric == VectorMetric.Dot
            ? -(dot * Scale * other.Scale)
            : -Math.Clamp(dot / (CodeNorm * other.CodeNorm), -1, 1);
    }
}
