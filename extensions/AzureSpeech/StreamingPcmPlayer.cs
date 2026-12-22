using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.Wave;

namespace STranslate.Plugin.Tts.AzureSpeech;

public sealed class StreamingPcmPlayer : IDisposable
{
    private readonly BufferedWaveProvider _buffer = new(new WaveFormat(24000, 16, 1));
    private readonly IWavePlayer _output;
    private readonly Stopwatch _clock;
    private readonly TaskCompletionSource<Exception?> _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _started;
    private bool _prepared;
    private bool _completed;
    private bool _disposed;
    private const int PrebufferBytes = 5760;
    public long PlaybackStartedMs { get; private set; } = -1;
    public long DevicePreparedMs { get; private set; } = -1;
    private readonly object _deviceSync = new();
    public bool IsPlaying { get { lock (_deviceSync) return !_disposed && _started && _output.PlaybackState == PlaybackState.Playing; } }
    public bool IsPaused { get { lock (_deviceSync) return !_disposed && _started && _output.PlaybackState == PlaybackState.Paused; } }
    public event EventHandler? PlaybackStateChanged;

    public StreamingPcmPlayer(IWavePlayer? output = null, Stopwatch? clock = null)
    {
        _output = output ?? new WaveOutEvent { DesiredLatency = 80, NumberOfBuffers = 3 };
        _clock = clock ?? Stopwatch.StartNew();
        _output.PlaybackStopped += OnStopped;
    }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> audio, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_completed || audio.Length % 2 != 0) throw new InvalidOperationException("无效的 PCM 写入。");
        if (!MemoryMarshal.TryGetArray(audio, out ArraySegment<byte> source)) source = new ArraySegment<byte>(audio.ToArray());
        for (var offset = 0; offset < source.Count;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(8192, source.Count - offset);
            while (_buffer.BufferLength - _buffer.BufferedBytes < count)
            {
                ThrowIfStoppedEarly();
                // 仅在缓冲已满时等待；暂停期间减少无效唤醒。
                await Task.Delay(IsPaused ? 100 : 50, cancellationToken).ConfigureAwait(false);
            }
            ThrowIfStoppedEarly();
            _buffer.AddSamples(source.Array!, source.Offset + offset, count);
            offset += count;
            if (_buffer.BufferedBytes >= PrebufferBytes) Start();
        }
    }

    public async Task CompleteAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _completed = true;
        _buffer.ReadFully = false;
        if (!_started && _buffer.BufferedBytes == 0) throw new InvalidOperationException("没有可播放的音频。");
        Start();
        var error = await _stopped.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (error is not null) throw new InvalidOperationException("音频设备播放失败。", error);
    }

    public void Prepare()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_prepared) return;
        _output.Init(_buffer);
        _prepared = true;
        DevicePreparedMs = _clock.ElapsedMilliseconds;
    }

    private void Start()
    {
        if (_started) return;
        Prepare();
        _started = true;
        _output.Play();
        PlaybackStartedMs = _clock.ElapsedMilliseconds;
        PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Pause()
    {
        lock (_deviceSync)
        {
            if (!IsPlaying) return;
            _output.Pause();
        }
        PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Resume()
    {
        lock (_deviceSync)
        {
            if (!IsPaused) return;
            _output.Play();
        }
        PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ThrowIfStoppedEarly()
    {
        if (_started && _stopped.Task.IsCompleted)
            throw new InvalidOperationException("音频设备提前停止播放。", _stopped.Task.Result);
    }

    private void OnStopped(object? sender, StoppedEventArgs args)
    {
        _stopped.TrySetResult(args.Exception);
        PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        lock (_deviceSync)
        {
            if (_disposed) return;
            _disposed = true;
        }
        _output.PlaybackStopped -= OnStopped;
        try { _output.Stop(); }
        finally
        {
            try { _output.Dispose(); }
            finally { _buffer.ClearBuffer(); }
        }
    }
}
