using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;

using Lectio.Rag.Abstractions;

namespace Lectio.Rag;

/// <summary>
/// Thread-safe in-memory <see cref="IDocumentStore"/> implementation suitable for unit testing,
/// local development, and single-process CLI workflows.
/// </summary>
public sealed class InMemoryDocumentStore : IDocumentStore
{
    private readonly ConcurrentDictionary<string, StoredEntry> _documents = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public Task UpsertDocumentAsync(
        StoredDocumentRecord document,
        IReadOnlyList<StoredSectionRecord> sections,
        IReadOnlyList<string> chunkIds,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(sections);
        ArgumentNullException.ThrowIfNull(chunkIds);
        ArgumentException.ThrowIfNullOrWhiteSpace(document.DocumentId);

        StoredDocumentRecord documentCopy = document with
        {
            Metadata = CopyDictionary(document.Metadata),
            Warnings = [.. document.Warnings],
        };

        StoredSectionRecord[] sectionCopies = new StoredSectionRecord[sections.Count];
        for (int i = 0; i < sections.Count; i++)
        {
            StoredSectionRecord s = sections[i];
            sectionCopies[i] = s with
            {
                HeadingPath = [.. s.HeadingPath],
                Metadata = CopyDictionary(s.Metadata),
            };
        }

        string[] chunkIdCopies = [.. chunkIds];

        _documents[document.DocumentId] = new StoredEntry(documentCopy, sectionCopies, chunkIdCopies);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<StoredDocumentRecord?> GetDocumentAsync(
        string documentId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);

        return Task.FromResult(_documents.TryGetValue(documentId, out StoredEntry? entry) ? entry.Document : null);
    }

    /// <inheritdoc />
    public Task<StoredSectionRecord?> GetSectionAsync(
        string documentId,
        string pageOrSheetKey,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(pageOrSheetKey);

        if (!_documents.TryGetValue(documentId, out StoredEntry? entry))
        {
            return Task.FromResult<StoredSectionRecord?>(null);
        }

        string normalizedKey = pageOrSheetKey.Trim();
        bool isNumeric = int.TryParse(normalizedKey, NumberStyles.Integer, CultureInfo.InvariantCulture, out int numericKey);
        string? normalizedNumericString = isNumeric ? numericKey.ToString(CultureInfo.InvariantCulture) : null;

        foreach (StoredSectionRecord section in entry.Sections)
        {
            if (string.Equals(section.PageOrSheetKey.Trim(), normalizedKey, StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult<StoredSectionRecord?>(section);
            }

            if (!string.IsNullOrWhiteSpace(section.SheetName) &&
                string.Equals(section.SheetName.Trim(), normalizedKey, StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult<StoredSectionRecord?>(section);
            }

            if (isNumeric &&
                ((section.PageNumber.HasValue && section.PageNumber.Value == numericKey) ||
                 (section.SlideNumber.HasValue && section.SlideNumber.Value == numericKey) ||
                 string.Equals(section.PageOrSheetKey.Trim(), normalizedNumericString, StringComparison.OrdinalIgnoreCase)))
            {
                return Task.FromResult<StoredSectionRecord?>(section);
            }
        }

        return Task.FromResult<StoredSectionRecord?>(null);
    }

    /// <inheritdoc />
    public Task DeleteDocumentAsync(
        string documentId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);

        _documents.TryRemove(documentId, out _);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<StoredKnowledgeBaseSummary>> ListKnowledgeBasesAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        List<StoredKnowledgeBaseSummary> summaries = _documents.Values
            .GroupBy(static e => e.Document.KnowledgeBaseId, StringComparer.Ordinal)
            .OrderBy(static g => g.Key, StringComparer.Ordinal)
            .Select(static g => new StoredKnowledgeBaseSummary
            {
                Id = g.Key,
                Name = g.Key,
                DocumentCount = g.Count(),
                UpdatedAt = g.Max(static e => e.Document.UpdatedAt),
            })
            .ToList();

        return Task.FromResult<IReadOnlyList<StoredKnowledgeBaseSummary>>(summaries);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> GetChunkIdsByDocumentAsync(
        string documentId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);

        IReadOnlyList<string> result = _documents.TryGetValue(documentId, out StoredEntry? entry)
            ? entry.ChunkIds
            : [];

        return Task.FromResult(result);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<StoredDocumentRecord>> ListDocumentsAsync(
        string knowledgeBaseId,
        int skip = 0,
        int take = 100,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(knowledgeBaseId);
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(take);

        List<StoredDocumentRecord> page = _documents.Values
            .Select(static e => e.Document)
            .Where(d => string.Equals(d.KnowledgeBaseId, knowledgeBaseId, StringComparison.Ordinal))
            .OrderBy(static d => d.DocumentId, StringComparer.Ordinal)
            .Skip(skip)
            .Take(take)
            .ToList();

        return Task.FromResult<IReadOnlyList<StoredDocumentRecord>>(page);
    }

    /// <inheritdoc />
    public Task<int> DeleteKnowledgeBaseAsync(
        string knowledgeBaseId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(knowledgeBaseId);

        int removed = 0;
        foreach (KeyValuePair<string, StoredEntry> pair in _documents)
        {
            if (string.Equals(pair.Value.Document.KnowledgeBaseId, knowledgeBaseId, StringComparison.Ordinal) &&
                _documents.TryRemove(pair.Key, out _))
            {
                removed++;
            }
        }

        return Task.FromResult(removed);
    }

    private static IReadOnlyDictionary<string, string> CopyDictionary(IReadOnlyDictionary<string, string>? source)
    {
        if (source is null || source.Count == 0)
        {
            return FrozenDictionary<string, string>.Empty;
        }

        return source.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<StoredSectionSummary>> ListSectionsAsync(
        string documentId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);

        if (!_documents.TryGetValue(documentId, out StoredEntry? entry))
        {
            return Task.FromResult<IReadOnlyList<StoredSectionSummary>>([]);
        }

        IReadOnlyList<StoredSectionSummary> result = entry.Sections
            .OrderBy(static s => s.SectionIndex)
            .Select(static s => new StoredSectionSummary
            {
                SectionIndex = s.SectionIndex,
                PageOrSheetKey = s.PageOrSheetKey,
                Title = s.Title,
                HeadingPath = [.. s.HeadingPath],
                PageNumber = s.PageNumber,
                SlideNumber = s.SlideNumber,
                SheetName = s.SheetName,
                ContentLength = s.Content.Length,
            })
            .ToArray();
        return Task.FromResult(result);
    }

    /// <inheritdoc />
    public Task<StoredSectionRecord?> GetSectionByIndexAsync(
        string documentId,
        int sectionIndex,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);
        ArgumentOutOfRangeException.ThrowIfNegative(sectionIndex);

        StoredSectionRecord? section = _documents.TryGetValue(documentId, out StoredEntry? entry)
            ? entry.Sections.FirstOrDefault(s => s.SectionIndex == sectionIndex)
            : null;
        return Task.FromResult(section);
    }

    private sealed record StoredEntry(
        StoredDocumentRecord Document,
        IReadOnlyList<StoredSectionRecord> Sections,
        IReadOnlyList<string> ChunkIds);
}
