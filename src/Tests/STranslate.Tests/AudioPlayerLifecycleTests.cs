using Microsoft.Extensions.Logging.Abstractions;
using NAudio.Wave;
using STranslate.Core;
using STranslate.Plugin;
using System.Collections.Concurrent;

namespace STranslate.Tests;

public class AudioPlayerLifecycleTests
{
    [Fact]
    public async Task CancelWhilePausedReleasesDeviceWithoutAPlaybackStoppedSignal()
    {
        var output = new FakeWavePlayer();
        using var stop = new CancellationTokenSource();
        await using var player = new AudioPlayer(NullLogger<AudioPlayer>.Instance, null!, () => output);
        var playback = player.PlayAsync(CreateAudio(), stop.Token);
        await output.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        player.Pause();
        stop.Cancel();
        await playback.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(player.IsPaused);
        Assert.Equal(1, output.DisposeCount);
    }

    [Fact]
    public async Task NaturalCompletionNotifiesOnceWithoutPollingForUnusedProgress()
    {
        var output = new FakeWavePlayer();
        await using var player = new AudioPlayer(NullLogger<AudioPlayer>.Instance, null!, () => output);
        var states = new ConcurrentQueue<PlaybackState>();
        player.PlaybackStateChanged += (_, state) => states.Enqueue(state);
        var playback = player.PlayAsync(CreateAudio());
        await output.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        output.Finish();
        await playback.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal([PlaybackState.Playing, PlaybackState.Stopped], states.ToArray());
        Assert.Equal(0, output.StateReads);
        Assert.Equal(1, output.DisposeCount);
    }

    [Fact]
    public async Task OnlyTheSamePronunciationUrlCanReuseDecodedInput()
    {
        using var wav = new System.IO.MemoryStream();
        using (var writer = new WaveFileWriter(wav, new WaveFormat(24000, 16, 1)))
            writer.Write(new byte[2048], 0, 2048);
        var calls = 0;
        var http = ICibaLookupTests.TestProxy.Create<IHttpService>((_, _) =>
        {
            calls++;
            return Task.FromResult(wav.ToArray());
        });
        var outputs = new ConcurrentQueue<FakeWavePlayer>();
        await using var player = new AudioPlayer(NullLogger<AudioPlayer>.Instance, http, () =>
        {
            var output = new FakeWavePlayer();
            outputs.Enqueue(output);
            return output;
        });
        foreach (var accent in new[] { "uk", "uk", "us" })
        {
            var playback = player.PlayAsync($"https://example.test/{accent}.wav");
            var output = await DequeueOutputAsync(outputs);
            await output.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await player.StopAsync();
            await playback.WaitAsync(TimeSpan.FromSeconds(2));
        }
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task StartingAnotherPlaybackStopsOnlyThePreviousSession()
    {
        var outputs = new ConcurrentQueue<FakeWavePlayer>();
        await using var player = new AudioPlayer(
            NullLogger<AudioPlayer>.Instance,
            httpService: null!,
            wavePlayerFactory: () =>
            {
                var output = new FakeWavePlayer();
                outputs.Enqueue(output);
                return output;
            });

        var firstPlayback = player.PlayAsync(CreateAudio());
        var first = await DequeueOutputAsync(outputs);
        await first.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var secondPlayback = player.PlayAsync(CreateAudio());
        var second = await DequeueOutputAsync(outputs);
        await second.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await firstPlayback.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(1, first.StopCount);
        Assert.Equal(1, first.DisposeCount);
        Assert.Equal(0, second.StopCount);
        Assert.True(player.IsPlaying);

        await player.StopAsync();
        await secondPlayback.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(1, second.StopCount);
        Assert.Equal(1, second.DisposeCount);
        Assert.False(player.IsPlaying);
    }

    [Fact]
    public async Task ConcurrentStopsReleaseCurrentSessionOnce()
    {
        var outputs = new ConcurrentQueue<FakeWavePlayer>();
        await using var player = new AudioPlayer(
            NullLogger<AudioPlayer>.Instance,
            httpService: null!,
            wavePlayerFactory: () =>
            {
                var output = new FakeWavePlayer();
                outputs.Enqueue(output);
                return output;
            });

        var playback = player.PlayAsync(CreateAudio());
        var output = await DequeueOutputAsync(outputs);
        await output.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await Task.WhenAll(player.StopAsync(), player.StopAsync());
        await playback.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(1, output.StopCount);
        Assert.Equal(1, output.DisposeCount);
        Assert.False(player.IsPlaying);
        Assert.False(player.IsPaused);
    }

    [Fact]
    public async Task PauseAndResumeRemainBoundToTheActiveSession()
    {
        var outputs = new ConcurrentQueue<FakeWavePlayer>();
        await using var player = new AudioPlayer(
            NullLogger<AudioPlayer>.Instance,
            httpService: null!,
            wavePlayerFactory: () =>
            {
                var output = new FakeWavePlayer();
                outputs.Enqueue(output);
                return output;
            });

        var playback = player.PlayAsync(CreateAudio());
        var output = await DequeueOutputAsync(outputs);
        await output.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        player.Pause();
        Assert.True(player.IsPaused);
        Assert.Equal(PlaybackState.Paused, output.PlaybackState);

        player.Resume();
        Assert.True(player.IsPlaying);
        Assert.Equal(PlaybackState.Playing, output.PlaybackState);

        await player.StopAsync();
        await playback.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task AsyncDisposeReleasesSessionWhenDeviceStopThrows()
    {
        var output = new FakeWavePlayer { ThrowOnStop = true };
        await using var player = new AudioPlayer(
            NullLogger<AudioPlayer>.Instance,
            httpService: null!,
            wavePlayerFactory: () => output);

        var playback = player.PlayAsync(CreateAudio());
        await output.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await player.DisposeAsync();
        await playback.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(1, output.StopCount);
        Assert.Equal(1, output.DisposeCount);
        Assert.False(player.IsPlaying);
    }

    private static AudioData CreateAudio()
        => new(new byte[4096], AudioFormat.Pcm, new PcmAudioFormat(48000, 1, 16));

    private static async Task<FakeWavePlayer> DequeueOutputAsync(ConcurrentQueue<FakeWavePlayer> outputs)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        while (DateTime.UtcNow < deadline)
        {
            if (outputs.TryDequeue(out var output))
                return output;
            await Task.Delay(10);
        }

        throw new TimeoutException("No playback device was created.");
    }

    private sealed class FakeWavePlayer : IWavePlayer
    {
        private int _state = (int)PlaybackState.Stopped;

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int StopCount { get; private set; }
        public int DisposeCount { get; private set; }
        public bool ThrowOnStop { get; init; }
        public float Volume { get; set; }
        public int StateReads { get; private set; }
        public PlaybackState PlaybackState
        {
            get { StateReads++; return (PlaybackState)Volatile.Read(ref _state); }
        }
        public WaveFormat OutputWaveFormat => WaveFormat.CreateIeeeFloatWaveFormat(48000, 1);
        public event EventHandler<StoppedEventArgs>? PlaybackStopped;

        public void Init(IWaveProvider waveProvider) { }

        public void Play()
        {
            Volatile.Write(ref _state, (int)PlaybackState.Playing);
            Started.TrySetResult();
        }

        public void Pause() => Volatile.Write(ref _state, (int)PlaybackState.Paused);

        public void Stop()
        {
            StopCount++;
            if (ThrowOnStop)
                throw new InvalidOperationException("Simulated output stop failure.");

            Finish();
        }

        public void Finish()
        {
            Volatile.Write(ref _state, (int)PlaybackState.Stopped);
            PlaybackStopped?.Invoke(this, new StoppedEventArgs());
        }

        public void Dispose() => DisposeCount++;
    }
}
