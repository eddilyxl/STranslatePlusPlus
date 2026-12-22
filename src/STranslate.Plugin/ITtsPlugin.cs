namespace STranslate.Plugin;

/// <summary>支持单次指定原文语种及英语口音的可选朗读能力。</summary>
public interface ISourceSpeech
{
    /// <summary>指示当前语音服务是否配置了指定语种的音色。</summary>
    bool SupportsSourceLanguage(LangEnum language) => true;

    /// <summary>英语口音为空时使用服务默认音色。</summary>
    Task SpeakSourceAsync(string text, LangEnum language, string? englishLocale, CancellationToken cancellationToken);
}

/// <summary>
/// 表示文本转语音（TTS）插件的接口，定义了支持的语言、合成语音和播放音频的功能。
/// </summary>
public interface ITtsPlugin : IPlugin
{
    /// <summary>可选的后台预连接，不发送朗读内容。</summary>
    void PrepareConnection() { }

    /// <summary>
    /// 异步播放音频数据。
    /// </summary>
    /// <param name="text">待合成文本。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns></returns>
    Task PlayAudioAsync(string text, CancellationToken cancellationToken = default);
}
