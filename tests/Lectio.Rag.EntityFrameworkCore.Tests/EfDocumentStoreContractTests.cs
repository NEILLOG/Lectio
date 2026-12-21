using Lectio.Rag.Abstractions;

namespace Lectio.Rag.EntityFrameworkCore.Tests;

public sealed class EfDocumentStoreContractTests : DocumentStoreContractTests, IDisposable
{
    private readonly SqliteHarness _harness = new();

    protected override IDocumentStore Store => _harness.Store;

    public void Dispose() => _harness.Dispose();
}
