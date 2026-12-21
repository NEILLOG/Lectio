using Lectio.Rag.Abstractions;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Lectio.Rag.EntityFrameworkCore.Tests;

/// <summary>Application-style DbContext that merges the Lectio tables into its own model.</summary>
public sealed class TestDbContext(DbContextOptions<TestDbContext> options, FailureSwitch failure, TestModelOptions model)
    : DbContext(options)
{
    public TestModelOptions ModelOptions => model;

    public DbSet<LectioDocumentEntity> Documents => Set<LectioDocumentEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyLectioDocumentStore(model.Schema, model.Prefix);
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        if (failure.FailNextSave)
        {
            failure.FailNextSave = false;
            throw failure.Transient ? new TransientTestException() : new InvalidOperationException("simulated failure");
        }

        return base.SaveChangesAsync(cancellationToken);
    }
}

public sealed class FailureSwitch
{
    public bool FailNextSave { get; set; }

    public bool Transient { get; set; }
}

public sealed record TestModelOptions(string? Schema = null, string Prefix = "lectio_");

/// <summary>Owns a shared in-memory SQLite connection plus the service provider using it.</summary>
public sealed class SqliteHarness : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly ServiceProvider _provider;

    public SqliteHarness(TestModelOptions? model = null, bool retry = false)
    {
        _connection.Open();
        ServiceCollection services = new();
        services.AddSingleton<FailureSwitch>();
        services.AddSingleton(model ?? new TestModelOptions());
        services.AddDbContext<TestDbContext>(o => o
            .UseSqlite(_connection, o =>
            {
                if (retry)
                {
                    o.ExecutionStrategy(d => new RetryingTestStrategy(d));
                }
            })
            .ReplaceService<IModelCacheKeyFactory, TestModelCacheKeyFactory>());
        new LectioRagBuilder(services).UseEfDocumentStore<TestDbContext>();
        _provider = services.BuildServiceProvider();

        using IServiceScope scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<TestDbContext>().Database.EnsureCreated();
    }

    public IServiceProvider Services => _provider;

    public FailureSwitch Failure => _provider.GetRequiredService<FailureSwitch>();

    public IDocumentStore Store => _provider.GetRequiredService<IDocumentStore>();

    public SqliteConnection Connection => _connection;

    public void Dispose()
    {
        _provider.Dispose();
        _connection.Dispose();
    }
}

/// <summary>Keeps the per-test schema/prefix variations from sharing one cached model.</summary>
internal sealed class TestModelCacheKeyFactory : IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime) =>
        context is TestDbContext c ? (typeof(TestDbContext), c.ModelOptions, designTime) : (context.GetType(), designTime);
}

public sealed class TransientTestException : Exception;

/// <summary>Retrying strategy (RetriesOnFailure = true) that treats <see cref="TransientTestException"/> as transient.</summary>
internal sealed class RetryingTestStrategy(ExecutionStrategyDependencies dependencies)
    : ExecutionStrategy(dependencies, 3, TimeSpan.FromMilliseconds(5))
{
    protected override bool ShouldRetryOn(Exception exception) => exception is TransientTestException;
}
