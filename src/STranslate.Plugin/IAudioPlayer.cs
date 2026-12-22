namespace STranslate.Plugin;

/// <summary>
/// 音频播放器接口
/// </summary>
public interface IAudioPlayer : IDisposable
{
    /// <summary>当前是否正在播放。</summary>
    bool IsPlaying { get; }
    /// <summary>当前是否已暂停。</summary>
    bool IsPaused { get; }
    /// <summary>播放、暂停或停止时触发。</summary>
    event EventHandler? PlaybackStateChanged;
    /// <summary>暂停当前播放。</summary>
    void Pause();
    /// <summary>继续当前播放。</summary>
    void Resume();

    /// <summary>
    /// 播放带格式信息的音频数据
    /// </summary>
    /// <param name="audioData"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    Task PlayAsync(AudioData audioData, CancellationToken cancellationToken = default);

    /// <summary>
    /// 播放音频
    /// </summary>
    /// <param name="audioData"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    Task PlayAsync(byte[] audioData, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// 播放音频
    /// </summary>
    /// <param name="audioUrl"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    Task PlayAsync(string audioUrl, CancellationToken cancellationToken = default);
}
