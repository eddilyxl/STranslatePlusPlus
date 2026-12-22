using Microsoft.Extensions.Logging;
using NAudio.Wave;
using STranslate.Plugin;
using System.IO;

namespace STranslate.Core;

public class AudioPlayer : IAudioPlayer, IAsyncDisposable
{
    private readonly ILogger<AudioPlayer> _logger;
    private readonly IHttpService _httpService;
    private readonly Func<IWavePlayer> _wavePlayerFactory;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly object _sessionLock = new();
    private PlaybackSession? _currentSession;
    private sealed record Pronunciation(string Url, byte[] Bytes, long Expires);
    private volatile Pronunciation? _lastPronunciation;
    private int _playbackState = (int)PlaybackState.Stopped;
    private int _disposed;

    public AudioPlayer(ILogger<AudioPlayer> logger, IHttpService httpService, Func<IWavePlayer>? wavePlayerFactory = null)
    {
        _logger = logger;
        _httpService = httpService;
        _wavePlayerFactory = wavePlayerFactory ?? (() => new WaveOutEvent());
    }

    public bool IsPlaying => Volatile.Read(ref _playbackState) == (int)PlaybackState.Playing;
    public bool IsPaused => Volatile.Read(ref _playbackState) == (int)PlaybackState.Paused;

    public event EventHandler<PlaybackState>? PlaybackStateChanged;
    private event EventHandler? InterfacePlaybackStateChanged;
    event EventHandler? IAudioPlayer.PlaybackStateChanged
    {
        add => InterfacePlaybackStateChanged += value;
        remove => InterfacePlaybackStateChanged -= value;
    }

    public event EventHandler<TimeSpan>? PlaybackPositionChanged;

    public async Task PlayAsync(byte[]? audioData, CancellationToken cancellationToken = default)
    {
        if (audioData == null || audioData.Length == 0)
        {
            _logger.LogWarning("音频数据为空");
            return;
        }

        await PlayAsync(new AudioData(audioData, AudioFormat.Auto), cancellationToken);
    }

    public async Task PlayAsync(AudioData audioData, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(audioData);

        if (audioData.Content == null || audioData.Content.Length == 0)
        {
            _logger.LogWarning("音频数据为空");
            return;
        }

        PlaybackSession? session = null;
        try
        {
            await _lifecycleLock.WaitAsync(cancellationToken);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                await StopCurrentSessionAsync();
                session = CreateSession(audioData, cancellationToken);
                lock (_sessionLock)
                {
                    _currentSession = session;
                }

                session.WavePlayer.Init(session.Reader);
                session.StoppedHandler = (_, args) => OnPlaybackStopped(session, args);
                session.WavePlayer.PlaybackStopped += session.StoppedHandler;
                lock (_sessionLock)
                {
                    Interlocked.Exchange(ref _playbackState, (int)PlaybackState.Playing);
                }
                PublishPlaybackStateChanged(PlaybackState.Playing);
                session.WavePlayer.Play();
                if (PlaybackPositionChanged != null)
                    session.MonitorTask = MonitorPlaybackProgressAsync(session);
                _logger.LogInformation("音频播放开始");
            }
            finally
            {
                _lifecycleLock.Release();
            }

            await session.Finished.Task.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            _logger.LogTrace("音频播放被取消");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "播放音频时发生错误");
            throw;
        }
        finally
        {
            if (session != null)
            {
                await StopSessionAsync(session);
            }
        }
    }

    public async Task PlayAsync(string audioUrl, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(audioUrl))
        {
            _logger.LogWarning("音频URL为空");
            return;
        }

        if (cancellationToken.IsCancellationRequested) return;
        var last = _lastPronunciation;
        if (last?.Url == audioUrl && last.Expires > Environment.TickCount64)
        {
            await PlayAsync(last.Bytes, cancellationToken);
            return;
        }

        byte[]? audioData = null;
        try
        {
            _logger.LogInformation("开始下载音频");
            audioData = await _httpService.GetAsBytesAsync(audioUrl, cancellationToken);
            _logger.LogInformation("音频下载完成: {Length} bytes", audioData?.Length ?? 0);
        }
        catch (OperationCanceledException)
        {
            _logger.LogTrace("音频下载被取消");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "下载音频时发生错误");
        }

        await PlayAsync(audioData, cancellationToken);
        if (!cancellationToken.IsCancellationRequested && audioData is { Length: > 0 and <= 262144 })
            _lastPronunciation = new(audioUrl, audioData, Environment.TickCount64 + 300000);
    }

    public async Task StopAsync()
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            await StopCurrentSessionAsync();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public void Pause()
    {
        lock (_sessionLock)
        {
            var session = _currentSession;
            if (session?.WavePlayer.PlaybackState != PlaybackState.Playing)
                return;

            session.WavePlayer.Pause();
            Interlocked.Exchange(ref _playbackState, (int)PlaybackState.Paused);
        }

        PublishPlaybackStateChanged(PlaybackState.Paused);
        _logger.LogTrace("音频播放已暂停");
    }

    public void Resume()
    {
        lock (_sessionLock)
        {
            var session = _currentSession;
            if (session?.WavePlayer.PlaybackState != PlaybackState.Paused)
                return;

            session.WavePlayer.Play();
            Interlocked.Exchange(ref _playbackState, (int)PlaybackState.Playing);
        }

        PublishPlaybackStateChanged(PlaybackState.Playing);
        _logger.LogTrace("音频播放已恢复");
    }

    private PlaybackSession CreateSession(AudioData audioData, CancellationToken cancellationToken)
    {
        var stopSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var stream = new MemoryStream(audioData.Content, writable: false);
        WaveStream? reader = null;
        IWavePlayer? wavePlayer = null;

        try
        {
            reader = AudioReaderFactory.Create(audioData, stream);
            wavePlayer = _wavePlayerFactory();
            return new PlaybackSession(stopSource, stream, reader, wavePlayer);
        }
        catch
        {
            if (wavePlayer != null)
                TryCleanup(wavePlayer.Dispose, "释放未启动的音频设备时发生错误");
            if (reader != null)
                TryCleanup(reader.Dispose, "释放未启动的音频读取器时发生错误");
            TryCleanup(stream.Dispose, "释放未启动的音频流时发生错误");
            TryCleanup(stopSource.Dispose, "释放未启动的音频取消源时发生错误");
            throw;
        }
    }

    private async Task StopSessionAsync(PlaybackSession session)
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            if (ReferenceEquals(_currentSession, session))
                await StopCurrentSessionAsync();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task StopCurrentSessionAsync()
    {
        PlaybackSession? session;
        lock (_sessionLock)
        {
            session = _currentSession;
            _currentSession = null;
            if (session != null)
                Interlocked.Exchange(ref _playbackState, (int)PlaybackState.Stopped);
        }

        if (session == null)
            return;

        await ReleaseSessionAsync(session);
        PublishPlaybackStateChanged(PlaybackState.Stopped);
    }

    private async Task ReleaseSessionAsync(PlaybackSession session)
    {
        session.Finished.TrySetResult();
        try
        {
            session.StopSource.Cancel();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "取消音频会话时发生错误");
        }

        try
        {
            if (session.MonitorTask != null)
                await session.MonitorTask;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "等待音频监控结束时发生错误");
        }

        TryCleanup(
            () =>
            {
                if (session.StoppedHandler != null)
                    session.WavePlayer.PlaybackStopped -= session.StoppedHandler;
            },
            "解除音频设备事件时发生错误");

        try
        {
            await Task.Run(session.WavePlayer.Stop);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "停止音频设备时发生错误");
        }

        TryCleanup(session.WavePlayer.Dispose, "释放音频设备时发生错误");
        TryCleanup(session.Reader.Dispose, "释放音频读取器时发生错误");
        TryCleanup(session.Stream.Dispose, "释放音频流时发生错误");
        TryCleanup(session.StopSource.Dispose, "释放音频取消源时发生错误");
    }

    private void TryCleanup(Action cleanup, string message)
    {
        try
        {
            cleanup();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, message);
        }
    }

    private async Task MonitorPlaybackProgressAsync(PlaybackSession session)
    {
        try
        {
            while (!session.StopSource.IsCancellationRequested)
            {
                var state = session.WavePlayer.PlaybackState;
                if (state == PlaybackState.Stopped)
                {
                    session.Finished.TrySetResult();
                    break;
                }
                if (state == PlaybackState.Playing)
                    PlaybackPositionChanged?.Invoke(this, session.Reader.CurrentTime);

                await Task.Delay(100, session.StopSource.Token);
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogTrace("音频播放监控已取消");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "监控播放进度时发生错误");
        }
    }

    private void OnPlaybackStopped(PlaybackSession session, StoppedEventArgs args)
    {
        if (!session.Finished.TrySetResult()) return;
        if (args.Exception != null)
            _logger.LogError(args.Exception, "音频播放意外停止");
        else
            _logger.LogTrace("音频播放正常结束");
    }

    private void PublishPlaybackStateChanged(PlaybackState state)
    {
        PlaybackStateChanged?.Invoke(this, state);
        InterfacePlaybackStateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            _ = StopAsync();
    }

    public async ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref _disposed, 1);
        await StopAsync();
    }

    private sealed class PlaybackSession(
        CancellationTokenSource stopSource,
        MemoryStream stream,
        WaveStream reader,
        IWavePlayer wavePlayer)
    {
        public CancellationTokenSource StopSource { get; } = stopSource;
        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public MemoryStream Stream { get; } = stream;
        public WaveStream Reader { get; } = reader;
        public IWavePlayer WavePlayer { get; } = wavePlayer;
        public EventHandler<StoppedEventArgs>? StoppedHandler { get; set; }
        public Task? MonitorTask { get; set; }
    }
}
