namespace STranslate.Plugin.Tts.AzureSpeech;

public sealed class Settings
{
    public string Region { get; set; } = "germanywestcentral";
    public string EncryptedApiKey { get; set; } = "";
    public string VoiceMode { get; set; } = "auto";
    public string EnglishVoice { get; set; } = "en-US-JennyNeural";
    public string ChineseVoice { get; set; } = "zh-CN-XiaoxiaoNeural";
    public string JapaneseVoice { get; set; } = "ja-JP-NanamiNeural";
    public string KoreanVoice { get; set; } = "ko-KR-SunHiNeural";
    public string ItalianVoice { get; set; } = "it-IT-ElsaNeural";
    public string CantoneseVoice { get; set; } = "zh-HK-HiuMaanNeural";
    public string AutoLatinLanguage { get; set; } = "english";
    public string AutoHanLanguage { get; set; } = "chinese";
    public double Speed { get; set; } = 1;
    public int Pitch { get; set; }

    public Settings Snapshot() => (Settings)MemberwiseClone();
}
