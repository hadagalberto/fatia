using Microsoft.Extensions.AI;

namespace Fatia.Extensions.AI;

/// <summary>Splits source text at changes in similarity between embedded sentence windows.</summary>
public sealed class SemanticChunker
{
    private readonly IEmbeddingGenerator<string, Embedding<float>> generator;
    private readonly SemanticChunkerOptions semanticOptions;
    private readonly SentenceChunker sentences;

    public SemanticChunker(IEmbeddingGenerator<string, Embedding<float>> generator,
        SemanticChunkerOptions? semanticOptions = null, SentenceLanguage language = SentenceLanguage.English)
    {
        ArgumentNullException.ThrowIfNull(generator);
        this.generator = generator;
        this.semanticOptions = semanticOptions ?? new SemanticChunkerOptions();
        sentences = new SentenceChunker(language);
    }

    public async Task<IReadOnlyList<Chunk>> SplitAsync(string text, ChunkOptions options,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var writer = new ChunkWriter(text, options);
        var ends = sentences.GetSentenceEndOffsets(text);
        var breaks = ends.Count > 1
            ? SelectBreaks(await EmbedAsync(text, ends, cancellationToken).ConfigureAwait(false))
            : [];
        for (int i = 0; i < ends.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (i < breaks.Length && breaks[i])
            {
                writer.BeginSection(ends[i], []);
            }
            else
            {
                writer.AddUnit(ends[i]);
            }
        }

        var chunks = writer.Finish();
        cancellationToken.ThrowIfCancellationRequested();
        return chunks;
    }

    private async Task<double[]> EmbedAsync(string text, IReadOnlyList<int> ends, CancellationToken cancellationToken)
    {
        var gaps = new double[ends.Count - 1];
        double[]? previous = null;
        int offset = 0;
        while (offset < ends.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var windows = new string[Math.Min(semanticOptions.BatchSize, ends.Count - offset)];
            for (int j = 0; j < windows.Length; j++)
            {
                int sentence = offset + j;
                int first = Math.Max(0, sentence - semanticOptions.WindowRadius);
                int last = sentence + Math.Min(semanticOptions.WindowRadius, ends.Count - 1 - sentence);
                windows[j] = text[(first == 0 ? 0 : ends[first - 1])..ends[last]];
            }

            var embeddings = await generator.GenerateAsync(windows, cancellationToken: cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (embeddings is null || embeddings.Count != windows.Length)
            {
                throw new InvalidOperationException("The embedding generator must return one embedding per window.");
            }

            for (int j = 0; j < embeddings.Count; j++, offset++)
            {
                if (embeddings[j] is not { } embedding)
                {
                    throw new InvalidOperationException("The embedding generator returned a missing vector.");
                }

                ReadOnlySpan<float> vector = embedding.Vector.Span;
                previous ??= new double[vector.Length];
                if (vector.Length != previous.Length)
                {
                    throw new InvalidOperationException("The embedding generator returned inconsistent vector dimensions.");
                }

                double distance = MeasureGapAndReplacePrevious(vector, previous);
                if (offset > 0)
                {
                    gaps[offset - 1] = distance;
                }
            }
        }

        return gaps;
    }

    private static double MeasureGapAndReplacePrevious(ReadOnlySpan<float> vector, Span<double> previous)
    {
        double scale = 0;
        foreach (double coordinate in vector)
        {
            scale = Math.Max(scale, Math.Abs(coordinate));
        }

        if (scale == 0 || !double.IsFinite(scale))
        {
            throw new InvalidOperationException("Semantic chunking requires finite, nonzero embeddings.");
        }

        double squares = 0;
        foreach (double coordinate in vector)
        {
            double scaled = coordinate / scale;
            squares += scaled * scaled;
        }

        // For unit vectors, half the squared Euclidean distance equals 1 - cosine.
        // Scaling before normalizing gives identical components for identical directions.
        double norm = Math.Sqrt(squares);
        double distance = 0;
        for (int i = 0; i < vector.Length; i++)
        {
            double unit = (vector[i] / scale) / norm;
            double delta = unit - previous[i];
            distance += delta * delta;
            previous[i] = unit;
        }

        return Math.Min(0.5 * distance, 2);
    }

    private bool[] SelectBreaks(double[] gaps)
    {
        var cuts = new bool[gaps.Length];
        var values = gaps.AsSpan();
        int first = 0;
        if (semanticOptions.Threshold == SemanticThreshold.Gradient)
        {
            if (gaps.Length < 2)
            {
                return cuts;
            }

            for (int i = gaps.Length - 1; i > 0; i--)
            {
                gaps[i] -= gaps[i - 1];
            }

            first = 1;
            values = values[1..];
        }

        double threshold = semanticOptions.Threshold == SemanticThreshold.StandardDeviation
            ? DeviationThreshold(values, semanticOptions.ThresholdValue)
            : Percentile(values, semanticOptions.ThresholdValue);
        for (int i = first; i < gaps.Length; i++)
        {
            cuts[i] = gaps[i] > Math.Max(threshold, 0);
        }

        return cuts;
    }

    private static double DeviationThreshold(ReadOnlySpan<double> values, double factor)
    {
        // Center the sum at the first value so constant series have exact mean
        // and zero variance even when their repeated value is not dyadic.
        double sum = 0;
        foreach (double value in values)
        {
            sum += value - values[0];
        }

        double mean = values[0] + (sum / values.Length);
        double squares = 0;
        foreach (double value in values)
        {
            double delta = value - mean;
            squares += delta * delta;
        }

        return mean + (factor * Math.Sqrt(squares / values.Length));
    }

    private static double Percentile(ReadOnlySpan<double> values, double fraction)
    {
        double[] sorted = values.ToArray();
        Array.Sort(sorted);
        double position = fraction * (sorted.Length - 1);
        int lower = (int)position;
        return sorted[lower] + ((position - lower) * (sorted[(int)Math.Ceiling(position)] - sorted[lower]));
    }
}
