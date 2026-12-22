using System.IO;

namespace STranslate.Core;

internal sealed class HttpStreamLineReader(TimeSpan idleTimeout, CancellationToken cancellationToken) : IDisposable
{
    private CancellationTokenSource? _timeout;

    internal async Task<string?> ReadLineAsync(StreamReader reader)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (idleTimeout == Timeout.InfiniteTimeSpan)
            return await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);

        _timeout ??= CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _timeout.CancelAfter(idleTimeout);

        try
        {
            return await reader.ReadLineAsync(_timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"No stream data received within {idleTimeout}.", ex);
        }
        finally
        {
            // 渲染上一段译文的时间不属于网络等待。
            _timeout.CancelAfter(Timeout.InfiniteTimeSpan);
        }
    }

    public void Dispose() => _timeout?.Dispose();
}
