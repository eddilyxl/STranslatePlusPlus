using System.IO;
using System.Diagnostics;
using System.Text.Json;
using System.Windows.Controls;

namespace STranslate.Plugin.Tts.AzureSpeech;

public sealed class Main : ITtsPlugin, ITtsPlaybackControl, ISourceSpeech
{
    private IPluginContext _context = null!;
    private Settings _settings = null!;
    private readonly SpeechClient _client = new();
    private SettingsView? _view;
    private readonly SemaphoreSlim _playGate = new(1, 1);
    private readonly object _playSync = new();
    private CancellationTokenSource? _active;
    private StreamingPcmPlayer? _activePlayer;
    private bool _disposed;

    public bool IsPlaying => Volatile.Read(ref _activePlayer)?.IsPlaying == true;
    public bool IsPaused => Volatile.Read(ref _activePlayer)?.IsPaused == true;
    public event EventHandler? PlaybackStateChanged;

    public void Pause() => Volatile.Read(ref _activePlayer)?.Pause();
    public void Resume() => Volatile.Read(ref _activePlayer)?.Resume();

    public void Init(IPluginContext context)
    {
        _context = context;
        _settings = context.LoadSettingStorage<Settings>();
        // Import the bridge's existing DPAPI blob once; never copy a plaintext key.
        var previousKey = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "STranslateAzure", "speech-key.dpapi");
        if (string.IsNullOrEmpty(_settings.EncryptedApiKey) && File.Exists(previousKey))
        {
            _settings.EncryptedApiKey = Convert.ToBase64String(File.ReadAllBytes(previousKey));
            context.SaveSettingStorage<Settings>();
        }
    }

    public Control GetSettingUI() => _view ??= new SettingsView(_settings,
        () => _context.SaveSettingStorage<Settings>(),
        (text, mode, token) => PlayAudioCoreAsync(text, token, mode));

    public void PrepareConnection()
    {
        if (!string.IsNullOrEmpty(_settings.EncryptedApiKey))
            _ = _client.PrepareConnectionAsync(_settings.Region);
    }

    public Task PlayAudioAsync(string text, CancellationToken cancellationToken = default) =>
        PlayAudioCoreAsync(text, cancellationToken);

    public bool SupportsSourceLanguage(LangEnum language) => GetSourceVoiceMode(language) != null;

    public Task SpeakSourceAsync(string text, LangEnum language, string? englishLocale, CancellationToken cancellationToken)
    {
        var voiceMode = GetSourceVoiceMode(language);
        return voiceMode is null
            ? Task.FromException(new NotSupportedException($"Azure Speech does not provide a configured voice for {language}."))
            : PlayAudioCoreAsync(text, cancellationToken, voiceMode, englishLocale);
    }

    private static string? GetSourceVoiceMode(LangEnum language) => language switch
    {
        LangEnum.Auto => "auto",
        LangEnum.English => "english",
        LangEnum.ChineseSimplified => "chinese",
        LangEnum.ChineseTraditional => "voice:zh-TW-HsiaoChenNeural",
        LangEnum.Cantonese => "cantonese",
        LangEnum.Japanese => "japanese",
        LangEnum.Korean => "korean",
        LangEnum.Italian => "italian",
        LangEnum.French => "voice:fr-FR-BrigitteNeural",
        LangEnum.Spanish => "voice:es-ES-ElviraNeural",
        LangEnum.Russian => "voice:ru-RU-DariyaNeural",
        LangEnum.German => "voice:de-DE-AmalaNeural",
        LangEnum.Turkish => "voice:tr-TR-EmelNeural",
        LangEnum.PortuguesePortugal => "voice:pt-PT-FernandaNeural",
        LangEnum.PortugueseBrazil => "voice:pt-BR-BrendaNeural",
        LangEnum.Vietnamese => "voice:vi-VN-HoaiMyNeural",
        LangEnum.Indonesian => "voice:id-ID-GadisNeural",
        LangEnum.Thai => "voice:th-TH-AcharaNeural",
        LangEnum.Malay => "voice:ms-MY-YasminNeural",
        LangEnum.Arabic => "voice:ar-SA-ZariyahNeural",
        LangEnum.Hindi => "voice:hi-IN-AartiNeural",
        LangEnum.MongolianCyrillic => "voice:mn-MN-YesuiNeural",
        LangEnum.Khmer => "voice:km-KH-SreymomNeural",
        LangEnum.NorwegianBokmal => "voice:nb-NO-IselinNeural",
        LangEnum.Persian => "voice:fa-IR-DilaraNeural",
        LangEnum.Swedish => "voice:sv-SE-HilleviNeural",
        LangEnum.Polish => "voice:pl-PL-AgnieszkaNeural",
        LangEnum.Dutch => "voice:nl-NL-FennaNeural",
        LangEnum.Ukrainian => "voice:uk-UA-PolinaNeural",
        LangEnum.Uzbek => "voice:uz-UZ-MadinaNeural",
        _ => null
    };

    private async Task PlayAudioCoreAsync(string text, CancellationToken cancellationToken, string? voiceMode = null, string? englishLocale = null)
    {
        CancellationTokenSource active;
        lock (_playSync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _active?.Cancel();
            active = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _active = active;
        }
        var entered = false;
        try
        {
            await _playGate.WaitAsync(active.Token);
            entered = true;
            Settings settings;
            lock (_settings) settings = _settings.Snapshot();
            settings.EnglishVoice = SpeechClient.EnglishVoice(settings.EnglishVoice, englishLocale);
            var clock = Stopwatch.StartNew();
            using var player = new StreamingPcmPlayer(clock: clock);
            player.PlaybackStateChanged += OnPlayerPlaybackStateChanged;
            lock (_playSync) _activePlayer = player;
            try
            {
                PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
                var metrics = await _client.StreamAsync(text, settings, player.WriteAsync, active.Token, player.Prepare, voiceMode).ConfigureAwait(false);
                await player.CompleteAsync(active.Token).ConfigureAwait(false);
                try
                {
                    var directory = _context.MetaData.PluginCacheDirectoryPath;
                    Directory.CreateDirectory(directory);
                    File.WriteAllText(Path.Combine(directory, "last-success.json"), JsonSerializer.Serialize(new
                    {
                        Provider = "Azure Speech native", Mode = "streaming-pcm", Utc = DateTimeOffset.UtcNow,
                        Voice = metrics.Voice, metrics.AudioBytes, metrics.Replayed,
                        metrics.FirstAudioMs, StreamElapsedMs = metrics.DownloadMs,
                        player.DevicePreparedMs, player.PlaybackStartedMs,
                        PlaybackCompletedMs = clock.ElapsedMilliseconds
                    }));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            finally
            {
                player.PlaybackStateChanged -= OnPlayerPlaybackStateChanged;
                lock (_playSync)
                {
                    if (ReferenceEquals(_activePlayer, player)) _activePlayer = null;
                }
                PlaybackStateChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        finally
        {
            if (entered) _playGate.Release();
            lock (_playSync)
            {
                if (ReferenceEquals(_active, active)) _active = null;
                active.Dispose();
            }
        }
    }

    private void OnPlayerPlaybackStateChanged(object? sender, EventArgs e) =>
        PlaybackStateChanged?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        lock (_playSync)
        {
            if (_disposed) return;
            _disposed = true;
            _active?.Cancel();
        }
        _view?.Dispose();
        _client.Dispose();
    }
}
