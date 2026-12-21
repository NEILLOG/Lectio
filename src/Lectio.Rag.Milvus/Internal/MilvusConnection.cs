using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.Sockets;

using Grpc.Core;

using Lectio.Abstractions;

using Milvus.Client;

namespace Lectio.Rag;

/// <summary>Owns the lazily created client and applies timeouts and error mapping to every request.</summary>
internal sealed class MilvusConnection(MilvusVectorStoreOptions options, Func<IMilvusGateway> gatewayFactory) : IDisposable
{
    public const int CollectionNotLoadedCode = 101;

    private readonly Lazy<IMilvusGateway> _gateway = new(gatewayFactory);
    private int _disposed;

    // Whether each known collection has the optional fields; avoids a describe call per operation.
    private readonly ConcurrentDictionary<string, bool> _optionalFields = new(StringComparer.Ordinal);

    public bool? GetOptionalFields(string collection) =>
        _optionalFields.TryGetValue(collection, out bool value) ? value : null;

    public void SetOptionalFields(string collection, bool present) => _optionalFields[collection] = present;

    public void ForgetCollection(string collection) => _optionalFields.TryRemove(collection, out _);

    public MilvusVectorStoreOptions Options => options;

    public void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, typeof(LectioMilvusVectorStore));

    public Task RunAsync(
        LectioStage stage, string operation, Func<IMilvusGateway, CancellationToken, Task> call, CancellationToken cancellationToken) =>
        RunAsync(
            stage,
            operation,
            async (gateway, token) =>
            {
                await call(gateway, token).ConfigureAwait(false);
                return true;
            },
            cancellationToken);

    public async Task<T> RunAsync<T>(
        LectioStage stage, string operation, Func<IMilvusGateway, CancellationToken, Task<T>> call, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.RequestTimeout);

        try
        {
            return await call(_gateway.Value, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested && Classify(ex) == Failure.Unavailable)
        {
            throw new OperationCanceledException($"The Milvus {operation} operation was canceled.", ex, cancellationToken);
        }
        catch (Exception ex) when (Classify(ex) is { } kind)
        {
            // The server's message can quote filter values or row data, so it is only kept as the inner exception.
            throw kind == Failure.Unavailable
                ? Unavailable(stage, operation, ex)
                : new LectioException(
                    LectioErrorCodes.VectorStoreFailed,
                    $"Milvus rejected the {operation} operation ({Describe(ex)}).",
                    stage: stage,
                    innerException: ex);
        }
    }

    public static LectioException Unavailable(LectioStage stage, string operation, Exception? inner) => new(
        LectioErrorCodes.VectorStoreUnavailable,
        $"Milvus is unavailable or timed out during the {operation} operation.",
        isTransient: true,
        stage: stage,
        innerException: inner);

    public static bool IsMilvusCode(Exception? exception, int code) =>
        exception is MilvusException milvus && (int)milvus.ErrorCode == code;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0 && _gateway.IsValueCreated)
        {
            _gateway.Value.Dispose();
        }
    }

    private static Failure? Classify(Exception ex) => ex switch
    {
        MilvusException milvus => IsTransient((int)milvus.ErrorCode) ? Failure.Unavailable : Failure.Rejected,
        RpcException { StatusCode: StatusCode.Unavailable or StatusCode.DeadlineExceeded or StatusCode.Cancelled or StatusCode.Aborted } => Failure.Unavailable,
        RpcException rpc => IsConnectionFailure(rpc.Status.DebugException) ? Failure.Unavailable : Failure.Rejected,
        OperationCanceledException or TimeoutException => Failure.Unavailable,
        _ => IsConnectionFailure(ex) ? Failure.Unavailable : null,
    };

    private static bool IsConnectionFailure(Exception? ex) => ex is HttpRequestException or IOException or SocketException;

    // Server codes from Milvus pkg/util/merr (stable across 2.4 and 2.6); Milvus.Client only names a few of them.
    private static bool IsTransient(int code) => code is
        1 or 2 or 4 or 8 or 12 // service not ready, unavailable, too many requests, rate limited, insufficient resources
        or 103 or 106 or 110 or 202 // collection or partition still loading or recovering
        or 305 or 401 or 503 or 505 or 507 // resource group, replica, or channel temporarily unavailable
        or 902 or 903 or 905 // node offline, lacking, or unavailable
        or 1002 or 1003 or 1807 or 2200 // truncated read, throttled storage, request limiter, inconsistent requery
        or 10000 or 10001; // canceled or timed out on the server

    private static string Describe(Exception ex) => ex switch
    {
        MilvusException milvus => $"code {(int)milvus.ErrorCode}",
        RpcException rpc => $"gRPC status {rpc.StatusCode}",
        _ => ex.GetType().Name,
    };

    private enum Failure
    {
        Unavailable,
        Rejected,
    }
}
