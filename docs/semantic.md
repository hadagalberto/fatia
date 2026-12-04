# Semantic chunking

`Fatia.Extensions.AI` uses the pinned `Microsoft.Extensions.AI.Abstractions` package to accept a caller-supplied [IEmbeddingGenerator](https://learn.microsoft.com/en-us/dotnet/api/microsoft.extensions.ai.iembeddinggenerator-2). This lets the same chunker use a local model, a hosted provider, or a deterministic fake. The caller owns the generator and its lifetime.

For other uses of your generator, see the [embedding cache and VectorData collection guide](extensions-ai.md).

The chunker finds English or Portuguese sentences and embeds a source window around each sentence. The default window includes one neighbor before and after, clipped at the document's edges. Set `windowRadius: 0` to embed sentences individually. The default batch size is 32 windows. The chunker requires one finite, nonzero, fixed-dimension embedding per input in input order. Empty and single-sentence inputs require no embeddings. `SplitAsync` passes the cancellation token to the generator.

Each gap is one minus the cosine similarity of consecutive windows. A break requires a positive value strictly greater than the chosen threshold.

| Method | Threshold |
| --- | --- |
| `Percentile` | A fraction between 0 and 1, linearly interpolated in the sorted gaps. |
| `StandardDeviation` | Mean plus `thresholdValue` times the population standard deviation. The multiplier can be any finite nonnegative value. |
| `Gradient` | The selected percentile of successive gap differences. The first gap has no preceding gap and is excluded from this rule. |

The default is the 90th percentile. Semantic breaks flush the current chunk and reset overlap. Within each semantic segment, normal chunk sizing, overlap, grapheme handling, offsets, and metadata apply. In this example the two orthogonal topic vectors give gaps 0, 1, and 0. The median is 0, so the only break comes after the second sentence.

~~~csharp
#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Fatia;
using Fatia.Extensions.AI;
using Microsoft.Extensions.AI;

using var generator = new TopicEmbeddings();
var chunker = new SemanticChunker(generator,
    new SemanticChunkerOptions(thresholdValue: 0.5, windowRadius: 0));
var chunks = await chunker.SplitAsync("Seeds grow. Plants bloom. Clouds gather. Rain falls.", new ChunkOptions(80));
foreach (var chunk in chunks)
{
    Console.WriteLine(chunk.Text.TrimEnd());
}

sealed class TopicEmbeddings : IEmbeddingGenerator<string, Embedding<float>>
{
    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var embeddings = new GeneratedEmbeddings<Embedding<float>>();
        foreach (string text in values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            float[] vector = text[0] is 'S' or 'P' ? [1, 0] : [0, 1];
            embeddings.Add(new Embedding<float>(vector));
        }

        return Task.FromResult(embeddings);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }
}
~~~

~~~text
Seeds grow. Plants bloom.
Clouds gather. Rain falls.
~~~

## Known limitations

Semantic quality depends on the model, sentence boundaries, and your choice of threshold. A constant gap series produces no semantic cuts, and gradient mode requires at least three sentences to have a gap difference. The generator receives source text from each window. Provider-side privacy, context limits, and cancellation behavior depend on the configured generator. Batches limit windows per call. Very large windows may still exceed a model's context limit.
