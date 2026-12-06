using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;

namespace Fatia.Evaluation;

/// <summary>Reads TREC whitespace-delimited relevance judgments and scored runs.</summary>
public static class TrecReader
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> ReadQrels(TextReader reader)
    {
        var topics = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        foreach ((string[] fields, int line) in ReadRows(reader, 4))
        {
            if (!int.TryParse(fields[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out int grade))
            {
                throw InvalidLine(line, "Expected a 32-bit integer relevance grade.");
            }

            if (!GetTopic(topics, fields[0]).TryAdd(fields[2], grade))
            {
                throw InvalidLine(line, "Duplicate document ID for this query.");
            }
        }

        return new ReadOnlyDictionary<string, IReadOnlyDictionary<string, int>>(topics.ToDictionary(
            entry => entry.Key, entry => (IReadOnlyDictionary<string, int>)new ReadOnlyDictionary<string, int>(entry.Value),
            StringComparer.Ordinal));
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> ReadRun(TextReader reader)
    {
        var topics = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        foreach ((string[] fields, int line) in ReadRows(reader, 6))
        {
            if (!double.TryParse(fields[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double score)
                || !double.IsFinite(score))
            {
                throw InvalidLine(line, "Expected a finite invariant-culture score.");
            }

            if (!GetTopic(topics, fields[0]).TryAdd(fields[2], score))
            {
                throw InvalidLine(line, "Duplicate document ID for this query.");
            }
        }

        return new ReadOnlyDictionary<string, IReadOnlyList<string>>(topics.ToDictionary(entry => entry.Key,
            entry => (IReadOnlyList<string>)Array.AsReadOnly(entry.Value.OrderByDescending(pair => pair.Value)
                .ThenByDescending(pair => pair.Key, Utf8Order.Instance).Select(pair => pair.Key).ToArray()),
            StringComparer.Ordinal));
    }

    private static Dictionary<string, T> GetTopic<T>(Dictionary<string, Dictionary<string, T>> topics, string id)
    {
        if (!topics.TryGetValue(id, out var documents))
        {
            documents = new Dictionary<string, T>(StringComparer.Ordinal);
            topics.Add(id, documents);
        }

        return documents;
    }

    private static IEnumerable<(string[] Fields, int Line)> ReadRows(TextReader reader, int fieldCount)
    {
        ArgumentNullException.ThrowIfNull(reader);
        int number = 0;
        while (reader.ReadLine() is string line)
        {
            number++;
            if (line.Contains('\0', StringComparison.Ordinal))
            {
                throw InvalidLine(number, "NUL characters are not allowed.");
            }

            try
            {
                StrictUtf8.GetByteCount(line);
            }
            catch (EncoderFallbackException)
            {
                throw InvalidLine(number, "Text must contain valid Unicode.");
            }

            if (ParseRow(line.AsSpan().TrimStart(), fieldCount, number) is { } fields)
            {
                yield return (fields, number);
            }
        }
    }

    private static string[]? ParseRow(ReadOnlySpan<char> row, int fieldCount, int number)
    {
        if (row.IsEmpty || row[0] == '#')
        {
            return null;
        }

        // Scan only the expected columns and defer copying them until the row is valid.
        Span<Range> ranges = stackalloc Range[fieldCount];
        int end = 0;
        for (int field = 0; field < ranges.Length; field++)
        {
            while (end < row.Length && char.IsWhiteSpace(row[end]))
            {
                end++;
            }

            int start = end;
            while (end < row.Length && !char.IsWhiteSpace(row[end]))
            {
                end++;
            }

            if (end == start)
            {
                throw InvalidLine(number, $"Expected {fieldCount} whitespace-separated fields.");
            }

            ranges[field] = start..end;
        }

        if (!row[end..].TrimStart().IsEmpty)
        {
            throw InvalidLine(number, $"Expected {fieldCount} whitespace-separated fields.");
        }

        var fields = new string[fieldCount];
        for (int field = 0; field < fields.Length; field++)
        {
            fields[field] = row[ranges[field]].ToString();
        }

        return fields;
    }

    private static FormatException InvalidLine(int number, string reason) =>
        new(FormattableString.Invariant($"Invalid TREC line {number}. {reason}"));

    private sealed class Utf8Order : Comparer<string>
    {
        internal static Utf8Order Instance { get; } = new();

        public override int Compare(string? x, string? y)
        {
            // UTF-8 byte order is code point order. UTF-16 ordinal order differs around surrogate pairs.
            var left = x.AsSpan().EnumerateRunes();
            var right = y.AsSpan().EnumerateRunes();
            while (left.MoveNext())
            {
                if (!right.MoveNext())
                {
                    return 1;
                }

                int order = left.Current.Value.CompareTo(right.Current.Value);
                if (order != 0)
                {
                    return order;
                }
            }

            return right.MoveNext() ? -1 : 0;
        }
    }
}
