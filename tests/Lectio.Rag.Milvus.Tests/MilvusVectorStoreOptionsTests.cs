using Lectio.Rag;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.VectorData;

using Milvus.Client;

namespace Lectio.Rag.Milvus.Tests;

public sealed class MilvusVectorStoreOptionsTests
{
    public static TheoryData<Action<MilvusVectorStoreOptions>> InvalidOptions => new()
    {
        o => o.Host = "",
        o => o.Host = "http://localhost",
        o => o.Host = "localhost:19530",
        o => o.Port = 0,
        o => o.Username = "user",
        o => o.Password = "s3cret",
        o => (o.Username, o.Password, o.Token) = ("user", "s3cret", "s3cret"),
        o => o.DistanceFunction = DistanceFunction.ManhattanDistance,
        o => o.IndexKind = "unknown",
        o => o.HnswM = 1,
        o => o.HnswEfConstruction = 0,
        o => o.HnswEfSearch = 0,
        o => o.MaxIdentifierLength = 0,
        o => o.MaxTextLength = 65_536,
        o => o.BatchSize = 16_385,
        o => o.SearchConsistencyLevel = ConsistencyLevel.Customized,
        o => o.RequestTimeout = TimeSpan.Zero,
        o => o.LoadTimeout = TimeSpan.MaxValue,
    };

    [Theory]
    [MemberData(nameof(InvalidOptions), DisableDiscoveryEnumeration = true)]
    public void InvalidOptionsAreRejectedOnConstruction(Action<MilvusVectorStoreOptions> configure)
    {
        MilvusVectorStoreOptions options = new() { Host = "localhost" };
        configure(options);

        Exception? ex = Record.Exception(() => new LectioMilvusVectorStore(options));

        Assert.True(ex is ArgumentException or NotSupportedException, ex?.GetType().Name);
        Assert.DoesNotContain("s3cret", ex!.Message);
    }

    [Fact]
    public void UseMilvusVectorStoreReplacesSingletonWithoutConnecting()
    {
        ServiceCollection services = new();
        ILectioRagBuilder builder = services.AddLectioRag().UseInMemoryStores();

        Assert.Same(builder, builder.UseMilvusVectorStore(o => (o.Host, o.Token) = ("milvus.example.test", "token")));

        using ServiceProvider provider = services.BuildServiceProvider();
        Assert.Single(services, d => d.ServiceType == typeof(VectorStore));
        Assert.IsType<LectioMilvusVectorStore>(provider.GetRequiredService<VectorStore>());
        Assert.Same(provider.GetRequiredService<VectorStore>(), provider.GetRequiredService<VectorStore>());
    }
}
