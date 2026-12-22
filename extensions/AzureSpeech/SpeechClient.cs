using System.Globalization;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace STranslate.Plugin.Tts.AzureSpeech;

public sealed class SpeechClient : IDisposable
{
    private static readonly SocketsHttpHandler SharedTransport = new()
    {
        UseCookies = false,
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2)
    };
    private const string RegionPattern = @"\A[a-z][a-z0-9]{1,39}\z";
    private long _nextPreparation;
    private readonly HttpClient _http;
    private const int ReplayLimit = 48000 * 30;
    private sealed record Replay(string Ssml, string Region, string Credential, ReadOnlyMemory<byte> Audio, long Expires);
    private volatile Replay? _last;

    public SpeechClient(HttpMessageHandler? handler = null)
    {
        _http = handler is null ? new HttpClient(SharedTransport, disposeHandler: false) : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(30);
    }

    private static HttpRequestMessage Request(HttpMethod method, string region) =>
        new(method, $"https://{region}.tts.speech.microsoft.com/cognitiveservices/v1")
        {
            Version = HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };

    internal Task PrepareConnectionAsync(string region)
    {
        var now = Environment.TickCount64;
        var next = Volatile.Read(ref _nextPreparation);
        if (now < next || string.IsNullOrEmpty(region) || !Regex.IsMatch(region, RegionPattern) ||
            Interlocked.CompareExchange(ref _nextPreparation, now + 90_000, next) != next)
            return Task.CompletedTask;

        return Task.Run(async () =>
        {
            try
            {
                // 只建立连接，不带文本或密钥。即使 HEAD 返回 404，连接也可复用。
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                using var request = Request(HttpMethod.Head, region);
                using var response = await _http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or ObjectDisposedException) { }
        });
    }

    internal static string EnglishVoice(string voice, string? locale) => locale switch
    {
        "en-GB" when !voice.StartsWith("en-GB-", StringComparison.OrdinalIgnoreCase) => "en-GB-SoniaNeural",
        "en-US" when !voice.StartsWith("en-US-", StringComparison.OrdinalIgnoreCase) => "en-US-JennyNeural",
        _ => voice
    };

    public static (string Ssml, string Voice) CreateSsml(string text, Settings settings, string? voiceMode = null)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 10000)
            throw new ArgumentException("朗读文本必须为 1 到 10000 个字符。");
        if (!double.IsFinite(settings.Speed) || settings.Speed is < 0.5 or > 2 || settings.Pitch is < -50 or > 50)
            throw new ArgumentException("语速或音调超出允许范围。");
        var mode = voiceMode ?? settings.VoiceMode;
        if (mode == "auto")
        {
            var kana = 0;
            var hangul = 0;
            var hasHan = false;
            foreach (var rune in text.EnumerateRunes())
            {
                var c = rune.Value;
                if (c is >= 0x3040 and <= 0x30ff or >= 0x31f0 and <= 0x31ff or >= 0xff66 and <= 0xff9f) kana++;
                else if (c is >= 0x1100 and <= 0x11ff or >= 0x3130 and <= 0x318f or >= 0xa960 and <= 0xa97f or >= 0xac00 and <= 0xd7ff) hangul++;
                else if (c is >= 0x3400 and <= 0x9fff or >= 0xf900 and <= 0xfaff or >= 0x20000 and <= 0x323af) hasHan = true;
            }
            // Han and Latin text alone cannot reliably distinguish these languages.
            mode = kana > 0 && kana >= hangul ? "japanese"
                : hangul > 0 ? "korean"
                : hasHan
                    ? settings.AutoHanLanguage is "chinese" or "cantonese" or "japanese" ? settings.AutoHanLanguage : throw new ArgumentException("无效的汉字朗读语言设置。")
                    : settings.AutoLatinLanguage is "english" or "italian" ? settings.AutoLatinLanguage : throw new ArgumentException("无效的拉丁文字朗读语言设置。");
        }
        var voice = mode.StartsWith("voice:", StringComparison.Ordinal)
            ? mode["voice:".Length..]
            : mode switch
            {
                "english" => settings.EnglishVoice,
                "chinese" => settings.ChineseVoice,
                "japanese" => settings.JapaneseVoice,
                "korean" => settings.KoreanVoice,
                "italian" => settings.ItalianVoice,
                "cantonese" => settings.CantoneseVoice,
                _ => throw new ArgumentException("无效的朗读语言设置。")
            };
        if (!Regex.IsMatch(voice, @"\A[a-z]{2,3}-[A-Z]{2}-[A-Za-z0-9]+Neural\z"))
            throw new ArgumentException("Azure 音色标识格式不正确。");
        XNamespace ns = "http://www.w3.org/2001/10/synthesis";
        var language = string.Join('-', voice.Split('-').Take(2));
        var rate = ((settings.Speed - 1) * 100).ToString("+0;-0;0", CultureInfo.InvariantCulture) + "%";
        var pitch = settings.Pitch.ToString("+0;-0;0", CultureInfo.InvariantCulture) + "%";
        var xml = new XElement(ns + "speak", new XAttribute("version", "1.0"),
            new XAttribute(XNamespace.Xml + "lang", language),
            new XElement(ns + "voice", new XAttribute("name", voice),
                new XElement(ns + "prosody", new XAttribute("rate", rate), new XAttribute("pitch", pitch), text)));
        return (xml.ToString(SaveOptions.DisableFormatting), voice);
    }

    public async Task<SynthesisMetrics> StreamAsync(string text, Settings settings,
        Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> onAudio,
        CancellationToken cancellationToken = default, Action? onResponseReady = null, string? voiceMode = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var timer = Stopwatch.StartNew();
        var (ssml, voice) = CreateSsml(text, settings, voiceMode);
        if (!Regex.IsMatch(settings.Region, RegionPattern))
            throw new ArgumentException("Azure 区域标识格式不正确。");
        var last = _last;
        if (last != null && last.Expires > Environment.TickCount64 && last.Ssml == ssml &&
            last.Region == settings.Region && last.Credential == settings.EncryptedApiKey)
        {
            onResponseReady?.Invoke();
            var first = timer.ElapsedMilliseconds;
            await onAudio(last.Audio, cancellationToken).ConfigureAwait(false);
            return new SynthesisMetrics(last.Audio.Length, first, timer.ElapsedMilliseconds) { Voice = voice, Replayed = true };
        }
        var key = CredentialStore.Unprotect(settings.EncryptedApiKey);
        using var request = Request(HttpMethod.Post, settings.Region);
        request.Headers.Add("Ocp-Apim-Subscription-Key", key);
        request.Headers.Add("X-Microsoft-OutputFormat", "raw-24khz-16bit-mono-pcm");
        request.Headers.UserAgent.ParseAdd("STranslateAzureSpeech/1.3");
        request.Content = new StringContent(ssml, Encoding.UTF8, "application/ssml+xml");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var message = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "Azure 验证失败，请检查密钥与区域是否匹配。",
                HttpStatusCode.TooManyRequests => "Azure F0 限流或额度不足，请稍后再试；插件不会升级定价层。",
                HttpStatusCode.BadRequest => "Azure 拒绝了语音参数，请检查音色、语言或文本长度。",
                _ => $"Azure Speech 请求失败（HTTP {(int)response.StatusCode}）。"
            };
            throw new HttpRequestException(message, null, response.StatusCode);
        }
        var contentType = response.Content.Headers.ContentType?.MediaType;
        if (contentType is not null && !contentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) &&
            !contentType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Azure 未返回有效的 PCM 音频流。");
        // Prepare the output while Azure may still be producing its first PCM packet.
        cancellationToken.ThrowIfCancellationRequested();
        Volatile.Write(ref _nextPreparation, Environment.TickCount64 + 90_000);
        onResponseReady?.Invoke();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var buffer = new byte[8193];
        var length = response.Content.Headers.ContentLength;
        // 已知超长的音频只流式播放；未知长度越界后立即丢弃回放缓冲。
        var replay = length > ReplayLimit ? null : new MemoryStream((int)(length ?? 0));
        var pending = 0;
        long total = 0;
        long firstAudioMs = -1;
        while (!idle.IsCancellationRequested)
        {
            idle.CancelAfter(TimeSpan.FromSeconds(30));
            var read = await stream.ReadAsync(buffer.AsMemory(pending, 8192), idle.Token).ConfigureAwait(false);
            idle.CancelAfter(Timeout.InfiniteTimeSpan);
            if (read == 0) break;
            if (firstAudioMs < 0) firstAudioMs = timer.ElapsedMilliseconds;
            var count = read + pending;
            var aligned = count & ~1;
            if (aligned > 0)
            {
                await onAudio(buffer.AsMemory(0, aligned), cancellationToken).ConfigureAwait(false);
                total += aligned;
                if (total > ReplayLimit) replay = null;
                else replay?.Write(buffer, 0, aligned);
            }
            // Network reads can split a 16-bit PCM sample between packets.
            pending = count - aligned;
            if (pending != 0) buffer[0] = buffer[aligned];
        }
        idle.Token.ThrowIfCancellationRequested();
        if (total == 0 || pending != 0)
            throw new InvalidOperationException("Azure 音频流为空或包含不完整的 PCM 采样。");
        if (replay != null)
        {
            var audio = replay.Capacity > total * 5 / 4
                ? replay.ToArray().AsMemory()
                : replay.GetBuffer().AsMemory(0, (int)total);
            _last = new Replay(ssml, settings.Region, settings.EncryptedApiKey, audio, Environment.TickCount64 + 300000);
        }
        return new SynthesisMetrics(total, firstAudioMs, timer.ElapsedMilliseconds) { Voice = voice };
    }

    public void Dispose()
    {
        _last = null;
        _http.Dispose();
    }
}

public sealed record SynthesisMetrics(long AudioBytes, long FirstAudioMs, long DownloadMs)
{
    public string Voice { get; init; } = "";
    public bool Replayed { get; init; }
}
