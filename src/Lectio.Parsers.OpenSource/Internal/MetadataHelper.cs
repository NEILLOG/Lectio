using System.Collections.Frozen;

namespace Lectio.Parsers.OpenSource.Internal;

internal static class MetadataHelper
{
    public static IReadOnlyDictionary<string, string> BuildMetadata(
        IReadOnlyDictionary<string, string>? requestMetadata,
        IEnumerable<KeyValuePair<string, string>> extractedMetadata)
    {
        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (requestMetadata is not null)
        {
            foreach ((string key, string value) in requestMetadata)
            {
                merged[key] = value;
            }
        }

        foreach ((string key, string value) in extractedMetadata)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                merged.TryAdd(key, value);
            }
        }

        return merged.Count == 0
            ? FrozenDictionary<string, string>.Empty
            : merged.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    public static string GetNormalizedExtension(string fileName)
    {
        string extension = Path.GetExtension(fileName);
        return string.IsNullOrEmpty(extension) ? string.Empty : extension.ToLowerInvariant();
    }
}
