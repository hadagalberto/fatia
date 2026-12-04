namespace Fatia;

/// <summary>Groups source code using brace or indentation heuristics for the selected language.</summary>
public sealed class CodeChunker : IChunker
{
    private static readonly string[] PythonContinuationKeywords = ["elif", "else", "except", "finally"];
    private readonly CodeLanguage language;

    public CodeChunker(CodeLanguage language)
    {
        if (!Enum.IsDefined(language))
        {
            throw new ArgumentOutOfRangeException(nameof(language));
        }

        this.language = language;
    }

    public IReadOnlyList<Chunk> Split(string text, ChunkOptions options)
    {
        var writer = new ChunkWriter(text, options);
        var state = new CodeLineScanner(language);
        bool python = language == CodeLanguage.Python;
        bool decorator = false;
        bool joined = false;
        for (int start = 0; start < text.Length;)
        {
            var line = SourceLine.Read(text, start);
            var content = text.AsSpan(line.Start, line.ContentEnd - line.Start);
            if (python && state.AtStatementBoundary && !joined &&
                !content.IsEmpty && !char.IsWhiteSpace(content[0]) && content[0] != '#')
            {
                if (!decorator && !IsPythonContinuation(content))
                {
                    writer.AddUnit(start);
                }

                decorator = content[0] == '@';
            }

            char last = state.Scan(content);
            joined = last == '\\';
            if (!python && state.AtStatementBoundary &&
                ((last == '}' && state.BraceDepth <= 1) || (last == ';' && state.BraceDepth == 0)))
            {
                writer.AddUnit(line.End);
            }

            start = line.End;
        }

        return writer.Finish();
    }

    private static bool IsPythonContinuation(ReadOnlySpan<char> line)
    {
        foreach (string keyword in PythonContinuationKeywords)
        {
            if (line.StartsWith(keyword, StringComparison.Ordinal) && line.Length > keyword.Length &&
                line[keyword.Length] is ' ' or '\t' or ':' or '*')
            {
                return true;
            }
        }

        return false;
    }

    private sealed class CodeLineScanner(CodeLanguage language)
    {
        private char quote;
        private bool tripleQuote;
        private bool verbatim;
        private bool inBlockComment;
        private int groupDepth;

        internal int BraceDepth { get; private set; }
        internal bool AtStatementBoundary => quote == '\0' && !inBlockComment && groupDepth == 0;

        internal char Scan(ReadOnlySpan<char> line)
        {
            char last = '\0';
            bool python = language == CodeLanguage.Python;
            for (int i = 0; i < line.Length; i++)
            {
                char current = line[i];
                char next = i + 1 < line.Length ? line[i + 1] : '\0';
                if (inBlockComment)
                {
                    if (current == '*' && next == '/')
                    {
                        inBlockComment = false;
                        i++;
                    }

                    continue;
                }

                if (quote != '\0')
                {
                    ScanQuoted(line, current, next, ref i);
                    continue;
                }

                if (python ? current == '#' : current == '/' && next == '/')
                {
                    break;
                }

                if (!python && current == '/' && next == '*')
                {
                    inBlockComment = true;
                    i++;
                    continue;
                }

                if (char.IsWhiteSpace(current))
                {
                    continue;
                }

                last = current;
                if (current is '"' or '\'' ||
                    (current == '`' && language is CodeLanguage.TypeScript or CodeLanguage.Go))
                {
                    quote = current;
                    tripleQuote = python && HasTripleQuote(line[i..], current);
                    verbatim = (language == CodeLanguage.Go && current == '`') ||
                        (language == CodeLanguage.CSharp && current == '"' &&
                            (line[..i].EndsWith("@", StringComparison.Ordinal) ||
                                line[..i].EndsWith("@$", StringComparison.Ordinal)));
                    if (tripleQuote)
                    {
                        i += 2;
                    }
                }
                else if (current is '(' or '[' || (python && current == '{'))
                {
                    groupDepth++;
                }
                else if (current is ')' or ']' || (python && current == '}'))
                {
                    groupDepth = Math.Max(0, groupDepth - 1);
                }
                else if (current == '{')
                {
                    BraceDepth++;
                }
                else if (current == '}')
                {
                    BraceDepth = Math.Max(0, BraceDepth - 1);
                }
            }

            if (!tripleQuote && !verbatim && quote != '`' &&
                (line.IsEmpty || line[^1] != '\\'))
            {
                quote = '\0';
            }

            return last;
        }

        private void ScanQuoted(ReadOnlySpan<char> line, char current, char next, ref int index)
        {
            if (!verbatim && current == '\\')
            {
                index++;
            }
            else if (current == quote)
            {
                if (tripleQuote)
                {
                    if (HasTripleQuote(line[index..], quote))
                    {
                        tripleQuote = false;
                        quote = '\0';
                        index += 2;
                    }
                }
                else if (verbatim && language == CodeLanguage.CSharp && next == quote)
                {
                    index++;
                }
                else
                {
                    verbatim = false;
                    quote = '\0';
                }
            }
        }

        private static bool HasTripleQuote(ReadOnlySpan<char> text, char value) =>
            text.Length >= 3 && text[0] == value && text[1] == value && text[2] == value;
    }
}
