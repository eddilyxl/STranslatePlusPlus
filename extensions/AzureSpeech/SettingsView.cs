using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace STranslate.Plugin.Tts.AzureSpeech;

public sealed class SettingsView : UserControl, IDisposable
{
    private readonly Settings _settings;
    private readonly Action _save;
    private readonly Func<string, string, CancellationToken, Task> _play;
    private readonly TextBox _region;
    private readonly PasswordBox _key;
    private readonly ComboBox _mode;
    private readonly ComboBox[] _voices;
    private readonly ComboBox _autoLatin;
    private readonly ComboBox _autoHan;
    private readonly Slider _speed;
    private readonly Slider _pitch;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 20 };
    private readonly List<Button> _testButtons = [];
    private readonly Button _cancel;
    private CancellationTokenSource? _preview;
    private bool _disposed;

    private static readonly (string Mode, string Label, string Sample, string[] Voices)[] Languages =
    [
        ("english", "英语", "Hello. Azure Speech is working.", ["en-US-JennyNeural", "en-US-AriaNeural", "en-US-GuyNeural", "en-GB-SoniaNeural"]),
        ("chinese", "普通话", "你好，这是普通话朗读测试。", ["zh-CN-XiaoxiaoNeural", "zh-CN-YunxiNeural", "zh-CN-XiaoyiNeural"]),
        ("japanese", "日语", "こんにちは。日本語の読み上げテストです。", ["ja-JP-NanamiNeural", "ja-JP-KeitaNeural"]),
        ("korean", "韩语", "안녕하세요. 한국어 음성 테스트입니다.", ["ko-KR-SunHiNeural", "ko-KR-InJoonNeural"]),
        ("italian", "意大利语", "Ciao. Questa è una prova di lettura in italiano.", ["it-IT-ElsaNeural", "it-IT-IsabellaNeural", "it-IT-DiegoNeural"]),
        ("cantonese", "粤语", "你好，呢個係廣東話朗讀測試。", ["zh-HK-HiuMaanNeural", "zh-HK-HiuGaaiNeural", "zh-HK-WanLungNeural"])
    ];

    public SettingsView(Settings settings, Action save, Func<string, string, CancellationToken, Task> play)
    {
        _settings = settings;
        _save = save;
        _play = play;
        var panel = new StackPanel { Margin = new Thickness(16), MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Stretch };
        _region = new TextBox { Text = settings.Region, MinHeight = 32 };
        _key = new PasswordBox { MinHeight = 32 };
        _mode = Combo(["自动（按文字与偏好）", .. Languages.Select(l => l.Label)],
            Array.FindIndex(Languages, l => l.Mode == settings.VoiceMode) + 1);
        _autoLatin = Combo(["英语", "意大利语"], settings.AutoLatinLanguage == "italian" ? 1 : 0);
        _autoHan = Combo(["普通话", "粤语", "日语"], settings.AutoHanLanguage switch { "cantonese" => 1, "japanese" => 2, _ => 0 });
        string[] selectedVoices = [settings.EnglishVoice, settings.ChineseVoice, settings.JapaneseVoice, settings.KoreanVoice, settings.ItalianVoice, settings.CantoneseVoice];
        _voices = Languages.Select((language, i) => Voices(language.Voices, selectedVoices[i])).ToArray();
        _speed = new Slider { Minimum = 0.5, Maximum = 2, Value = settings.Speed, TickFrequency = 0.05, IsSnapToTickEnabled = true };
        _pitch = new Slider { Minimum = -50, Maximum = 50, Value = settings.Pitch, TickFrequency = 1, IsSnapToTickEnabled = true };
        var connection = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        AddField(connection, "区域", _region);
        AddField(connection, string.IsNullOrEmpty(settings.EncryptedApiKey) ? "API Key" : "API Key（已加密保存，留空不变）", _key);
        panel.Children.Add(new Expander { Header = "Azure 连接", Content = connection,
            IsExpanded = string.IsNullOrEmpty(settings.EncryptedApiKey), Margin = new Thickness(0, 0, 0, 12) });
        AddField(panel, "朗读语言", _mode);
        var autoPanel = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        AddField(autoPanel, "拉丁文字", _autoLatin);
        AddField(autoPanel, "纯汉字", _autoHan);
        var autoOptions = new Expander { Header = "自动识别偏好", Content = autoPanel, Margin = new Thickness(0, 0, 0, 16), IsEnabled = _mode.SelectedIndex == 0 };
        _mode.SelectionChanged += (_, _) => autoOptions.IsEnabled = _mode.SelectedIndex == 0;
        panel.Children.Add(autoOptions);
        panel.Children.Add(new TextBlock { Text = "音色与试听", Margin = new Thickness(0, 0, 0, 8) });
        for (var i = 0; i < Languages.Length; i++)
        {
            var language = Languages[i];
            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(74) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
            row.Children.Add(new TextBlock { Text = language.Label, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(_voices[i], 1);
            _voices[i].MinWidth = 0;
            _voices[i].ToolTip = language.Label + "音色";
            row.Children.Add(_voices[i]);
            var preview = new Button
            {
                Content = new TextBlock { Text = "\uE768", FontFamily = new FontFamily("Segoe MDL2 Assets") },
                ToolTip = "试听" + language.Label, Width = 32, Height = 32, Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Right,
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
            };
            System.Windows.Automation.AutomationProperties.SetName(preview, "试听" + language.Label);
            preview.Click += async (_, _) =>
            {
                if (_preview is not null) { _preview.Cancel(); return; }
                await PreviewAsync(language.Sample, language.Mode, preview);
            };
            _testButtons.Add(preview);
            Grid.SetColumn(preview, 2);
            row.Children.Add(preview);
            panel.Children.Add(row);
        }
        AddField(panel, "语速", NumericSlider(_speed, "0.00"));
        AddField(panel, "音调", NumericSlider(_pitch, "0"));
        var buttons = new WrapPanel();
        var saveButton = Button("保存", "\uE74E");
        saveButton.Click += (_, _) => RunSave();
        _cancel = Button("停止试听", "\uE71A");
        _cancel.IsEnabled = false;
        _cancel.Click += (_, _) => _preview?.Cancel();
        foreach (var button in new[] { saveButton, _cancel }) buttons.Children.Add(button);
        var footer = new StackPanel { Margin = new Thickness(16, 4, 16, 12) };
        footer.Children.Add(buttons);
        footer.Children.Add(_status);
        var layout = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(footer);
        layout.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Content = layout;
        Unloaded += (_, _) => _preview?.Cancel();
    }

    private static ComboBox Combo(string[] values, int selected) => new()
        { ItemsSource = values, SelectedIndex = selected, MinHeight = 32, HorizontalAlignment = HorizontalAlignment.Stretch };

    private static ComboBox Voices(string[] values, string selected) => new()
        { ItemsSource = values, Text = selected, IsEditable = true, MinHeight = 32, HorizontalAlignment = HorizontalAlignment.Stretch };

    private static void AddField(Panel panel, string title, UIElement field)
    {
        panel.Children.Add(new TextBlock { Text = title, Margin = new Thickness(0, 0, 0, 5) });
        panel.Children.Add(field);
        if (field is FrameworkElement element) element.Margin = new Thickness(0, 0, 0, 12);
    }

    private static Grid NumericSlider(Slider slider, string format)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });
        var value = new TextBlock { Text = slider.Value.ToString(format), HorizontalAlignment = HorizontalAlignment.Right };
        slider.ValueChanged += (_, _) => value.Text = slider.Value.ToString(format);
        row.Children.Add(slider);
        Grid.SetColumn(value, 1);
        row.Children.Add(value);
        return row;
    }

    private static Button Button(string title, string glyph)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        content.Children.Add(new TextBlock { Text = title });
        return new Button { Content = content, ToolTip = title, MinHeight = 34, MinWidth = 88, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 6) };
    }

    private void Save()
    {
        var candidate = new Settings
        {
            Region = _region.Text.Trim().ToLowerInvariant(),
            EncryptedApiKey = string.IsNullOrWhiteSpace(_key.Password) ? _settings.EncryptedApiKey : CredentialStore.Protect(_key.Password),
            VoiceMode = _mode.SelectedIndex > 0 ? Languages[_mode.SelectedIndex - 1].Mode : "auto",
            EnglishVoice = _voices[0].Text.Trim(), ChineseVoice = _voices[1].Text.Trim(),
            JapaneseVoice = _voices[2].Text.Trim(), KoreanVoice = _voices[3].Text.Trim(),
            ItalianVoice = _voices[4].Text.Trim(), CantoneseVoice = _voices[5].Text.Trim(),
            AutoLatinLanguage = _autoLatin.SelectedIndex == 1 ? "italian" : "english",
            AutoHanLanguage = _autoHan.SelectedIndex switch { 1 => "cantonese", 2 => "japanese", _ => "chinese" },
            Speed = _speed.Value, Pitch = (int)_pitch.Value
        };
        if (!System.Text.RegularExpressions.Regex.IsMatch(candidate.Region, @"\A[a-z][a-z0-9]{1,39}\z"))
            throw new ArgumentException("Azure 区域标识格式不正确。");
        foreach (var language in Languages) SpeechClient.CreateSsml(language.Sample, candidate, language.Mode);
        lock (_settings)
        {
            var previous = _settings.Snapshot();
            Apply(candidate);
            try { _save(); }
            catch { Apply(previous); throw; }
        }
        _key.Clear();
    }

    private void Apply(Settings candidate)
    {
        _settings.Region = candidate.Region;
        _settings.EncryptedApiKey = candidate.EncryptedApiKey;
        _settings.VoiceMode = candidate.VoiceMode;
        _settings.EnglishVoice = candidate.EnglishVoice;
        _settings.ChineseVoice = candidate.ChineseVoice;
        _settings.JapaneseVoice = candidate.JapaneseVoice;
        _settings.KoreanVoice = candidate.KoreanVoice;
        _settings.ItalianVoice = candidate.ItalianVoice;
        _settings.CantoneseVoice = candidate.CantoneseVoice;
        _settings.AutoLatinLanguage = candidate.AutoLatinLanguage;
        _settings.AutoHanLanguage = candidate.AutoHanLanguage;
        _settings.Speed = candidate.Speed;
        _settings.Pitch = candidate.Pitch;
    }

    private void RunSave()
    {
        try { Save(); _status.Text = "已保存。"; }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    private async Task PreviewAsync(string text, string mode, Button activeButton)
    {
        if (_disposed || _preview is not null) return;
        var icon = (TextBlock)activeButton.Content;
        var originalTip = activeButton.ToolTip;
        try
        {
            Save();
            _preview = new CancellationTokenSource();
            foreach (var button in _testButtons) button.IsEnabled = button == activeButton;
            icon.Text = "\uE71A";
            activeButton.ToolTip = "停止试听";
            System.Windows.Automation.AutomationProperties.SetName(activeButton, "停止试听");
            _cancel.IsEnabled = true;
            _status.Text = "正在合成并播放…";
            await _play(text, mode, _preview.Token);
            _status.Text = "校验成功，已播放。";
        }
        catch (OperationCanceledException) { _status.Text = _preview?.IsCancellationRequested == true ? "已停止。" : "请求超时，请重试。"; }
        catch (Exception ex) { _status.Text = ex.Message; }
        finally
        {
            _preview?.Dispose();
            _preview = null;
            icon.Text = "\uE768";
            activeButton.ToolTip = originalTip;
            System.Windows.Automation.AutomationProperties.SetName(activeButton, originalTip?.ToString() ?? "试听");
            foreach (var button in _testButtons) button.IsEnabled = true;
            _cancel.IsEnabled = false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _preview?.Cancel();
    }
}
