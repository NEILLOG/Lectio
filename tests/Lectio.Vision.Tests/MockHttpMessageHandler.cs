using System.Collections.Concurrent;

namespace Lectio.Vision.Tests;

internal sealed record CapturedHttpRequest(
    HttpMethod Method,
    Uri? RequestUri,
    string? AuthorizationHeader,
    string Body);

internal sealed class MockHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CapturedHttpRequest, CancellationToken, Task<HttpResponseMessage>> _handler;
    private readonly ConcurrentQueue<CapturedHttpRequest> _requests = new();
    private int _callCount;
    private int _activeCount;
    private int _maxObservedConcurrency;

    public MockHttpMessageHandler(
        Func<HttpRequestMessage, CapturedHttpRequest, CancellationToken, Task<HttpResponseMessage>> handler)
    {
        _handler = handler;
    }

    public int CallCount => Volatile.Read(ref _callCount);

    public int MaxObservedConcurrency => Volatile.Read(ref _maxObservedConcurrency);

    public IReadOnlyList<CapturedHttpRequest> Requests => _requests.ToArray();

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _callCount);
        int currentActive = Interlocked.Increment(ref _activeCount);
        UpdateMaxConcurrency(currentActive);

        try
        {
            string body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            CapturedHttpRequest captured = new(
                request.Method,
                request.RequestUri,
                request.Headers.Authorization?.ToString(),
                body);

            _requests.Enqueue(captured);
            return await _handler(request, captured, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Decrement(ref _activeCount);
        }
    }

    private void UpdateMaxConcurrency(int currentActive)
    {
        while (true)
        {
            int observed = Volatile.Read(ref _maxObservedConcurrency);
            if (currentActive <= observed)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref _maxObservedConcurrency, currentActive, observed) == observed)
            {
                return;
            }
        }
    }
}
