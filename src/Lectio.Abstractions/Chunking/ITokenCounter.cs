namespace Lectio.Abstractions;

/// <summary>
/// Estimates or counts tokens in text for chunk sizing and overlap calculations.
/// </summary>
public interface ITokenCounter
{
    /// <summary>
    /// Computes the token count for the specified text.
    /// </summary>
    /// <param name="text">Input text to measure.</param>
    /// <returns>Estimated or exact number of tokens in <paramref name="text"/>.</returns>
    int CountTokens(string text);
}
