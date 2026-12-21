using Lectio.Rag.Abstractions;

namespace Lectio.Rag.EntityFrameworkCore.Tests;

public sealed class InMemoryDocumentStoreContractTests : DocumentStoreContractTests
{
    protected override IDocumentStore Store { get; } = new InMemoryDocumentStore();
}
