using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Fatia;

internal sealed class ChunkWriter
{
    internal static readonly string[] DefaultSeparators = ["\r\n\r\n", "\n\n", "\r\r", "\r\n", "\n", "\r", " ", "\t"];

    private readonly string text;
    private readonly ChunkOptions options;
    private readonly int[] offsets;
    private readonly int[]? utf8Offsets;
    private readonly string[] separators;
    private readonly List<Chunk> chunks = [];
    private int[][]? separatorCuts;
    private IReadOnlyList<string> headingPath = [];
    private int sectionStart;
    private int previousStart = -1;
    private int pendingStart;
    private int pendingEnd;

    internal ChunkWriter(string text, ChunkOptions options, string[]? separators = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.LengthFunction);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Overlap);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(options.Overlap, options.MaxLength);
        if (options.Page is int page)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(page);
        }

        this.text = text;
        this.options = options;
        this.separators = separators ?? DefaultSeparators;
        offsets = StringInfo.ParseCombiningCharacters(text);
        Array.Resize(ref offsets, offsets.Length + 1);
        offsets[^1] = text.Length;
        if (options.IncludeUtf8Offsets)
        {
            utf8Offsets = new int[offsets.Length];
            for (int i = 1; i < offsets.Length; i++)
            {
                utf8Offsets[i] = checked(utf8Offsets[i - 1] + Encoding.UTF8.GetByteCount(Slice(i - 1, i)));
            }
        }
    }

    // Structural chunkers submit whole units. A unit only falls back to separators
    // if it cannot fit on its own, so overlap cannot break an otherwise fitting unit.
    internal void AddUnit(int utf16End)
    {
        int end = Array.BinarySearch(offsets, utf16End);
        end = end < 0 ? ~end : end;
        if (end <= pendingEnd)
        {
            return;
        }

        if (pendingStart < pendingEnd && Measure(pendingStart, end) <= options.MaxLength)
        {
            pendingEnd = end;
            return;
        }

        Flush();
        if (Measure(pendingEnd, end) <= options.MaxLength)
        {
            pendingStart = OverlapStart(pendingEnd, end);
            pendingEnd = end;
            return;
        }

        SplitOversizedUnit(end);
    }

    internal void BeginSection(int utf16Offset, IReadOnlyList<string> path)
    {
        AddUnit(utf16Offset);
        Flush();
        sectionStart = pendingEnd;
        headingPath = path;
    }

    internal IReadOnlyList<Chunk> Finish()
    {
        AddUnit(text.Length);
        Flush();
        return chunks.AsReadOnly();
    }

    private void SplitOversizedUnit(int end)
    {
        while (pendingEnd < end)
        {
            int covered = pendingEnd;
            int first = covered + 1;
            if (Measure(covered, first) > options.MaxLength)
            {
                // A single extended grapheme is indivisible even when it exceeds the budget.
                Emit(covered, first);
                pendingStart = pendingEnd = first;
                continue;
            }

            int start = OverlapStart(covered, first);
            int fitting = first + FindFittingSteps(end - first,
                steps => Measure(start, first + steps) <= options.MaxLength);
            pendingStart = start;
            pendingEnd = fitting == end ? end : PreferredCut(covered, fitting);
            if (pendingEnd != end)
            {
                Flush();
            }
        }
    }

    private int OverlapStart(int covered, int requiredEnd)
    {
        if (options.Overlap == 0)
        {
            return covered;
        }

        int floor = Math.Max(sectionStart, previousStart + 1);
        return covered - FindFittingSteps(covered - floor, steps =>
            Measure(covered - steps, covered) <= options.Overlap &&
            Measure(covered - steps, requiredEnd) <= options.MaxLength);
    }

    // Probing stays local to the chunk. A metric such as BPE can be nonmonotone,
    // so the result is a verified fit and can be shorter than the longest fit.
    private static int FindFittingSteps(int limit, Func<int, bool> fits)
    {
        int fitting = 0;
        int probe = Math.Min(1, limit);
        while (probe > fitting && fits(probe))
        {
            fitting = probe;
            probe += Math.Min(probe, limit - probe);
        }

        while (probe - fitting > 1)
        {
            int middle = fitting + ((probe - fitting) / 2);
            if (fits(middle))
            {
                fitting = middle;
            }
            else
            {
                probe = middle;
            }
        }

        return fitting;
    }

    private int PreferredCut(int covered, int fitting)
    {
        separatorCuts ??= Array.ConvertAll(separators, FindSeparatorCuts);
        foreach (var cuts in separatorCuts)
        {
            int index = Array.BinarySearch(cuts, fitting);
            index = index < 0 ? ~index - 1 : index;
            while (index >= 0 && cuts[index] > covered)
            {
                if (Measure(pendingStart, cuts[index]) <= options.MaxLength)
                {
                    return cuts[index];
                }

                index--;
            }
        }

        return fitting;
    }

    private int[] FindSeparatorCuts(string separator)
    {
        var cuts = new List<int>();
        int searchFrom = 0;
        while (searchFrom <= text.Length)
        {
            int match = text.IndexOf(separator, searchFrom, StringComparison.Ordinal);
            if (match < 0)
            {
                break;
            }

            int index = Array.BinarySearch(offsets, match + separator.Length);
            if (index >= 0)
            {
                cuts.Add(index);
            }

            searchFrom = match + 1;
        }

        return [.. cuts];
    }

    private ReadOnlySpan<char> Slice(int start, int end) => text.AsSpan(offsets[start], offsets[end] - offsets[start]);

    private int Measure(int start, int end)
    {
        int measure = options.LengthFunction.GetLength(Slice(start, end));
        if (measure < 0)
        {
            throw new InvalidOperationException("Length functions must return a nonnegative value.");
        }

        return measure;
    }

    private void Flush()
    {
        if (pendingStart < pendingEnd)
        {
            Emit(pendingStart, pendingEnd);
            pendingStart = pendingEnd;
        }
    }

    private void Emit(int start, int end)
    {
        string slice = text[offsets[start]..offsets[end]];
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(slice)));
        chunks.Add(new Chunk(slice, offsets[start], offsets[end], utf8Offsets?[start], utf8Offsets?[end],
            chunks.Count, Measure(start, end), headingPath, options, hash));
        previousStart = start;
    }
}
