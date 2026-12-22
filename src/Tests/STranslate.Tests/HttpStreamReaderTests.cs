using STranslate.Core;
using STranslate.Plugin;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net.Http;
using System.Text;

namespace STranslate.Tests;

public class HttpStreamReaderTests
{
    [Fact]
    public async Task ConsumerWorkDoesNotCountAsNetworkIdleTime()
    {
        using var input = new StreamReader(new SingleLineThenHangingStream("one\n", "two\n"));
        using var lines = new HttpStreamLineReader(TimeSpan.FromMilliseconds(50), default);
        Assert.Equal("one", await lines.ReadLineAsync(input));
        await Task.Delay(150);
        Assert.Equal("two", await lines.ReadLineAsync(input));
    }

    [Fact]
    public async Task NamedAndDefaultPostPreserveRawJsonAndDecodeBytes()
    {
        using var handler = new EchoHandler();
        var http = new HttpService(handler, NullLogger<HttpService>.Instance);
        const string json = """{"text":"hello"}""";
        const string url = "https://example.test/";
        var options = new Options { Timeout = TimeSpan.FromSeconds(2) };
        Assert.Equal(json, await http.PostAsync(url, (object)json, options));
        Assert.Equal(json, await http.PostAsync("custom", url, json, options));
        Assert.Equal(json, await http.PostAsync("custom", url, new { Text = "hello" }, options));
        byte[] bytes = [0, 255, 17];
        Assert.Equal(bytes, await http.PostAsBytesAsync("custom", url, bytes, options));
        Assert.Equal("ok", await http.GetAsync(url, options));
        Assert.Equal("ok"u8.ToArray(), await http.GetAsBytesAsync(url, options));
        Assert.Equal("text=hello+world", await http.PostFormAsync(url, new() { ["text"] = "hello world" }, options));
    }

    [Fact]
    public async Task StreamSkipsHeartbeatsAndStopsBeforePublishingBufferedLinesAfterCancel()
    {
        using var handler = new EchoHandler();
        var http = new HttpService(handler, NullLogger<HttpService>.Instance);
        var options = new Options { Timeout = TimeSpan.FromSeconds(2) };
        using var stop = new CancellationTokenSource();
        var lines = new List<string>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            http.StreamPostAsync("https://example.test/", "\nfirst\n\nsecond\n", line =>
            {
                lines.Add(line);
                stop.Cancel();
            }, options, stop.Token));
        Assert.Equal(["first"], lines);
        await foreach (var line in http.StreamPostAsyncEnumerable("https://example.test/", (object)"\nsecond\n", options))
            lines.Add(line);
        Assert.Equal(["first", "second"], lines);
    }

    [Fact]
    public async Task BinaryRequestFailurePreservesServerStatusAndDetails()
    {
        using var handler = new EchoHandler(System.Net.HttpStatusCode.TooManyRequests);
        var http = new HttpService(handler, NullLogger<HttpService>.Instance);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => http.PostAsBytesAsync(
            "custom", "https://example.test/", "limit", new Options { Timeout = TimeSpan.FromSeconds(2) }));
        Assert.Equal(System.Net.HttpStatusCode.TooManyRequests, error.StatusCode);
        Assert.Contains("limit", error.Message);
    }

    private sealed class EchoHandler(System.Net.HttpStatusCode status = System.Net.HttpStatusCode.OK) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            new(status) { Content = request.Content == null ? new StringContent("ok") :
                new ByteArrayContent(await request.Content.ReadAsByteArrayAsync(token)) };
    }

    [Fact]
    public async Task ReadLineUsesIdleTimeoutAndPreservesCallerCancellation()
    {
        using var reader = new StreamReader(new SingleLineThenHangingStream("chunk\n"), Encoding.UTF8);
        var timeout = TimeSpan.FromMilliseconds(50);
        using var lineReader = new HttpStreamLineReader(timeout, CancellationToken.None);

        Assert.Equal("chunk", await lineReader.ReadLineAsync(reader));
        await Assert.ThrowsAsync<TimeoutException>(
            () => lineReader.ReadLineAsync(reader));

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        using var cancelledReader = new StreamReader(new SingleLineThenHangingStream(string.Empty), Encoding.UTF8);
        using var cancelledLineReader = new HttpStreamLineReader(TimeSpan.FromSeconds(5), cancellation.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => cancelledLineReader.ReadLineAsync(cancelledReader));
    }

    private sealed class SingleLineThenHangingStream(string line, string? next = null) : Stream
    {
        private readonly byte[] _data = Encoding.UTF8.GetBytes(line);
        private int _read;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var index = _read++;
            if (_data.Length > 0 && index == 0)
            {
                var length = Math.Min(buffer.Length, _data.Length);
                _data.AsMemory(0, length).CopyTo(buffer);
                return ValueTask.FromResult(length);
            }

            if (next != null && index == 1)
                return ValueTask.FromResult(Encoding.UTF8.GetBytes(next, buffer.Span));
            return new ValueTask<int>(WaitForCancellationAsync(cancellationToken));
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        private static async Task<int> WaitForCancellationAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }
}
