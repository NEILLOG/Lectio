using Lectio.Abstractions;

namespace Lectio.Parsers.OpenSource.Internal;

internal static class StreamReadHelper
{
    private const int CopyBufferSize = 81_920;

    public static async Task<byte[]> ReadBytesWithLimitAsync(
        Stream content,
        long maxFileSizeBytes,
        string fileName,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxFileSizeBytes, 0L);

        if (!content.CanRead)
        {
            throw new ArgumentException("Input stream must be readable.", nameof(content));
        }

        if (content.CanSeek)
        {
            long remainingBytes = content.Length - content.Position;
            if (remainingBytes > maxFileSizeBytes)
            {
                throw CreateFileTooLargeException(fileName, maxFileSizeBytes);
            }
        }

        using var bufferStream = content.CanSeek
            ? new MemoryStream((int)Math.Min(content.Length - content.Position, maxFileSizeBytes))
            : new MemoryStream();

        byte[] chunk = new byte[CopyBufferSize];
        long totalRead = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            int bytesRead = await content.ReadAsync(chunk.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (bytesRead == 0)
            {
                break;
            }

            totalRead += bytesRead;
            if (totalRead > maxFileSizeBytes)
            {
                throw CreateFileTooLargeException(fileName, maxFileSizeBytes);
            }

            bufferStream.Write(chunk, 0, bytesRead);
        }

        return bufferStream.ToArray();
    }

    private static LectioException CreateFileTooLargeException(string fileName, long maxFileSizeBytes) =>
        new(
            LectioErrorCodes.FileTooLarge,
            $"Input exceeds the maximum allowed size of {maxFileSizeBytes} bytes.",
            isTransient: false,
            stage: LectioStage.Reading);
}
