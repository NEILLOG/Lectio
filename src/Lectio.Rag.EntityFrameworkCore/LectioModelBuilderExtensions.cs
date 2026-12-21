using Microsoft.EntityFrameworkCore;

namespace Lectio.Rag.EntityFrameworkCore;

/// <summary>
/// Model-building extensions that merge the Lectio document store tables into a caller-owned DbContext.
/// </summary>
public static class LectioModelBuilderExtensions
{
    /// <summary>
    /// Maps the Lectio document, section and chunk entities. Call from <c>OnModelCreating</c>; the
    /// application's own migrations then own the tables. This package ships no migrations.
    /// </summary>
    /// <param name="modelBuilder">The model builder of the application's DbContext.</param>
    /// <param name="schema">Optional database schema for all three tables.</param>
    /// <param name="tablePrefix">Prefix for table names (<c>{prefix}documents</c>, <c>{prefix}sections</c>, <c>{prefix}chunks</c>).</param>
    /// <returns>The same <paramref name="modelBuilder"/> for chaining.</returns>
    public static ModelBuilder ApplyLectioDocumentStore(
        this ModelBuilder modelBuilder,
        string? schema = null,
        string tablePrefix = "lectio_")
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentNullException.ThrowIfNull(tablePrefix);

        // Timestamps are stored as UTC DateTime so providers (notably PostgreSQL timestamptz) accept them
        // and ordering/Max stay server-side translatable.
        Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTime, DateTime> utc = new(
            v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(),
            v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

        modelBuilder.Entity<LectioDocumentEntity>(b =>
        {
            b.ToTable(tablePrefix + "documents", schema);
            b.HasKey(e => e.DocumentId);
            b.Property(e => e.DocumentId).HasMaxLength(256);
            b.Property(e => e.KnowledgeBaseId).HasMaxLength(256).IsRequired();
            b.Property(e => e.FileName).IsRequired();
            b.Property(e => e.FileExtension).IsRequired();
            b.Property(e => e.ContentHash).HasMaxLength(256);
            b.Property(e => e.CreatedAtUtc).HasConversion(utc);
            b.Property(e => e.UpdatedAtUtc).HasConversion(utc);
            b.Property(e => e.MetadataJson).IsRequired();
            b.Property(e => e.WarningsJson).IsRequired();
            b.HasIndex(e => e.KnowledgeBaseId).HasDatabaseName($"ix_{tablePrefix}documents_kb");
            b.HasMany(e => e.Sections).WithOne(s => s.Document).HasForeignKey(s => s.DocumentId).OnDelete(DeleteBehavior.Cascade);
            b.HasMany(e => e.Chunks).WithOne(c => c.Document).HasForeignKey(c => c.DocumentId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<LectioSectionEntity>(b =>
        {
            b.ToTable(tablePrefix + "sections", schema);
            b.HasKey(e => new { e.DocumentId, e.SectionIndex });
            b.Property(e => e.DocumentId).HasMaxLength(256);
            b.Property(e => e.PageOrSheetKey).IsRequired();
            b.Property(e => e.Content).IsRequired();
            b.Property(e => e.HeadingPathJson).IsRequired();
            b.Property(e => e.MetadataJson).IsRequired();
        });

        modelBuilder.Entity<LectioChunkEntity>(b =>
        {
            b.ToTable(tablePrefix + "chunks", schema);
            b.HasKey(e => new { e.DocumentId, e.Ordinal });
            b.Property(e => e.DocumentId).HasMaxLength(256);
            b.Property(e => e.ChunkId).HasMaxLength(512).IsRequired();
        });

        return modelBuilder;
    }
}
