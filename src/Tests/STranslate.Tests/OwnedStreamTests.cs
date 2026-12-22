using STranslate.Core;

namespace STranslate.Tests;

public class OwnedStreamTests
{
    [Fact]
    public void DisposeReleasesInnerStreamAndOwnersOnce()
    {
        var inner = new MemoryStream([1, 2, 3]);
        var owner = new TrackingDisposable();
        var stream = new OwnedStream(inner, owner);

        stream.Dispose();
        stream.Dispose();

        Assert.False(inner.CanRead);
        Assert.Equal(1, owner.DisposeCount);
        Assert.Throws<ObjectDisposedException>(() => stream.ReadByte());
    }

    [Fact]
    public async Task DisposeAsyncReleasesInnerStreamAndOwnersOnce()
    {
        var inner = new MemoryStream([1, 2, 3]);
        var owner = new TrackingDisposable();
        var stream = new OwnedStream(inner, owner);

        await stream.DisposeAsync();
        await stream.DisposeAsync();

        Assert.False(inner.CanRead);
        Assert.Equal(1, owner.DisposeCount);
    }

    [Fact]
    public void DisposeContinuesReleasingOwnersAfterOneFails()
    {
        var inner = new MemoryStream([1]);
        var expected = new InvalidOperationException("dispose failed");
        var laterOwner = new TrackingDisposable();
        var stream = new OwnedStream(inner, new ThrowingDisposable(expected), laterOwner);

        Assert.Same(expected, Assert.Throws<InvalidOperationException>(() => stream.Dispose()));

        Assert.False(inner.CanRead);
        Assert.Equal(1, laterOwner.DisposeCount);
    }

    private sealed class TrackingDisposable : IDisposable
    {
        public int DisposeCount { get; private set; }
        public void Dispose() => DisposeCount++;
    }

    private sealed class ThrowingDisposable(Exception exception) : IDisposable
    {
        public void Dispose() => throw exception;
    }

}
