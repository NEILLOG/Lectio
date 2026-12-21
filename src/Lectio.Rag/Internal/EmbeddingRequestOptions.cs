using Microsoft.Extensions.AI;

namespace Lectio.Rag;

internal static class EmbeddingRequestOptions
{
    /// <summary>
    /// Creates options carrying the caller's extra properties, or <see langword="null"/> when there are none
    /// so the generator sees exactly the same call as before the feature existed.
    /// </summary>
    public static EmbeddingGenerationOptions? Create(IReadOnlyDictionary<string, object?>? properties)
    {
        if (properties is not { Count: > 0 })
        {
            return null;
        }

        AdditionalPropertiesDictionary additional = [];
        foreach ((string key, object? value) in properties)
        {
            additional.Add(key, value);
        }

        return new EmbeddingGenerationOptions { AdditionalProperties = additional };
    }
}
