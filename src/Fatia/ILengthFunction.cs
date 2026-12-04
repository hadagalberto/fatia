namespace Fatia;

public interface ILengthFunction
{
    /// <summary>Returns a deterministic, nonnegative length for the supplied slice.</summary>
    int GetLength(ReadOnlySpan<char> text);
}
