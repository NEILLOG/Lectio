using System.Data.Common;
using System.Net;
using System.Net.Sockets;

using Lectio.Abstractions;

namespace Lectio.Rag;

/// <summary>
/// External dependency a pipeline step talks to; selects the error code of a failure.
/// </summary>
internal enum RagDependency
{
    Parser,
    Embedding,
    VectorStore,
    DocumentStore,
}

/// <summary>
/// Runs pipeline steps and converts their failures into <see cref="LectioException"/>.
/// </summary>
internal static class RagOperation
{
    public static async Task<T> RunAsync<T>(
        RagDependency dependency,
        LectioStage stage,
        Func<Task<T>> operation,
        CancellationToken cancellationToken)
    {
        try
        {
            return await operation().ConfigureAwait(false);
        }
        catch (Exception ex) when (!IsPassThrough(ex, cancellationToken))
        {
            // Database and gRPC drivers may report a cancelled call with their own exception type.
            if (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException("The operation was canceled.", ex, cancellationToken);
            }

            throw Wrap(dependency, stage, ex);
        }
    }

    public static Task RunAsync(
        RagDependency dependency,
        LectioStage stage,
        Func<Task> operation,
        CancellationToken cancellationToken) =>
        RunAsync(
            dependency,
            stage,
            async () =>
            {
                await operation().ConfigureAwait(false);
                return true;
            },
            cancellationToken);

    /// <summary>
    /// Determines whether retrying may help. Only called when the caller did not cancel,
    /// so any cancellation in the chain is an internal timeout.
    /// </summary>
    public static bool IsTransient(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case LectioException lectio:
                    return lectio.IsTransient;
                case HttpRequestException { StatusCode: { } statusCode }:
                    return statusCode == HttpStatusCode.RequestTimeout || HttpRetryHelper.IsTransientStatusCode(statusCode);
                case HttpRequestException or HttpIOException or SocketException or TimeoutException or OperationCanceledException:
                case DbException { IsTransient: true }:
                    return true;
                case AggregateException aggregate:
                    return aggregate.InnerExceptions.Any(IsTransient);
            }
        }

        return false;
    }

    private static bool IsPassThrough(Exception exception, CancellationToken cancellationToken) =>
        exception is LectioException or ArgumentException or NotSupportedException ||
        (exception is OperationCanceledException && cancellationToken.IsCancellationRequested);

    private static LectioException Wrap(RagDependency dependency, LectioStage stage, Exception exception)
    {
        bool isTransient = IsTransient(exception);

        (string code, string message) = dependency switch
        {
            RagDependency.Embedding when isTransient =>
                (LectioErrorCodes.EmbeddingUnavailable, "The embedding service is unavailable or timed out."),
            RagDependency.Embedding =>
                (LectioErrorCodes.EmbeddingFailed, "The embedding service rejected the request or returned an invalid response."),
            RagDependency.VectorStore when isTransient =>
                (LectioErrorCodes.VectorStoreUnavailable, "The vector store is unavailable or timed out."),
            RagDependency.VectorStore =>
                (LectioErrorCodes.VectorStoreFailed, "The vector store operation failed."),
            RagDependency.DocumentStore =>
                (LectioErrorCodes.DocumentStoreFailed, "The document store operation failed."),
            _ => (LectioErrorCodes.ParseFailed, "Parsing or chunking the document failed."),
        };

        return new LectioException(code, message, isTransient, stage, exception);
    }
}
