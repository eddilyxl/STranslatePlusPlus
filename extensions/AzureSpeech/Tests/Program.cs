using System.Globalization;
using System.Net;
using System.Net.Http;
using System.IO;
using System.Diagnostics;
using System.Xml.Linq;
using System.Text.Json;
using NAudio.Wave;
using STranslate.Plugin.Tts.AzureSpeech;

internal static class Program
{
    private static int _checks;

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Contains("--ui"))
            {
                var app = new System.Windows.Application();
                app.Run(new System.Windows.Window
                {
                    Title = "Azure 插件设置预览", Width = 640, Height = 850,
                    Content = new SettingsView(Ready(), () => { }, (_, _, _) => Task.CompletedTask)
                });
                return 0;
            }
            if (args.Length == 2 && args[0] is "--live" or "--play-live")
            {
                LiveAsync(args[1], args[0] == "--play-live").GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 2 && args[0] == "--cancel-live")
            {
                CancelLiveAsync(args[1]).GetAwaiter().GetResult();
                return 0;
            }
            if (args.Length == 2 && args[0] is "--play-multilingual" or "--synthesize-multilingual")
            {
                MultilingualLiveAsync(args[1], args[0] == "--play-multilingual").GetAwaiter().GetResult();
                return 0;
            }
            RunAsync().GetAwaiter().GetResult();
            Console.WriteLine($"PASS: {_checks} checks");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAIL: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    private static Settings Ready() => new() { EncryptedApiKey = CredentialStore.Protect(new string('a', 64)) };

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        _checks++;
    }

    private static async Task ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T) { _checks++; return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }

    private static async Task RunAsync()
    {
        await MultilingualTestsAsync();
        var settings = Ready();
        Check(CredentialStore.Unprotect(settings.EncryptedApiKey) == new string('a', 64), "DPAPI round trip");
        await ThrowsAsync<InvalidOperationException>(() => Task.FromResult(CredentialStore.Unprotect("invalid")));
        Check(SpeechClient.EnglishVoice("en-US-GuyNeural", "en-US") == "en-US-GuyNeural", "preserve preferred voice");
        Check(SpeechClient.EnglishVoice("en-US-GuyNeural", "en-GB") == "en-GB-SoniaNeural", "British override");
        Check(SpeechClient.EnglishVoice("en-GB-SoniaNeural", "en-US") == "en-US-JennyNeural", "American override");
        foreach (var (text, expected) in new[] { ("A&B <sample>", "en-US-JennyNeural"), ("中文 & <测试>", "zh-CN-XiaoxiaoNeural") })
        {
            var markup = SpeechClient.CreateSsml(text, settings);
            Check(markup.Voice == expected, "automatic voice");
            Check(XElement.Parse(markup.Ssml).Value == text, "XML escaping");
        }
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        settings.Speed = 0.8;
        settings.Pitch = -5;
        var xml = XElement.Parse(SpeechClient.CreateSsml("Test", settings).Ssml);
        var prosody = xml.Descendants().Single(e => e.Name.LocalName == "prosody");
        Check((string?)prosody.Attribute("rate") == "-20%" && (string?)prosody.Attribute("pitch") == "-5%", "culture-independent prosody");
        foreach (var bad in new[] { "", new string('x', 10001) })
            await ThrowsAsync<ArgumentException>(() => Task.FromResult(SpeechClient.CreateSsml(bad, settings)));
        settings.Speed = double.NaN;
        await ThrowsAsync<ArgumentException>(() => Task.FromResult(SpeechClient.CreateSsml("test", settings)));
        settings = Ready();
        settings.EnglishVoice = "bad<voice>";
        await ThrowsAsync<ArgumentException>(() => Task.FromResult(SpeechClient.CreateSsml("test", settings)));
        settings = Ready();
        var handler = new RecordingHandler();
        using var client = new SpeechClient(handler);
        var audio = await CollectAsync(client, "A&B <test>", settings);
        Check(audio.Length == 6000, "PCM audio return");
        Check(handler.Url == "https://germanywestcentral.tts.speech.microsoft.com/cognitiveservices/v1", "official endpoint");
        Check(handler.ContentType == "application/ssml+xml", "SSML content type");
        Check(handler.OutputFormat == "raw-24khz-16bit-mono-pcm", "streaming PCM output format");
        Check(handler.KeyMatched && XElement.Parse(handler.Body!).Value == "A&B <test>", "authentication and raw SSML");
        var replay = await CollectAsync(client, "A&B <test>", settings);
        Check(handler.Calls == 1 && replay.SequenceEqual(audio), "repeat plays from PCM memory");
        settings.Region = "example.com/evil";
        await ThrowsAsync<ArgumentException>(() => CollectAsync(client, "test", settings));
        Check(handler.Calls == 1, "invalid region did not make a request");
        settings.Region = "germanywestcentral";
        settings.Speed = 1.2;
        await CollectAsync(client, "A&B <test>", settings);
        Check(handler.Calls == 2, "changing speech rate bypasses the cache");
        settings = Ready();
        using var rejected = new SpeechClient(new RecordingHandler { Status = HttpStatusCode.TooManyRequests });
        try { await CollectAsync(rejected, "test", settings); throw new InvalidOperationException("Expected 429"); }
        catch (HttpRequestException ex)
        {
            Check(ex.StatusCode == HttpStatusCode.TooManyRequests && !ex.Message.Contains(new string('a', 64)), "safe quota error");
        }
        using var invalidAudio = new SpeechClient(new RecordingHandler { InvalidAudio = true });
        await ThrowsAsync<InvalidOperationException>(() => CollectAsync(invalidAudio, "test", settings));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var initialCalls = handler.Calls;
        await ThrowsAsync<OperationCanceledException>(() => CollectAsync(client, "test", settings, cancelled.Token));
        Check(handler.Calls == initialCalls, "pre-cancelled request not sent");
        using var delayed = new SpeechClient(new RecordingHandler { Delay = true });
        using var timeout = new CancellationTokenSource(40);
        await ThrowsAsync<OperationCanceledException>(() => CollectAsync(delayed, "test", settings, timeout.Token));
        await StreamTestsAsync();
        await ConnectionTestsAsync();
        await PlayerTestsAsync();
    }

    private static async Task ConnectionTestsAsync()
    {
        var settings = Ready();
        var handler = new RecordingHandler();
        using var client = new SpeechClient(handler);
        await client.PrepareConnectionAsync("invalid/path");
        Check(handler.Calls == 0, "invalid region skips preparation");
        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => client.PrepareConnectionAsync(settings.Region)));
        Check(handler.Calls == 1 && handler.AnonymousHead, "one anonymous preconnect without content");
        await CollectAsync(client, "test", settings);
        await client.PrepareConnectionAsync(settings.Region);
        Check(handler.Calls == 2 && handler.KeyMatched && handler.Http2, "synthesis after failed preparation, no redundant probe");
        var busy = new RecordingHandler { PendingHead = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var active = new SpeechClient(busy);
        var warming = active.PrepareConnectionAsync(settings.Region);
        await busy.HeadStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        try
        {
            await CollectAsync(active, "test", settings).WaitAsync(TimeSpan.FromSeconds(3));
            Check(busy.KeyMatched && !warming.IsCompleted, "speech never waits for probe response");
        }
        finally { busy.PendingHead.SetResult(); }
        await warming;
    }

    private static async Task MultilingualTestsAsync()
    {
        var old = JsonSerializer.Deserialize<Settings>("{\"VoiceMode\":\"auto\",\"EnglishVoice\":\"en-GB-SoniaNeural\",\"Speed\":1.2}")!;
        Check(old.EnglishVoice == "en-GB-SoniaNeural" && old.Speed == 1.2 && old.AutoLatinLanguage == "english" && old.AutoHanLanguage == "chinese", "old settings retain voices, speed and routing defaults");
        var settings = Ready();
        foreach (var (mode, text, voice, locale) in Samples())
        {
            var markup = SpeechClient.CreateSsml(text, settings, mode);
            var xml = XElement.Parse(markup.Ssml);
            Check(markup.Voice == voice && (string?)xml.Attribute(XNamespace.Xml + "lang") == locale && xml.Value == text, "language voice, locale and Unicode round trip: " + mode);
        }
        Check(SpeechClient.CreateSsml("日本語のテスト", settings).Voice == settings.JapaneseVoice, "kana takes priority over Han");
        Check(SpeechClient.CreateSsml("ﾃｽﾄ", settings).Voice == settings.JapaneseVoice, "half width Japanese");
        Check(SpeechClient.CreateSsml("\U00020000", settings).Voice == settings.ChineseVoice, "supplementary Han is not misclassified as English");
        var snapshot = settings.Snapshot();
        settings.Speed = 1.5;
        Check(snapshot.Speed == 1 && settings.Speed == 1.5, "playback settings snapshot is independent");
        Check(SpeechClient.CreateSsml("韓國語 한국어 테스트", settings).Voice == settings.KoreanVoice, "Hangul takes priority over Han");
        settings.AutoHanLanguage = "cantonese";
        settings.AutoLatinLanguage = "italian";
        Check(SpeechClient.CreateSsml("你好", settings).Voice == settings.CantoneseVoice && SpeechClient.CreateSsml("Ciao", settings).Voice == settings.ItalianVoice, "ambiguous scripts follow user preferences");
        settings.AutoHanLanguage = "japanese";
        Check(SpeechClient.CreateSsml("東京", settings).Voice == settings.JapaneseVoice, "Kanji only preference");
        settings.VoiceMode = "english";
        Check(SpeechClient.CreateSsml("日本語", settings).Voice == settings.EnglishVoice, "manual language overrides script detection");
        Check(SpeechClient.CreateSsml("Ciao", settings, "italian").Voice == settings.ItalianVoice && settings.VoiceMode == "english", "preview override does not change saved mode");
        var restored = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(settings))!;
        Check(restored.AutoHanLanguage == "japanese" && restored.AutoLatinLanguage == "italian" && restored.CantoneseVoice == settings.CantoneseVoice, "multilingual settings persistence");
        var handler = new RecordingHandler();
        using (var client = new SpeechClient(handler))
        {
            var metrics = await client.StreamAsync("Ciao", settings, (_, _) => ValueTask.CompletedTask, voiceMode: "italian");
            Check(metrics.Voice == settings.ItalianVoice, "metrics retain the actual request voice");
            Check(handler.Body!.Contains(settings.ItalianVoice) && settings.VoiceMode == "english", "HTTP synthesis receives preview language without changing mode");
        }
        settings.JapaneseVoice = "bad<voice>";
        await ThrowsAsync<ArgumentException>(() => Task.FromResult(SpeechClient.CreateSsml("test", settings, "japanese")));
        await ThrowsAsync<ArgumentException>(() => Task.FromResult(SpeechClient.CreateSsml("test", settings, "invalid")));
        settings.VoiceMode = "auto";
        settings.AutoLatinLanguage = "invalid";
        await ThrowsAsync<ArgumentException>(() => Task.FromResult(SpeechClient.CreateSsml("test", settings)));

        var uiSettings = Ready();
        uiSettings.VoiceMode = "english";
        string? previewMode = null;
        using var view = new SettingsView(uiSettings, () => { }, (_, mode, _) => { previewMode = mode; return Task.CompletedTask; });
        var layout = (System.Windows.Controls.DockPanel)view.Content;
        var scroll = layout.Children.OfType<System.Windows.Controls.ScrollViewer>().Single();
        var panel = (System.Windows.Controls.StackPanel)scroll.Content;
        var preview = panel.Children.OfType<System.Windows.Controls.Grid>()
            .SelectMany(row => row.Children.OfType<System.Windows.Controls.Button>())
            .Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "试听日语");
        preview.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Check(previewMode == "japanese" && uiSettings.VoiceMode == "english", "Japanese preview button uses Japanese even in fixed English mode");
        var didPlay = false;
        using var failingView = new SettingsView(uiSettings, () => throw new IOException("test save failure"), (_, _, _) => { didPlay = true; return Task.CompletedTask; });
        var failingPanel = (System.Windows.Controls.StackPanel)((System.Windows.Controls.DockPanel)failingView.Content).Children.OfType<System.Windows.Controls.ScrollViewer>().Single().Content;
        failingPanel.Children.OfType<System.Windows.Controls.ComboBox>().Single().SelectedIndex = 3;
        var failingPreview = failingPanel.Children.OfType<System.Windows.Controls.Grid>().SelectMany(r => r.Children.OfType<System.Windows.Controls.Button>()).First();
        failingPreview.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Check(uiSettings.VoiceMode == "english" && !didPlay, "failed persistence restores settings and prevents playback");
        System.Windows.Controls.Button? stopPreview = null;
        var stopped = false;
        using var stopView = new SettingsView(Ready(), () => { }, (_, _, token) =>
        {
            Check((string?)stopPreview!.ToolTip == "停止试听", "active preview exposes stop action");
            stopPreview.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            stopped = token.IsCancellationRequested;
            return Task.CompletedTask;
        });
        var stopPanel = (System.Windows.Controls.StackPanel)((System.Windows.Controls.DockPanel)stopView.Content).Children.OfType<System.Windows.Controls.ScrollViewer>().Single().Content;
        stopPreview = stopPanel.Children.OfType<System.Windows.Controls.Grid>().SelectMany(r => r.Children.OfType<System.Windows.Controls.Button>()).First();
        stopPreview.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Check(stopped && (string?)stopPreview.ToolTip == "试听英语", "second click cancels preview and restores button");
    }

    private static (string Mode, string Text, string Voice, string Locale)[] Samples() =>
    [
        ("english", "Hello. This is a reading test.", "en-US-JennyNeural", "en-US"),
        ("chinese", "你好，这是普通话朗读测试。", "zh-CN-XiaoxiaoNeural", "zh-CN"),
        ("japanese", "こんにちは。日本語の読み上げテストです。", "ja-JP-NanamiNeural", "ja-JP"),
        ("korean", "안녕하세요. 한국어 음성 테스트입니다.", "ko-KR-SunHiNeural", "ko-KR"),
        ("italian", "Ciao. Questa è una prova di lettura in italiano.", "it-IT-ElsaNeural", "it-IT"),
        ("cantonese", "你好，呢個係廣東話朗讀測試。", "zh-HK-HiuMaanNeural", "zh-HK")
    ];

    private static async Task MultilingualLiveAsync(string settingsPath, bool play)
    {
        var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(settingsPath))!;
        // Use the installed encrypted settings; credentials never leave memory or enter test output.
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{settings.Region}.tts.speech.microsoft.com/cognitiveservices/voices/list");
        request.Headers.Add("Ocp-Apim-Subscription-Key", CredentialStore.Unprotect(settings.EncryptedApiKey));
        using var response = await http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var names = json.RootElement.EnumerateArray().Select(v => v.GetProperty("ShortName").GetString()).ToHashSet();
        foreach (var voice in new[] { "ja-JP-NanamiNeural", "ja-JP-KeitaNeural", "ko-KR-SunHiNeural", "ko-KR-InJoonNeural", "it-IT-ElsaNeural", "it-IT-IsabellaNeural", "it-IT-DiegoNeural", "zh-HK-HiuMaanNeural", "zh-HK-HiuGaaiNeural", "zh-HK-WanLungNeural" })
            Check(names.Contains(voice), "voice available in current Azure region: " + voice);
        Console.WriteLine("LIVE VOICES PASS: all 10 added voice choices available in " + settings.Region);
        using var client = new SpeechClient();
        foreach (var (mode, text, _, _) in Samples())
        {
            if (!play)
            {
                var result = await client.StreamAsync(text, settings, (_, _) => ValueTask.CompletedTask, voiceMode: mode);
                Check(result.AudioBytes > 0, "nonempty real audio: " + mode);
                Console.WriteLine($"LIVE SYNTHESIS PASS: {SpeechClient.CreateSsml(text, settings, mode).Voice}; PCM bytes={result.AudioBytes}; first={result.FirstAudioMs}ms; download={result.DownloadMs}ms");
                continue;
            }
            using var player = new StreamingPcmPlayer();
            var metrics = await client.StreamAsync(text, settings, player.WriteAsync, onResponseReady: player.Prepare, voiceMode: mode);
            await player.CompleteAsync(CancellationToken.None);
            Check(metrics.AudioBytes > 0, "nonempty real audio: " + mode);
            Console.WriteLine($"LIVE PLAY PASS: {SpeechClient.CreateSsml(text, settings, mode).Voice}; PCM bytes={metrics.AudioBytes}; first={metrics.FirstAudioMs}ms");
        }
    }

    private static async Task<byte[]> CollectAsync(SpeechClient client, string text, Settings settings, CancellationToken token = default)
    {
        using var result = new MemoryStream();
        await client.StreamAsync(text, settings, (chunk, _) => { result.Write(chunk.Span); return ValueTask.CompletedTask; }, token);
        return result.ToArray();
    }

    private static async Task StreamTestsAsync()
    {
        await CheckReplayAllocationAsync(1_440_000);
        await CheckReplayAllocationAsync(1_440_002);
        var packets = new PacketStream([[1, 2, 3], [4, 5, 6, 7, 8]]);
        using var client = new SpeechClient(new RecordingHandler { Stream = packets });
        var chunks = new List<byte>();
        var firstChunk = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var responseReady = false;
        var request = client.StreamAsync("test", Ready(), (chunk, _) =>
        {
            Check(responseReady, "output prepared before audio callback");
            Check(chunk.Length % 2 == 0, "PCM chunks stay sample-aligned");
            chunks.AddRange(chunk.ToArray());
            firstChunk.TrySetResult();
            return ValueTask.CompletedTask;
        }, onResponseReady: () => responseReady = true);
        await firstChunk.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Check(!request.IsCompleted && !packets.Ended, "first audio delivered before response finishes");
        packets.Gate.TrySetResult();
        var metrics = await request;
        Check(chunks.SequenceEqual(new byte[] {1, 2, 3, 4, 5, 6, 7, 8}), "odd network packet boundaries preserve PCM samples");
        Check(metrics.AudioBytes == 8 && metrics.FirstAudioMs >= 0, "stream metrics");
        Check(packets.Disposed, "response stream disposed");
        var stalled = new PacketStream([[1, 2], [3, 4]]);
        using var stalledClient = new SpeechClient(new RecordingHandler { Stream = stalled });
        using var cancelRead = new CancellationTokenSource(50);
        await ThrowsAsync<OperationCanceledException>(() => stalledClient.StreamAsync("test", Ready(), (_, _) => ValueTask.CompletedTask, cancelRead.Token));
        Check(stalled.Disposed, "cancelled response stream disposed");
    }

    private static async Task CheckReplayAllocationAsync(int size)
    {
        var settings = Ready();
        var audio = new byte[size];
        audio[^1] = 17;
        var handler = new RecordingHandler { Stream = new MemoryStream(audio) };
        using var client = new SpeechClient(handler);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var task = client.StreamAsync("sample", settings, (_, _) => ValueTask.CompletedTask);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine($"PCM {size}: allocated {allocated} bytes; synchronous={task.IsCompletedSuccessfully}");
        var result = await task;
        Check(result.AudioBytes == size, "complete PCM delivery at replay limit");
        handler.Stream = new MemoryStream(audio);
        var replay = await CollectAsync(client, "sample", settings);
        Check(handler.Calls == (size == 1_440_000 ? 1 : 2) && replay.AsSpan().SequenceEqual(audio),
            "cache limit and exact audio length");
    }

    private static async Task PlayerTestsAsync()
    {
        var output = new FakeOutput();
        using (var player = new StreamingPcmPlayer(output))
        {
            var stateChanges = 0;
            player.PlaybackStateChanged += (_, _) => stateChanges++;
            player.Prepare();
            player.Prepare();
            Check(output.InitCalls == 1 && output.PlayCalls == 0 && player.DevicePreparedMs >= 0,
                "prepare is idempotent and does not play silence");
            await player.WriteAsync(new byte[2000], CancellationToken.None);
            Check(output.PlayCalls == 0, "wait for short prebuffer");
            await player.WriteAsync(new byte[4000], CancellationToken.None);
            Check(output.PlayCalls == 1 && player.PlaybackStartedMs >= 0, "play starts before input completion");
            Check(player.IsPlaying && !player.IsPaused, "started player reports playing");
            player.Pause();
            Check(player.IsPaused && !player.IsPlaying, "pause updates player state");
            player.Resume();
            Check(player.IsPlaying && !player.IsPaused && output.PlayCalls == 2 && output.PlaybackState == PlaybackState.Playing, "resume restores playback");
            Check(stateChanges >= 3, "playback state changes are reported");
            Check(output.InitCalls == 1, "start reuses prepared device");
            Check(output.OutputWaveFormat.SampleRate == 24000 && output.OutputWaveFormat.BitsPerSample == 16 && output.OutputWaveFormat.Channels == 1, "PCM playback format");
            var finish = player.CompleteAsync(CancellationToken.None);
            Check(!finish.IsCompleted && !output.Provider!.ReadFully, "wait for the final buffered samples");
            Check(output.Drain() == 6000, "no buffered samples dropped");
            output.End();
            await finish;
        }
        Check(output.Disposed && output.StopCalls == 1, "audio output released");
        var disposedPlayer = new StreamingPcmPlayer(new FakeOutput());
        disposedPlayer.Dispose();
        disposedPlayer.Pause();
        disposedPlayer.Resume();
        disposedPlayer.Dispose();
        Check(!disposedPlayer.IsPlaying && !disposedPlayer.IsPaused, "late playback controls after disposal are harmless");
        var small = new FakeOutput();
        using (var player = new StreamingPcmPlayer(small))
        {
            await player.WriteAsync(new byte[2], CancellationToken.None);
            var finish = player.CompleteAsync(CancellationToken.None);
            Check(small.PlayCalls == 1 && small.Drain() == 2, "short utterance still plays");
            small.End();
            await finish;
        }
        var blocked = new FakeOutput();
        using (var player = new StreamingPcmPlayer(blocked))
        using (var cancellation = new CancellationTokenSource(50))
        {
            await ThrowsAsync<OperationCanceledException>(() => player.WriteAsync(new byte[300000], cancellation.Token).AsTask());
            Check(blocked.Provider!.BufferedBytes <= blocked.Provider.BufferLength && !blocked.Provider.DiscardOnBufferOverflow, "bounded buffer applies backpressure without discarding audio");
        }
        Check(blocked.StopCalls == 1, "cancellation stops output");
        var failed = new FakeOutput();
        using (var player = new StreamingPcmPlayer(failed))
        {
            await player.WriteAsync(new byte[6000], CancellationToken.None);
            failed.End(new IOException("fake audio device failure"));
            await ThrowsAsync<InvalidOperationException>(() => player.CompleteAsync(CancellationToken.None));
        }
    }

    private static async Task LiveAsync(string keyPath, bool play)
    {
        var settings = new Settings { EncryptedApiKey = Convert.ToBase64String(System.IO.File.ReadAllBytes(keyPath)) };
        using var client = new SpeechClient();
        foreach (var text in new[] { "Azure native plugin test.", "Azure 原生插件测试。" })
        {
            if (play)
            {
                using var player = new StreamingPcmPlayer();
                var metrics = await client.StreamAsync(text, settings, player.WriteAsync, onResponseReady: player.Prepare);
                await player.CompleteAsync(CancellationToken.None);
                Console.WriteLine($"LIVE PLAY PASS: {SpeechClient.CreateSsml(text, settings).Voice}; first={metrics.FirstAudioMs}ms; playback-start={player.PlaybackStartedMs}ms; received={metrics.DownloadMs}ms; PCM bytes={metrics.AudioBytes}");
            }
            else
            {
                var metrics = await client.StreamAsync(text, settings, (_, _) => ValueTask.CompletedTask);
                Console.WriteLine($"LIVE PASS: {SpeechClient.CreateSsml(text, settings).Voice}; first={metrics.FirstAudioMs}ms; received={metrics.DownloadMs}ms; PCM bytes={metrics.AudioBytes}");
            }
        }
    }

    private static async Task CancelLiveAsync(string keyPath)
    {
        var settings = new Settings { EncryptedApiKey = Convert.ToBase64String(File.ReadAllBytes(keyPath)) };
        using var client = new SpeechClient();
        using var cancellation = new CancellationTokenSource();
        var clock = Stopwatch.StartNew();
        var scheduled = false;
        long cancelledAt = -1;
        using var registration = cancellation.Token.Register(() => cancelledAt = clock.ElapsedMilliseconds);
        try
        {
            using var player = new StreamingPcmPlayer(clock: clock);
            await client.StreamAsync("This streaming playback will be cancelled before the sentence finishes.", settings,
                async (chunk, token) =>
                {
                    await player.WriteAsync(chunk, token);
                    if (!scheduled && player.PlaybackStartedMs >= 0) { scheduled = true; cancellation.CancelAfter(200); }
                }, cancellation.Token, player.Prepare);
            await player.CompleteAsync(cancellation.Token);
            throw new InvalidOperationException("Playback completed without exercising cancellation.");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            var cleanupMs = clock.ElapsedMilliseconds - cancelledAt;
            Check(cleanupMs < 2000, "audio cancellation cleanup completed promptly");
            Console.WriteLine($"LIVE CANCEL PASS: cleanup-after-cancel={cleanupMs}ms");
        }
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public int Calls;
        public string? Url;
        public string? Body;
        public string? ContentType;
        public string? OutputFormat;
        public bool KeyMatched;
        public bool AnonymousHead;
        public bool Http2;
        public TaskCompletionSource? PendingHead;
        public TaskCompletionSource HeadStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool InvalidAudio;
        public bool Delay;
        public Stream? Stream;
        public HttpStatusCode Status = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            Http2 = request.Version == HttpVersion.Version20 && request.VersionPolicy == HttpVersionPolicy.RequestVersionOrLower;
            if (request.Method == HttpMethod.Head)
            {
                AnonymousHead = Http2 && request.Content == null && !request.Headers.Contains("Ocp-Apim-Subscription-Key");
                HeadStarted.TrySetResult();
                if (PendingHead != null) await PendingHead.Task.WaitAsync(cancellationToken);
                throw new HttpRequestException("Offline");
            }
            if (Delay) await Task.Delay(30000, cancellationToken);
            Url = request.RequestUri!.ToString();
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            ContentType = request.Content.Headers.ContentType!.MediaType;
            OutputFormat = request.Headers.GetValues("X-Microsoft-OutputFormat").Single();
            KeyMatched = request.Headers.GetValues("Ocp-Apim-Subscription-Key").Single() == new string('a', 64);
            return new HttpResponseMessage(Status) { Content = Stream is not null ? new StreamContent(Stream) : new ByteArrayContent(InvalidAudio ? [1] : new byte[6000]) };
        }
    }

    private sealed class FakeOutput : IWavePlayer
    {
        public BufferedWaveProvider? Provider;
        public int PlayCalls;
        public int InitCalls;
        public int StopCalls;
        public bool Disposed;
        public float Volume { get; set; } = 1;
        public PlaybackState PlaybackState { get; private set; }
        public WaveFormat OutputWaveFormat => Provider!.WaveFormat;
        public event EventHandler<StoppedEventArgs>? PlaybackStopped;
        public void Init(IWaveProvider provider) { InitCalls++; Provider = (BufferedWaveProvider)provider; }
        public void Play() { PlayCalls++; PlaybackState = PlaybackState.Playing; }
        public void Pause() => PlaybackState = PlaybackState.Paused;
        public void Stop() { StopCalls++; End(); }
        public void End(Exception? error = null) { PlaybackState = PlaybackState.Stopped; PlaybackStopped?.Invoke(this, new StoppedEventArgs(error)); }
        public int Drain() { var count = Provider!.BufferedBytes; return Provider.Read(new byte[count], 0, count); }
        public void Dispose() => Disposed = true;
    }

    private sealed class PacketStream(byte[][] packets) : Stream
    {
        private int _packet;
        public readonly TaskCompletionSource Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Ended;
        public bool Disposed;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_packet > 0) await Gate.Task.WaitAsync(cancellationToken);
            if (_packet == packets.Length) { Ended = true; return 0; }
            var packet = packets[_packet++];
            packet.CopyTo(buffer);
            return packet.Length;
        }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
