using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;

using Lectio.Abstractions;
using Lectio.Rag.Abstractions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Lectio.Rag.EntityFrameworkCore;

/// <summary>
/// <see cref="IDocumentStore"/> backed by the application's own <typeparamref name="TContext"/>.
/// </summary>
/// <remarks>
/// Every operation resolves a fresh <typeparamref name="TContext"/> from a new DI scope, so the caller's
/// ChangeTracker is never touched and unsaved caller changes are never flushed. Operations therefore do not
/// participate in a transaction opened by the caller. Writes run in one transaction through the context's
/// execution strategy. Document identifiers are limited to 256 characters by the mapped schema.
/// U+0000 is stripped from free-text fields (content, title, sheet name, page/sheet key, file name, extension)
/// on write because PostgreSQL <c>text</c> rejects it; JSON columns escape it and need no handling.
/// </remarks>
/// <typeparam name="TContext">DbContext type whose model calls <see cref="LectioModelBuilderExtensions.ApplyLectioDocumentStore"/>.</typeparam>
public sealed class EfDocumentStore<TContext> : IDocumentStore
    where TContext : DbContext
{
    private readonly IServiceScopeFactory _scopeFactory;

    /// <summary>
    /// Initializes a new instance of the <see cref="EfDocumentStore{TContext}"/> class.
    /// </summary>
    /// <param name="scopeFactory">Factory used to open a scope per operation.</param>
    public EfDocumentStore(IServiceScopeFactory scopeFactory)
    {
        ArgumentNullException.ThrowIfNull(scopeFactory);
        _scopeFactory = scopeFactory;
    }

    /// <inheritdoc />
    public async Task UpsertDocumentAsync(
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

        if (sections.Select(static s => s.SectionIndex).Distinct().Count() != sections.Count)
        {
            throw new ArgumentException("Section indexes must be unique within a document.", nameof(sections));
        }

        await ExecuteInTransactionAsync(async (ctx, ct) =>
        {
            string id = document.DocumentId;
            await DeleteDocumentRowsAsync(ctx, id, ct).ConfigureAwait(false);

            LectioDocumentEntity entity = ToEntity(document);
            foreach (StoredSectionRecord s in sections)
            {
                entity.Sections.Add(ToEntity(id, s));
            }

            for (int i = 0; i < chunkIds.Count; i++)
            {
                entity.Chunks.Add(new LectioChunkEntity { DocumentId = id, Ordinal = i, ChunkId = chunkIds[i] });
            }

            ctx.Set<LectioDocumentEntity>().Add(entity);
            await ctx.SaveChangesAsync(ct).ConfigureAwait(false);
            return 0;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<StoredDocumentRecord?> GetDocumentAsync(
        string documentId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);

        return await ReadAsync(async (ctx, ct) =>
        {
            LectioDocumentEntity? e = await ctx.Set<LectioDocumentEntity>().AsNoTracking()
                .FirstOrDefaultAsync(d => d.DocumentId == documentId, ct).ConfigureAwait(false);
            return e is null ? null : ToRecord(e);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<StoredSectionRecord?> GetSectionAsync(
        string documentId,
        string pageOrSheetKey,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(pageOrSheetKey);

        string key = pageOrSheetKey.Trim();
        bool isNumeric = int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int numeric);
        string? numericString = isNumeric ? numeric.ToString(CultureInfo.InvariantCulture) : null;

        return await ReadAsync(async (ctx, ct) =>
        {
            // Match in memory on the lightweight columns so case/trim rules equal the in-memory store
            // regardless of provider collation; only the winning row's content is then loaded.
            var candidates = await ctx.Set<LectioSectionEntity>().AsNoTracking()
                .Where(s => s.DocumentId == documentId)
                .OrderBy(s => s.SectionIndex)
                .Select(s => new { s.SectionIndex, s.PageOrSheetKey, s.SheetName, s.PageNumber, s.SlideNumber })
                .ToListAsync(ct).ConfigureAwait(false);

            foreach (var c in candidates)
            {
                bool match =
                    string.Equals(c.PageOrSheetKey.Trim(), key, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrWhiteSpace(c.SheetName) &&
                        string.Equals(c.SheetName.Trim(), key, StringComparison.OrdinalIgnoreCase)) ||
                    (isNumeric &&
                        (c.PageNumber == numeric || c.SlideNumber == numeric ||
                         string.Equals(c.PageOrSheetKey.Trim(), numericString, StringComparison.OrdinalIgnoreCase)));
                if (!match)
                {
                    continue;
                }

                int index = c.SectionIndex;
                LectioSectionEntity? row = await ctx.Set<LectioSectionEntity>().AsNoTracking()
                    .FirstOrDefaultAsync(s => s.DocumentId == documentId && s.SectionIndex == index, ct)
                    .ConfigureAwait(false);
                return row is null ? null : ToRecord(row);
            }

            return null;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task DeleteDocumentAsync(
        string documentId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);

        await ExecuteInTransactionAsync(async (ctx, ct) =>
        {
            await DeleteDocumentRowsAsync(ctx, documentId, ct).ConfigureAwait(false);
            return 0;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<StoredKnowledgeBaseSummary>> ListKnowledgeBasesAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return await ReadAsync<IReadOnlyList<StoredKnowledgeBaseSummary>>(async (ctx, ct) =>
        {
            var groups = await ctx.Set<LectioDocumentEntity>().AsNoTracking()
                .GroupBy(d => d.KnowledgeBaseId)
                .Select(g => new { Id = g.Key, Count = g.Count(), Updated = g.Max(d => d.UpdatedAtUtc) })
                .ToListAsync(ct).ConfigureAwait(false);

            return groups
                .OrderBy(g => g.Id, StringComparer.Ordinal)
                .Select(g => new StoredKnowledgeBaseSummary
                {
                    Id = g.Id,
                    Name = g.Id,
                    DocumentCount = g.Count,
                    UpdatedAt = new DateTimeOffset(DateTime.SpecifyKind(g.Updated, DateTimeKind.Utc)),
                })
                .ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GetChunkIdsByDocumentAsync(
        string documentId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);

        return await ReadAsync<IReadOnlyList<string>>(async (ctx, ct) =>
            await ctx.Set<LectioChunkEntity>().AsNoTracking()
                .Where(c => c.DocumentId == documentId)
                .OrderBy(c => c.Ordinal)
                .Select(c => c.ChunkId)
                .ToListAsync(ct).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<StoredDocumentRecord>> ListDocumentsAsync(
        string knowledgeBaseId,
        int skip = 0,
        int take = 100,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(knowledgeBaseId);
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(take);

        return await ReadAsync<IReadOnlyList<StoredDocumentRecord>>(async (ctx, ct) =>
        {
            List<LectioDocumentEntity> rows = await ctx.Set<LectioDocumentEntity>().AsNoTracking()
                .Where(d => d.KnowledgeBaseId == knowledgeBaseId)
                .OrderBy(d => d.DocumentId)
                .Skip(skip)
                .Take(take)
                .ToListAsync(ct).ConfigureAwait(false);
            return rows.Select(ToRecord).ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<int> DeleteKnowledgeBaseAsync(
        string knowledgeBaseId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(knowledgeBaseId);

        return await ExecuteInTransactionAsync(async (ctx, ct) =>
        {
            IQueryable<string> ids = ctx.Set<LectioDocumentEntity>()
                .Where(d => d.KnowledgeBaseId == knowledgeBaseId)
                .Select(d => d.DocumentId);

            await ctx.Set<LectioChunkEntity>().Where(c => ids.Contains(c.DocumentId)).ExecuteDeleteAsync(ct).ConfigureAwait(false);
            await ctx.Set<LectioSectionEntity>().Where(s => ids.Contains(s.DocumentId)).ExecuteDeleteAsync(ct).ConfigureAwait(false);
            return await ctx.Set<LectioDocumentEntity>().Where(d => d.KnowledgeBaseId == knowledgeBaseId)
                .ExecuteDeleteAsync(ct).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
    }

    private static async Task DeleteDocumentRowsAsync(TContext ctx, string documentId, CancellationToken ct)
    {
        // Explicit child deletes keep the result independent of provider cascade behavior.
        await ctx.Set<LectioChunkEntity>().Where(c => c.DocumentId == documentId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await ctx.Set<LectioSectionEntity>().Where(s => s.DocumentId == documentId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await ctx.Set<LectioDocumentEntity>().Where(d => d.DocumentId == documentId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
    }

    private async Task<T> ReadAsync<T>(Func<TContext, CancellationToken, Task<T>> action, CancellationToken ct)
    {
        await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
        TContext ctx = scope.ServiceProvider.GetRequiredService<TContext>();
        return await action(ctx, ct).ConfigureAwait(false);
    }

    private async Task<T> ExecuteInTransactionAsync<T>(Func<TContext, CancellationToken, Task<T>> action, CancellationToken ct)
    {
        await using AsyncServiceScope outer = _scopeFactory.CreateAsyncScope();
        TContext strategyContext = outer.ServiceProvider.GetRequiredService<TContext>();
        var strategy = strategyContext.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(async token =>
        {
            // A fresh scope per attempt guarantees no tracked state survives a retry.
            await using AsyncServiceScope scope = _scopeFactory.CreateAsyncScope();
            TContext ctx = scope.ServiceProvider.GetRequiredService<TContext>();
            await using var tx = await ctx.Database.BeginTransactionAsync(token).ConfigureAwait(false);
            T result = await action(ctx, token).ConfigureAwait(false);
            await tx.CommitAsync(token).ConfigureAwait(false);
            return result;
        }, ct).ConfigureAwait(false);
    }

    private static string? Clean(string? value) =>
        value is not null && value.Contains('\0') ? value.Replace("\0", string.Empty, StringComparison.Ordinal) : value;

    private static DateTime ToUtc(DateTimeOffset value) => value.UtcDateTime;

    private static DateTimeOffset FromUtc(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static string SerializeMap(IReadOnlyDictionary<string, string>? map) =>
        map is null || map.Count == 0 ? "{}" : JsonSerializer.Serialize(map);

    private static string SerializeList(IReadOnlyList<string>? list) =>
        list is null || list.Count == 0 ? "[]" : JsonSerializer.Serialize(list);

    private static IReadOnlyDictionary<string, string> DeserializeMap(string json)
    {
        Dictionary<string, string>? map = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
        return map is null || map.Count == 0
            ? FrozenDictionary<string, string>.Empty
            : map.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static string[] DeserializeList(string json) =>
        JsonSerializer.Deserialize<string[]>(json) ?? [];

    private static LectioDocumentEntity ToEntity(StoredDocumentRecord d) => new()
    {
        DocumentId = d.DocumentId,
        KnowledgeBaseId = d.KnowledgeBaseId,
        FileName = Clean(d.FileName)!,
        FileExtension = Clean(d.FileExtension)!,
        DocumentKind = (int)d.DocumentKind,
        ContentHash = d.ContentHash,
        ChunkCount = d.ChunkCount,
        CreatedAtUtc = ToUtc(d.CreatedAt),
        UpdatedAtUtc = ToUtc(d.UpdatedAt),
        MetadataJson = SerializeMap(d.Metadata),
        WarningsJson = SerializeList(d.Warnings),
    };

    private static StoredDocumentRecord ToRecord(LectioDocumentEntity e) => new()
    {
        DocumentId = e.DocumentId,
        KnowledgeBaseId = e.KnowledgeBaseId,
        FileName = e.FileName,
        FileExtension = e.FileExtension,
        DocumentKind = (DocumentKind)e.DocumentKind,
        ContentHash = e.ContentHash,
        ChunkCount = e.ChunkCount,
        CreatedAt = FromUtc(e.CreatedAtUtc),
        UpdatedAt = FromUtc(e.UpdatedAtUtc),
        Metadata = DeserializeMap(e.MetadataJson),
        Warnings = DeserializeList(e.WarningsJson),
    };

    private static LectioSectionEntity ToEntity(string documentId, StoredSectionRecord s) => new()
    {
        DocumentId = documentId,
        SectionIndex = s.SectionIndex,
        PageOrSheetKey = Clean(s.PageOrSheetKey)!,
        Title = Clean(s.Title),
        HeadingPathJson = SerializeList(s.HeadingPath),
        PageNumber = s.PageNumber,
        SlideNumber = s.SlideNumber,
        SheetName = Clean(s.SheetName),
        Content = Clean(s.Content)!,
        MetadataJson = SerializeMap(s.Metadata),
    };

    /// <inheritdoc />
    public async Task<IReadOnlyList<StoredSectionSummary>> ListSectionsAsync(
        string documentId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);

        return await ReadAsync<IReadOnlyList<StoredSectionSummary>>(async (ctx, ct) =>
        {
            // Projection: the content column is measured by the database and never transferred.
            var rows = await ctx.Set<LectioSectionEntity>().AsNoTracking()
                .Where(s => s.DocumentId == documentId)
                .OrderBy(s => s.SectionIndex)
                .Select(s => new
                {
                    s.SectionIndex,
                    s.PageOrSheetKey,
                    s.Title,
                    s.HeadingPathJson,
                    s.PageNumber,
                    s.SlideNumber,
                    s.SheetName,
                    ContentLength = s.Content.Length,
                })
                .ToListAsync(ct).ConfigureAwait(false);

            return rows.Select(r => new StoredSectionSummary
            {
                SectionIndex = r.SectionIndex,
                PageOrSheetKey = r.PageOrSheetKey,
                Title = r.Title,
                HeadingPath = DeserializeList(r.HeadingPathJson),
                PageNumber = r.PageNumber,
                SlideNumber = r.SlideNumber,
                SheetName = r.SheetName,
                ContentLength = r.ContentLength,
            }).ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<StoredSectionRecord?> GetSectionByIndexAsync(
        string documentId,
        int sectionIndex,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(documentId);
        ArgumentOutOfRangeException.ThrowIfNegative(sectionIndex);

        return await ReadAsync(async (ctx, ct) =>
        {
            LectioSectionEntity? row = await ctx.Set<LectioSectionEntity>().AsNoTracking()
                .FirstOrDefaultAsync(s => s.DocumentId == documentId && s.SectionIndex == sectionIndex, ct)
                .ConfigureAwait(false);
            return row is null ? null : ToRecord(row);
        }, cancellationToken).ConfigureAwait(false);
    }

    private static StoredSectionRecord ToRecord(LectioSectionEntity e) => new()
    {
        DocumentId = e.DocumentId,
        SectionIndex = e.SectionIndex,
        PageOrSheetKey = e.PageOrSheetKey,
        Title = e.Title,
        HeadingPath = DeserializeList(e.HeadingPathJson),
        PageNumber = e.PageNumber,
        SlideNumber = e.SlideNumber,
        SheetName = e.SheetName,
        Content = e.Content,
        Metadata = DeserializeMap(e.MetadataJson),
    };
}
