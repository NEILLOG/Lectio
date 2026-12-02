using System.Net;

namespace Lectio.Rag;

internal static class HttpRetryHelper
{
    public static bool IsTransientStatusCode(HttpStatusCode statusCode)
    {
        int code = (int)statusCode;
        return statusCode == HttpStatusCode.TooManyRequests || (code >= 500 && code <= 599);
    }

    public static TimeSpan ComputeBackoffDelay(TimeSpan baseDelay, int attempt)
    {
        if (baseDelay <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        int exponent = Math.Min(attempt, 10);
        long multiplier = 1L << exponent;
        return TimeSpan.FromTicks(baseDelay.Ticks * multiplier);
    }

    public static string TruncateForDiagnostics(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return "<empty>";
        }

        const int maxLength = 512;
        string trimmed = body.Trim();
        return trimmed.Length <= maxLength ? trimmed : string.Concat(trimmed.AsSpan(0, maxLength), "...");
    }

    public static Uri ValidateHttpEndpoint(string endpoint, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint, parameterName);

        if (!Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException($"Endpoint '{endpoint}' must be an absolute HTTP or HTTPS URI.", parameterName);
        }

        return uri;
    }
}
