using System.Diagnostics.CodeAnalysis;
using Microsoft.ML.Tokenizers;

namespace Fatia;

public static class LengthFunctions
{
    /// <summary>Counts UTF-16 code units.</summary>
    public static ILengthFunction Characters { get; } = new CharacterLength();

    /// <summary>Counts runs of non-whitespace characters.</summary>
    public static ILengthFunction Words { get; } = new WordLength();

    /// <summary>Counts Tiktoken tokens using o200k_base or cl100k_base.</summary>
    public static ILengthFunction Tokens(string encoding)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        return encoding switch
        {
            "o200k_base" => TokenLength.O200kBase.Value,
            "cl100k_base" => TokenLength.Cl100kBase.Value,
            _ => throw new ArgumentException("Use o200k_base or cl100k_base.", nameof(encoding)),
        };
    }

    private sealed class CharacterLength : ILengthFunction
    {
        public int GetLength(ReadOnlySpan<char> text) => text.Length;
    }

    private sealed class WordLength : ILengthFunction
    {
        public int GetLength(ReadOnlySpan<char> text)
        {
            int count = 0;
            bool inWord = false;
            foreach (char character in text)
            {
                bool nonSpace = !char.IsWhiteSpace(character);
                if (nonSpace && !inWord)
                {
                    count++;
                }

                inWord = nonSpace;
            }

            return count;
        }
    }
}

internal sealed class TokenLength(string encoding) : ILengthFunction
{
    internal static Lazy<TokenLength> O200kBase { get; } = new(() => new("o200k_base"));
    internal static Lazy<TokenLength> Cl100kBase { get; } = new(() => new("cl100k_base"));

    private readonly TiktokenTokenizer tokenizer = CreateTokenizer(encoding);

    public int GetLength(ReadOnlySpan<char> text) => tokenizer.CountTokens(text);

    // Microsoft.ML.Tokenizers 3.0 locates its vocabulary assemblies and their resources through
    // these internal marker types. Keep the markers available in trimmed and Native AOT apps.
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, "Microsoft.ML.Tokenizers.Cl100kBaseTokenizerData",
        "Microsoft.ML.Tokenizers.Data.Cl100kBase")]
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, "Microsoft.ML.Tokenizers.O200kBaseTokenizerData",
        "Microsoft.ML.Tokenizers.Data.O200kBase")]
    private static TiktokenTokenizer CreateTokenizer(string encoding) => TiktokenTokenizer.CreateForEncoding(encoding);
}
