using System.IO;

namespace STranslate.Core;

internal sealed class OwnedStream(Stream inner, params IDisposable[] owners) : Stream
{
    private Stream? _inner = inner;
    private IDisposable[]? _owners = owners;

    public override bool CanRead => _inner?.CanRead ?? false;
    public override bool CanSeek => _inner?.CanSeek ?? false;
    public override bool CanWrite => _inner?.CanWrite ?? false;
    public override long Length => Inner.Length;
    public override long Position { get => Inner.Position; set => Inner.Position = value; }
    private Stream Inner => _inner ?? throw new ObjectDisposedException(nameof(OwnedStream));

    public override void Flush() => Inner.Flush();
    public override int Read(byte[] buffer, int offset, int count) => Inner.Read(buffer, offset, count);
    public override int Read(Span<byte> buffer) => Inner.Read(buffer);
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        Inner.ReadAsync(buffer, cancellationToken);
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        Inner.ReadAsync(buffer, offset, count, cancellationToken);
    public override long Seek(long offset, SeekOrigin origin) => Inner.Seek(offset, origin);
    public override void SetLength(long value) => Inner.SetLength(value);
    public override void Write(byte[] buffer, int offset, int count) => Inner.Write(buffer, offset, count);
    public override void Write(ReadOnlySpan<byte> buffer) => Inner.Write(buffer);
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
        Inner.WriteAsync(buffer, cancellationToken);
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        Inner.WriteAsync(buffer, offset, count, cancellationToken);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try
            {
                Interlocked.Exchange(ref _inner, null)?.Dispose();
            }
            finally
            {
                DisposeOwners();
            }
        }

        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        var stream = Interlocked.Exchange(ref _inner, null);
        var owned = Interlocked.Exchange(ref _owners, null);
        try
        {
            if (stream != null)
                await stream.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            DisposeOwners(owned);
            GC.SuppressFinalize(this);
        }
    }

    private void DisposeOwners() => DisposeOwners(Interlocked.Exchange(ref _owners, null));

    private static void DisposeOwners(IDisposable[]? owners)
    {
        if (owners == null)
            return;

        Exception? firstException = null;
        foreach (var owner in owners)
        {
            try
            {
                owner.Dispose();
            }
            catch (Exception ex)
            {
                firstException ??= ex;
            }
        }

        if (firstException != null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(firstException).Throw();
    }
}
