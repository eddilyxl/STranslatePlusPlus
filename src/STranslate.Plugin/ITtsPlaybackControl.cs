namespace STranslate.Plugin;

/// <summary>供自行管理音频输出的 TTS 插件实现的可选播放控制。</summary>
public interface ITtsPlaybackControl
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
}
