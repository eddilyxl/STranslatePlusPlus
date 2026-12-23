using System.Text.Json;
using System.Runtime.ExceptionServices;
using System.Runtime.CompilerServices;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using STranslate.Core;
using STranslate.Plugin;
using STranslate.Views;
using STranslate.ViewModels;
using STranslate.Services;
using iNKORE.UI.WPF.Modern;

namespace STranslate.Tests;

[Collection("WPF theme resources")]
public class InlineDictionarySettingsTests
{
    [Fact]
    public void CompactHotkeyIsOptInAndPersistsIndependently()
    {
        using var old = JsonSerializer.Deserialize<HotkeySettings>("""{"CrosswordTranslateByCtrlSameC":true}""")!;
        Assert.False(old.QuickTranslateEnabled);
        using var legacy = JsonSerializer.Deserialize<HotkeySettings>("""{"CtrlCcCompactMode":true}""")!;
        Assert.True(legacy.QuickTranslateEnabled);
        old.QuickTranslateEnabled = true;
        using var restored = JsonSerializer.Deserialize<HotkeySettings>(JsonSerializer.Serialize(old))!;
        Assert.True(restored.QuickTranslateEnabled);
        Assert.True(restored.CrosswordTranslateByCtrlSameC);
        Assert.Equal(old.OpenWindowHotkey.Key, restored.OpenWindowHotkey.Key);
    }

    [Fact]
    public void QuickSpeechChoiceUsesTheCurrentSettingsAndLanguage()
    {
        RunOnStaThread(() =>
        {
            var settings = new Settings();
            using var keys = new HotkeySettings();
            var service = (TranslateService)RuntimeHelpers.GetUninitializedObject(typeof(TranslateService));
            var i18n = (Internationalization)RuntimeHelpers.GetUninitializedObject(typeof(Internationalization));
            using var vm = new ViewModels.Pages.InlineDictionaryViewModel(settings, service, i18n, keys);
            var page = new Views.Pages.QuickTranslatePage(vm);
            page.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "HostLanguages", "zh-cn.xaml"))
            });
            static IEnumerable<ComboBox> Choices(DependencyObject parent)
            {
                foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
                    if (child is ComboBox combo) yield return combo;
                    else foreach (var item in Choices(child)) yield return item;
            }
            var choice = Assert.Single(Choices(page), c => c.SelectedValue is QuickSpeechTarget);
            Assert.Equal(0, choice.SelectedIndex);
            Assert.Equal("朗读译文", ((ComboBoxItem)choice.Items[1]).Content);
            choice.SelectedIndex = 1;
            Assert.Equal(QuickSpeechTarget.Translation, settings.QuickReadTarget);
            settings.QuickShowAudio = false;
            Assert.False(((UIElement)choice.Parent).IsEnabled);
            settings.QuickShowAudio = true;
            Assert.True(((UIElement)choice.Parent).IsEnabled);
            Assert.Equal(1, choice.SelectedIndex);
        });
    }

    [Fact]
    public void CompactResultReadsAndPausesTheConfiguredText()
    {
        RunOnStaThread(() =>
        {
            foreach (var target in Enum.GetValues<QuickSpeechTarget>()) CheckQuickPopup(target);
        });

        static void CheckQuickPopup(QuickSpeechTarget target)
        {
            var settings = new Settings { ColorScheme = ElementTheme.Light, InlineDictionaryEnabled = false, InlineDictionaryShowPronunciationButtons = false,
                QuickAccent = QuickEnglishAccent.British };
            using var keys = new HotkeySettings { QuickTranslateEnabled = true };
            var vm = (MainWindowViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainWindowViewModel));
            var tts = (TtsService)RuntimeHelpers.GetUninitializedObject(typeof(TtsService));
            var translate = (TranslateService)RuntimeHelpers.GetUninitializedObject(typeof(TranslateService));
            translate.Services = [];
            var player = new PlaybackStub();
            tts.Services = [new Service { Plugin = player }];
            SetField(vm, "<Settings>k__BackingField", settings);
            SetField(vm, "<HotkeySettings>k__BackingField", keys);
            SetField(vm, "<TranslateService>k__BackingField", translate);
            SetField(vm, "<TtsService>k__BackingField", tts);
            SetField(vm, "_inlinePronunciationLock", new SemaphoreSlim(1, 1));
            SetField(vm, "_audioPlayer", player);
            var window = new Window();
            using var controller = new InlineReadingController(window, new Controls.InputControl(), vm, settings);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            T Part<T>(string name) => (T)typeof(InlineReadingController).GetField(name, flags)!.GetValue(controller)!;
            var border = (Border)Part<System.Windows.Controls.Primitives.Popup>("_popup").Child;
            border.Resources.MergedDictionaries.Add(new iNKORE.UI.WPF.Modern.ThemeResources());
            border.Resources.MergedDictionaries.Add(new iNKORE.UI.WPF.Modern.Controls.XamlControlsResources());
            border.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/STranslate;component/Controls/IconButton.xaml", UriKind.Relative)
            });
            Size Render(string text, bool compact = true)
            {
                typeof(InlineReadingController).GetMethod("ResetContent", flags)!.Invoke(controller, [compact]);
                typeof(InlineReadingController).GetField("_lookupText", flags)!.SetValue(controller, "degradation");
                typeof(InlineReadingController).GetField("_speechLanguage", flags)!.SetValue(controller, LangEnum.English);
                typeof(InlineReadingController).GetField("_translationLanguage", flags)!.SetValue(controller, LangEnum.ChineseSimplified);
                typeof(InlineReadingController).GetMethod("DisplayTranslation", flags)!.Invoke(controller,
                    [new TranslateResult { Text = text, IsSuccess = true }]);
                border.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                border.Arrange(new Rect(border.DesiredSize));
                border.UpdateLayout();
                return border.DesiredSize;
            }
            var paragraph = Render(string.Concat(Enumerable.Repeat("这是一段很长的测试译文。", 100)));
            Assert.InRange(paragraph.Width, 200, 320);
            Assert.InRange(paragraph.Height, 200, 254);
            var audio = Part<StackPanel>("_translationAudio");
            Assert.False(Part<ScrollViewer>("_scroll").IsAncestorOf(audio));
            Assert.True(audio.TranslatePoint(new Point(audio.ActualWidth, 0), border).X <= paragraph.Width);
            var shortText = Render("退化");
            Assert.InRange(shortText.Width, 50, 140);
            Assert.InRange(shortText.Height, 24, 48);
            Assert.False(window.IsVisible);
            Assert.Equal("退化", Part<TextBlock>("_details").Text);
            Assert.Equal(settings.FontSize, Part<TextBlock>("_details").FontSize);
            foreach (var name in new[] { "_header", "_status", "_pronunciations" })
                Assert.Equal(Visibility.Collapsed, Part<FrameworkElement>(name).Visibility);
            Assert.Equal(Visibility.Visible, audio.Visibility);
            Assert.Equal(QuickSpeechTarget.Original, settings.QuickReadTarget);
            settings.QuickReadTarget = target;
            var saved = JsonSerializer.SerializeToElement(settings).GetProperty(nameof(Settings.QuickReadTarget));
            Assert.Equal(target, JsonSerializer.Deserialize<Settings>($$"""{"QuickReadTarget":{{saved.GetRawText()}}}""")!.QuickReadTarget);
            var button = Assert.IsType<Controls.IconButton>(Assert.Single(audio.Children.Cast<UIElement>()));
            button.ApplyTemplate();
            var nativeButton = Assert.IsType<Button>(button.Template.FindName("PART_Button", button));
            Assert.Same(button.Command, nativeButton.Command);
            nativeButton.Command!.Execute(null);
            if (target == QuickSpeechTarget.Original)
                Assert.Equal(("degradation", LangEnum.English, "en-GB"), player.Source);
            else
                Assert.Equal(("退化", LangEnum.ChineseSimplified, (string?)null), player.Source);
            nativeButton.Command.Execute(null);
            Assert.True(player.IsPaused);
            if (target == QuickSpeechTarget.Translation) player.Finish.TrySetResult();
            var popup = Part<System.Windows.Controls.Primitives.Popup>("_popup");
            typeof(InlineReadingController).GetMethod("ApplyAppearance", flags)!.Invoke(controller, null);
            popup.Placement = System.Windows.Controls.Primitives.PlacementMode.Absolute;
            popup.HorizontalOffset = 10;
            popup.VerticalOffset = 10;
            typeof(InlineReadingController).GetMethod("OpenCompactPopup", flags)!.Invoke(controller, null);
            void Flush() => window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            Flush();
            Assert.True(popup.IsOpen);
            Assert.True(popup.StaysOpen);
            Assert.True(button.ActualWidth >= 24 && button.ActualHeight >= 20);
            if (target == QuickSpeechTarget.Translation && !SystemParameters.HighContrast)
            {
                Part<TextBlock>("_details").Text = "or translation.";
                foreach (var style in Enum.GetValues<SurfaceStyle>().Append(SurfaceStyle.Classic))
                {
                    foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
                    {
                        if (SurfacePalette.ThemeFor(style) is { } required && required != theme) continue;
                        settings.ColorScheme = theme;
                        settings.Surface = style;
                        Flush();
                        var bg = Assert.IsType<SolidColorBrush>(border.Background).Color;
                        var fg = Assert.IsType<SolidColorBrush>(Part<TextBlock>("_details").Foreground).Color;
                        var expected = style == SurfaceStyle.Classic ? null : new SurfacePalette(style);
                        if (expected != null)
                        {
                            Assert.Equal(((SolidColorBrush)expected[ThemeKeys.SolidBackgroundFillColorSecondaryBrushKey]).Color, bg);
                            Assert.Equal(((SolidColorBrush)expected[ThemeKeys.TextFillColorPrimaryBrushKey]).Color, fg);
                        }
                        Assert.Equal(theme == ElementTheme.Light, bg.ScG > .5);
                        Assert.Equal(255, fg.A);
                        Assert.Equal(fg, ((SolidColorBrush)Part<TextBlock>("_status").Foreground).Color);
                        AssertReadable(bg, fg);
                        AssertReadable(bg, Assert.IsType<SolidColorBrush>(((iNKORE.UI.WPF.Modern.Controls.FontIcon)nativeButton.Content).Foreground).Color);
                    }
                }
            }
            controller.QueueOutsideClick(button.PointToScreen(new Point(3, 3)));
            Flush();
            Assert.True(popup.IsOpen);
            void RightClick(UIElement source)
            {
                var click = new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,
                    Environment.TickCount, System.Windows.Input.MouseButton.Right)
                {
                    RoutedEvent = System.Windows.Input.Mouse.PreviewMouseUpEvent
                };
                source.RaiseEvent(click);
                Flush();
                Assert.True(click.Handled);
                Assert.True(popup.IsOpen);
                Assert.True(Part<ToolTip>("_quickFeedback").IsOpen);
            }
            if (target == QuickSpeechTarget.Original)
            {
                Assert.Contains("Right-click", (string)nativeButton.ToolTip);
                RightClick(nativeButton);
                Assert.Equal(QuickSpeechTarget.Translation, settings.QuickReadTarget);
                Assert.Equal("Read translation", Part<ToolTip>("_quickFeedback").Content);
                Assert.Equal("degradation", player.Source.Item1);
                Assert.True(player.Token.IsCancellationRequested);
                player.Finish.TrySetResult();
                Flush();
                var changed = Assert.IsType<Controls.IconButton>(audio.Children[0]);
                player.Finish = new();
                changed.Command!.Execute(null);
                Assert.Equal(("退化", LangEnum.ChineseSimplified, (string?)null), player.Source);
                player.Unsupported = LangEnum.English;
                RightClick(changed);
                Assert.True(player.Token.IsCancellationRequested);
                Assert.Equal(QuickSpeechTarget.Original, settings.QuickReadTarget);
                Assert.False(audio.Children[0].IsEnabled);
                RightClick(audio);
                Assert.True(audio.Children[0].IsEnabled);
                Assert.Equal(QuickSpeechTarget.Translation, settings.QuickReadTarget);
                player.Finish.TrySetResult();
            }
            controller.QueueOutsideClick(border.PointToScreen(new Point(border.ActualWidth + 12, 4)));
            controller.DismissCompact();
            Assert.Null(Part<ToolTip?>("_quickFeedback"));
            Assert.NotEqual(true, Part<System.Windows.Threading.DispatcherTimer?>("_feedbackTimer")?.IsEnabled);
            Render("新译文");
            typeof(InlineReadingController).GetMethod("OpenCompactPopup", flags)!.Invoke(controller, null);
            Flush();
            Assert.True(popup.IsOpen);
            var reopened = Assert.IsType<Controls.IconButton>(audio.Children[0]);
            Assert.Contains("Read translation", (string)reopened.ToolTip);
            player.Finish = new();
            reopened.Command!.Execute(null);
            Assert.Equal(("新译文", LangEnum.ChineseSimplified, (string?)null), player.Source);
            player.Finish.TrySetResult();
            controller.QueueOutsideClick(border.PointToScreen(new Point(-12, 4)));
            Flush();
            Assert.False(popup.IsOpen);
            Assert.Null(Part<object?>("_outsideClicks"));
            Assert.Equal(settings.InlineDictionaryFontSize, Part<TextBlock>("_details").FontSize);
            Assert.Empty(audio.Children.Cast<UIElement>());
            Assert.Empty(Part<TextBlock>("_details").Text);
            Assert.False(player.IsPlaying);
            if (target == QuickSpeechTarget.Original)
            {
                Flush();
                keys.QuickTranslateEnabled = false;
                settings.QuickShowAudio = false;
                settings.InlineDictionaryEnabled = true;
                settings.InlineDictionaryShowPronunciationButtons = true;
                settings.InlineDictionaryFontSize = 13;
                player.Unsupported = LangEnum.Auto;
                Render("交易。", compact: false);
                popup.StaysOpen = false;
                popup.IsOpen = true;
                Flush();
                Assert.InRange(border.ActualWidth, 70, 108);
                Assert.InRange(border.ActualHeight, 24, 42);
                Button Speaker() => Assert.IsType<Button>(Assert.Single(audio.Children.Cast<UIElement>()));
                RightClick(Speaker());
                Assert.Equal(QuickSpeechTarget.Original, settings.QuickReadTarget);
                player.Finish = new();
                Speaker().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(("degradation", LangEnum.English, (string?)null), player.Source);
                RightClick(Speaker());
                Assert.True(player.Token.IsCancellationRequested);
                player.Finish.TrySetResult();
                Flush();
                player.Finish = new();
                Speaker().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(("交易。", LangEnum.ChineseSimplified, (string?)null), player.Source);
                player.Finish.TrySetResult();
                popup.IsOpen = false;
                Flush();
                Assert.Null(Part<ToolTip?>("_quickFeedback"));
            }
            window.Close();
        }
    }

    [Fact]
    public void PlaybackResumeBehaviorMigratesAndPersists()
    {
        var settings = JsonSerializer.Deserialize<Settings>("{}")!;
        Assert.Equal(InlineDictionaryResumeMode.Continue, settings.InlineDictionaryResumeBehavior);
        settings.InlineDictionaryResumeBehavior = InlineDictionaryResumeMode.Restart;
        var restored = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(new {
            settings.InlineDictionaryResumeBehavior
        }))!;
        Assert.Equal(InlineDictionaryResumeMode.Restart, restored.InlineDictionaryResumeBehavior);
    }

    [Theory]
    [InlineData(LangEnum.English, "en-US")]
    [InlineData(LangEnum.Japanese, null)]
    public async Task SameSpellingWithDifferentVoiceStartsNewSpeech(LangEnum nextLanguage, string? locale)
    {
        var player = new PlaybackStub();
        var tts = (TtsService)RuntimeHelpers.GetUninitializedObject(typeof(TtsService));
        tts.Services = [new Service { Plugin = player }];
        var vm = (MainWindowViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainWindowViewModel));
        SetField(vm, "<TtsService>k__BackingField", tts);
        SetField(vm, "_audioPlayer", player);
        SetField(vm, "_inlinePronunciationLock", new SemaphoreSlim(1, 1));
        vm.ToggleInlineTts("AI", LangEnum.English, "en-GB");
        Assert.True(vm.IsInlineTtsPlaying("AI", LangEnum.English, "en-GB"));
        Assert.False(vm.IsInlineTtsPlaying("AI"));
        Assert.False(vm.IsInlineTtsPlaying("AI", nextLanguage, locale));
        var first = player.Token;
        var oldPlayback = player.Finish;
        player.Finish = new();
        player.Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.ToggleInlineTts("AI", nextLanguage, locale);
        Assert.True(first.IsCancellationRequested);
        vm.ToggleInlineTts("AI", nextLanguage, locale);
        Assert.False(vm.IsInlineTtsPlaying("AI", nextLanguage, locale));
        Assert.False(player.IsPaused);
        oldPlayback.TrySetResult();
        await player.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(("AI", nextLanguage, locale), player.Source);
        Assert.True(vm.IsInlineTtsPlaying("AI", nextLanguage, locale));
        vm.ToggleInlineTts("AI", nextLanguage, locale);
        Assert.True(vm.IsInlineTtsPaused("AI", nextLanguage, locale));
        Assert.False(vm.IsInlineTtsPaused("AI", LangEnum.English, "en-GB"));
        player.Finish.TrySetResult();
    }

    [Theory]
    [InlineData(false, InlineDictionaryResumeMode.Continue)]
    [InlineData(false, InlineDictionaryResumeMode.Restart)]
    [InlineData(true, InlineDictionaryResumeMode.Continue)]
    [InlineData(true, InlineDictionaryResumeMode.Restart)]
    public void PausedPlaybackContinuesOrQueuesRestart(bool tts, InlineDictionaryResumeMode behavior)
    {
        var player = new PlaybackStub();
        var vm = (MainWindowViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainWindowViewModel));
        var ttsService = (TtsService)RuntimeHelpers.GetUninitializedObject(typeof(TtsService));
        ttsService.Services = [new Service { Plugin = player }];
        SetField(vm, "<Settings>k__BackingField", new Settings { InlineDictionaryResumeBehavior = behavior });
        SetField(vm, "<TtsService>k__BackingField", ttsService);
        SetField(vm, "_audioPlayer", player);
        // 阻塞新请求，验证取消旧播放并排队重播，而不调用网络或音频设备。
        using var gate = new SemaphoreSlim(0, 1);
        SetField(vm, "_inlinePronunciationLock", gate);
        using var previous = new CancellationTokenSource();
        var prefix = tts ? "_inlineTts" : "_inlinePronunciation";
        SetField(vm, prefix + "Cts", previous);
        SetField(vm, prefix + (tts ? "Text" : "Url"), "test");
        if (tts) SetField(vm, "_inlineTtsStarted", true);
        void Click() { if (tts) vm.ToggleInlineTts("test"); else vm.ToggleInlinePronunciation("test"); }

        Click();
        Assert.True(player.IsPaused);
        Assert.False(previous.IsCancellationRequested);
        Click();
        var current = (CancellationTokenSource)typeof(MainWindowViewModel).GetField(prefix + "Cts", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
        if (behavior == InlineDictionaryResumeMode.Continue)
        {
            Assert.Same(previous, current);
            Assert.True(player.IsPlaying);
            Assert.Equal(1, player.ResumeCalls);
        }
        else
        {
            Assert.True(previous.IsCancellationRequested);
            Assert.NotSame(previous, current);
            Assert.Equal(0, player.ResumeCalls);
            current.Cancel();
        }
    }

    private static void SetField(MainWindowViewModel vm, string name, object value) =>
        typeof(MainWindowViewModel).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(vm, value);

    private sealed class PlaybackStub : IAudioPlayer, ITtsPlugin, ITtsPlaybackControl, ISourceSpeech
    {
        public (string, LangEnum, string?) Source { get; private set; }
        public TaskCompletionSource Finish { get; set; } = new();
        public TaskCompletionSource? Started { get; set; }
        public LangEnum? Unsupported { get; set; }
        public CancellationToken Token { get; private set; }
        public bool SupportsSourceLanguage(LangEnum language) => language != Unsupported;
        public Task SpeakSourceAsync(string text, LangEnum language, string? englishLocale, CancellationToken cancellationToken)
        {
            Source = (text, language, englishLocale);
            Token = cancellationToken;
            Started?.TrySetResult();
            return Finish.Task;
        }
        public bool IsPlaying { get; private set; } = true;
        public bool IsPaused { get; private set; }
        public int ResumeCalls { get; private set; }
        public event EventHandler? PlaybackStateChanged;
        public void Pause() { IsPlaying = false; IsPaused = true; PlaybackStateChanged?.Invoke(this, EventArgs.Empty); }
        public void Resume() { ResumeCalls++; IsPlaying = true; IsPaused = false; PlaybackStateChanged?.Invoke(this, EventArgs.Empty); }
        public Task PlayAudioAsync(string text, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task PlayAsync(string url, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task PlayAsync(byte[] data, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task PlayAsync(AudioData data, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public void Init(IPluginContext context) => throw new NotSupportedException();
        public Control GetSettingUI() => throw new NotSupportedException();
        public void Dispose() { }
    }

    [Fact]
    public void SelectionPopupAnchorCoversMultilineSelection()
    {
        var firstLine = new Rect(42, 8, 36, 18);
        var lastLine = new Rect(12, 44, 51, 18);
        var bounds = InlineReadingController.GetSelectionBounds(firstLine, lastLine);

        Assert.Equal(new Rect(12, 8, 66, 54), bounds);
    }

    [Fact]
    public void AppearanceAndTranslatorMigrateAndRoundTrip()
    {
        var settings = JsonSerializer.Deserialize<Settings>("""{"InlineDictionaryEnabled":true}""")!;
        Assert.Equal("", settings.InlineDictionaryTranslationServiceId);
        Assert.True(settings.InlineDictionaryUseThemeBackground);
        Assert.Equal(1, settings.InlineDictionaryBackgroundOpacity);
        settings.InlineDictionaryTranslationServiceId = "chosen-service";
        settings.InlineDictionaryUseThemeBackground = false;
        settings.InlineDictionaryBackgroundColor = " e8f3ec ";
        settings.InlineDictionaryBackgroundOpacity = 0.65;
        var preferences = JsonSerializer.SerializeToElement(settings).EnumerateObject()
            .Where(property => property.Name.StartsWith("InlineDictionary", StringComparison.Ordinal))
            .ToDictionary(property => property.Name, property => property.Value);
        var saved = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(preferences))!;
        Assert.Equal("chosen-service", saved.InlineDictionaryTranslationServiceId);
        Assert.False(saved.InlineDictionaryUseThemeBackground);
        Assert.Equal("#E8F3EC", saved.InlineDictionaryBackgroundColor);
        Assert.Equal(0.65, saved.InlineDictionaryBackgroundOpacity);
    }

    [Fact]
    public void AppearanceRejectsInvalidPersistedValues()
    {
        var settings = new Settings();
        foreach (var (value, expected) in new[] { (-1d, 0.2), (3d, 1d), (0.654, 0.65), (double.NaN, 1d), (double.PositiveInfinity, 1d) })
        {
            settings.InlineDictionaryBackgroundOpacity = value;
            Assert.Equal(expected, settings.InlineDictionaryBackgroundOpacity);
        }
        foreach (var color in new[] { "invalid", "#80112233", "", null })
        {
            settings.InlineDictionaryBackgroundColor = color!;
            Assert.Equal("#202020", settings.InlineDictionaryBackgroundColor);
        }
        settings.InlineDictionaryTranslationServiceId = null!;
        Assert.Equal("", settings.InlineDictionaryTranslationServiceId);
    }

    private static void AssertReadable(Color background, Color foreground)
    {
        static double Luminance(Color c) => .2126 * c.ScR + .7152 * c.ScG + .0722 * c.ScB;
        var a = Luminance(background);
        var b = Luminance(foreground);
        Assert.True((Math.Max(a, b) + .05) / (Math.Min(a, b) + .05) >= 4.5, $"{background} / {foreground}");
    }

    [Fact]
    public void UnreadableThemeTextFallsBackToContrastingInk()
    {
        var dark = Color.FromRgb(30, 30, 30);
        Assert.Equal(Colors.White, InlineReadingController.ReadableForeground(dark, Brushes.Black).Color);
        Assert.Equal(Colors.Black, InlineReadingController.ReadableForeground(Colors.White, Brushes.White).Color);
    }

    [Fact]
    public void BackgroundOpacityAndContrastDoNotMakeTextTransparent()
    {
        RunOnStaThread(() => {
            var settings = new Settings { InlineDictionaryBackgroundOpacity = 0.4 };
            var background = InlineReadingController.CreateBackgroundBrush(settings, Colors.Navy);
            Assert.Equal(Colors.Navy, background.Color);
            Assert.Equal(0.4, background.Opacity);
            Assert.Equal(Colors.White, InlineReadingController.GetContrastColor(background.Color));
            settings.InlineDictionaryUseThemeBackground = false;
            settings.InlineDictionaryBackgroundColor = "#E8F3EC";
            background = InlineReadingController.CreateBackgroundBrush(settings, Colors.Navy);
            Assert.Equal(Color.FromRgb(232, 243, 236), background.Color);
            var textColor = InlineReadingController.GetContrastColor(background.Color);
            Assert.Equal(Colors.Black, textColor);
            Assert.Equal(255, textColor.A);
        });
    }

    [Fact]
    public void FontSizeNormalizesInvalidValues()
    {
        var settings = new Settings();
        foreach (var (value, expected) in new[] { (8d, 10d), (22d, 18d), (13.4d, 13d), (double.NaN, 11d), (double.PositiveInfinity, 11d) })
        {
            settings.InlineDictionaryFontSize = value;
            Assert.Equal(expected, settings.InlineDictionaryFontSize);
        }
    }

    [Theory]
    [InlineData(10)]
    [InlineData(18)]
    public void PronunciationLayoutFitsAtFontSizeLimits(double fontSize)
    {
        RunOnStaThread(() => {
            var result = PronunciationResult();
            result.Symbols[0].Phonetic = new string('a', 80);
            var rows = new StackPanel();
            InlineReadingController.RenderPronunciations(result, new Settings { InlineDictionaryFontSize = fontSize }, rows, new StackPanel(), AudioButton);
            rows.Measure(new Size(140, double.PositiveInfinity));
            rows.Arrange(new Rect(0, 0, 140, rows.DesiredSize.Height));
            var row = (Grid)rows.Children[0];
            var phonetic = row.Children.OfType<TextBlock>().Last();
            var button = Assert.Single(row.Children.OfType<Button>());
            Assert.Equal(fontSize, phonetic.FontSize);
            var textRight = phonetic.TranslatePoint(new Point(phonetic.ActualWidth, 0), row).X;
            var buttonLeft = button.TranslatePoint(new Point(), row).X;
            Assert.True(buttonLeft >= textRight - 0.1);
            Assert.True(buttonLeft + button.ActualWidth <= 140.1);
        });
    }

    [Theory]
    [InlineData(false, InlineDictionaryAccentMode.Both, 2)]
    [InlineData(false, InlineDictionaryAccentMode.American, 1)]
    [InlineData(false, InlineDictionaryAccentMode.British, 1)]
    [InlineData(false, InlineDictionaryAccentMode.None, 0)]
    [InlineData(true, InlineDictionaryAccentMode.Both, 2)]
    [InlineData(true, InlineDictionaryAccentMode.American, 1)]
    [InlineData(true, InlineDictionaryAccentMode.British, 1)]
    [InlineData(true, InlineDictionaryAccentMode.None, 0)]
    public void AccentSelectionAppliesInBothDisplayModes(bool compact, InlineDictionaryAccentMode accent, int count)
    {
        RunOnStaThread(() => {
            var settings = new Settings { InlineDictionaryCompactMode = compact, InlineDictionaryAccent = accent };
            var rows = new StackPanel();
            var header = new StackPanel();
            InlineReadingController.RenderPronunciations(PronunciationResult(), settings, rows, header, AudioButton);
            Assert.Equal(compact ? 0 : count, rows.Children.Count);
            Assert.Equal(compact ? count : 0, header.Children.Count);
            var buttons = rows.Children.OfType<Grid>().SelectMany(row => row.Children.OfType<Button>())
                .Concat(header.Children.OfType<StackPanel>().SelectMany(group => group.Children.OfType<Button>())).ToArray();
            Assert.Equal(count, buttons.Length);
            if (accent == InlineDictionaryAccentMode.American)
                Assert.Equal("https://example.com/us.mp3", Assert.Single(buttons).Tag);
            if (accent == InlineDictionaryAccentMode.British)
                Assert.Equal("https://example.com/uk.mp3", Assert.Single(buttons).Tag);
            if (accent == InlineDictionaryAccentMode.None)
            {
                Assert.Empty(header.Children);
                Assert.Equal(Visibility.Collapsed, header.Visibility);
                Assert.Equal(Visibility.Collapsed, rows.Visibility);
            }
        });
    }

    [Fact]
    public void MissingSelectedAccentDoesNotPlayAnotherAccent()
    {
        RunOnStaThread(() => {
            var settings = new Settings { InlineDictionaryAccent = InlineDictionaryAccentMode.British };
            var result = PronunciationResult();
            result.Symbols[0].AudioUrl = "";
            var rows = new StackPanel();
            var header = new StackPanel();
            InlineReadingController.RenderPronunciations(result, settings, rows, header, AudioButton);
            Assert.Empty(Assert.IsType<Grid>(Assert.Single(rows.Children)).Children.OfType<Button>());
            Assert.Empty(header.Children);
            settings.InlineDictionaryCompactMode = true;
            InlineReadingController.RenderPronunciations(result, settings, rows, header, AudioButton);
            Assert.Empty(rows.Children);
            Assert.Empty(header.Children);
        });
    }

    [Fact]
    public void CompactModeKeepsDefinitionsAndPartOfSpeechWithoutChangingFullModePreferences()
    {
        var settings = new Settings { InlineDictionaryShowDefinitions = false, InlineDictionaryShowPartOfSpeech = false };
        var fullModeText = InlineReadingController.FormatDictionary(Result(), settings);
        settings.InlineDictionaryCompactMode = true;
        Assert.Equal("adj. 快速的", InlineReadingController.FormatDictionary(Result(), settings));
        settings.InlineDictionaryCompactMode = false;
        Assert.Equal(fullModeText, InlineReadingController.FormatDictionary(Result(), settings));
        Assert.False(settings.InlineDictionaryShowDefinitions);
        Assert.False(settings.InlineDictionaryShowPartOfSpeech);
        Assert.True(settings.InlineDictionaryShowOtherForms);
        Assert.True(settings.InlineDictionaryShowComparative);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void PronunciationButtonsFollowVisiblePhonetics(bool phonetics, bool audio)
    {
        RunOnStaThread(() => {
            var settings = new Settings {
                InlineDictionaryShowPhonetics = phonetics,
                InlineDictionaryShowPronunciationButtons = audio
            };
            var rows = new StackPanel();
            var header = new StackPanel();
            InlineReadingController.RenderPronunciations(PronunciationResult(), settings, rows, header, AudioButton);

            Assert.Equal(phonetics ? 2 : 0, rows.Children.Count);
            Assert.Equal(!phonetics && audio ? 2 : 0, header.Children.Count);
            Assert.Equal(phonetics ? Visibility.Visible : Visibility.Collapsed, rows.Visibility);
            Assert.Equal(!phonetics && audio ? Visibility.Visible : Visibility.Collapsed, header.Visibility);
            foreach (Grid row in rows.Children)
                Assert.Equal(audio ? 1 : 0, row.Children.OfType<Button>().Count());
            if (phonetics && audio)
            {
                rows.Measure(new Size(220, double.PositiveInfinity));
                rows.Arrange(new Rect(0, 0, 220, rows.DesiredSize.Height));
                foreach (Grid row in rows.Children)
                {
                    var phonetic = row.Children.OfType<TextBlock>().Last();
                    var button = Assert.Single(row.Children.OfType<Button>());
                    Assert.InRange(phonetic.ActualWidth - phonetic.DesiredSize.Width, -0.1, 0.1);
                    Assert.InRange(button.TranslatePoint(new Point(), phonetic).X - phonetic.ActualWidth, -0.1, 0.1);
                }
            }
            var buttons = rows.Children.OfType<Grid>().SelectMany(row => row.Children.OfType<Button>())
                .Concat(header.Children.OfType<StackPanel>().SelectMany(group => group.Children.OfType<Button>())).ToArray();
            Assert.Equal(audio ? new[] { "https://example.com/uk.mp3", "https://example.com/us.mp3" } : [], buttons.Select(button => button.Tag));

            InlineReadingController.RenderPronunciations(null, settings, rows, header, AudioButton);
            Assert.Empty(rows.Children);
            Assert.Empty(header.Children);
            Assert.Equal(Visibility.Collapsed, rows.Visibility);
            Assert.Equal(Visibility.Collapsed, header.Visibility);
        });
    }

    [Fact]
    public void MissingPhoneticsAndAudioUseOnlyAppropriateFallbacks()
    {
        RunOnStaThread(() => {
            var settings = new Settings();
            var result = PronunciationResult();
            var rows = new StackPanel();
            var header = new StackPanel();
            result.Symbols[0].AudioUrl = "";
            result.Symbols[1].Phonetic = "";
            InlineReadingController.RenderPronunciations(result, settings, rows, header, AudioButton);
            Assert.Empty(((Grid)rows.Children[0]).Children.OfType<Button>());
            var american = Assert.Single(Assert.IsType<StackPanel>(Assert.Single(header.Children)).Children.OfType<Button>());
            Assert.Equal("https://example.com/us.mp3", american.Tag);

            result.Symbols[1].AudioUrl = "";
            InlineReadingController.RenderPronunciations(result, settings, rows, header, AudioButton);
            var fallback = Assert.IsType<Button>(Assert.Single(header.Children));
            Assert.Equal("", fallback.Tag);
            Assert.Equal("", fallback.ToolTip);
        });
    }

    [Fact]
    public void LongPhoneticsWrapWithoutOverlappingPronunciationButton()
    {
        RunOnStaThread(() => {
            var result = PronunciationResult();
            result.Symbols[0].Phonetic = new string('a', 80);
            var rows = new StackPanel();
            InlineReadingController.RenderPronunciations(result, new Settings(), rows, new StackPanel(), AudioButton);
            rows.Measure(new Size(140, double.PositiveInfinity));
            rows.Arrange(new Rect(0, 0, 140, rows.DesiredSize.Height));
            var row = (Grid)rows.Children[0];
            var phonetic = row.Children.OfType<TextBlock>().Last();
            var button = Assert.Single(row.Children.OfType<Button>());
            var textRight = phonetic.TranslatePoint(new Point(phonetic.ActualWidth, 0), row).X;
            var buttonLeft = button.TranslatePoint(new Point(), row).X;
            Assert.True(buttonLeft >= textRight - 0.1);
            Assert.True(buttonLeft + button.ActualWidth <= 140.1);
            Assert.True(phonetic.ActualHeight > button.ActualHeight);
        });
    }

    private static Button AudioButton(string url, string label) => new() { Width = 24, Height = 24, Tag = url, ToolTip = label };

    private static DictionaryResult PronunciationResult() => new() {
        ResultType = DictionaryResultType.Success,
        Symbols = [
            new Symbol { Label = "uk", Phonetic = "rest", AudioUrl = "https://example.com/uk.mp3" },
            new Symbol { Label = "us", Phonetic = "rest", AudioUrl = "https://example.com/us.mp3" }
        ]
    };

    private static void RunOnStaThread(Action action)
    {
        Exception? exception = null;
        var thread = new Thread(() => {
            try { action(); }
            catch (Exception ex) { exception = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (exception != null) ExceptionDispatchInfo.Capture(exception).Throw();
    }

    private static readonly string[] WordFormSettings = [
        nameof(Settings.InlineDictionaryShowPlural),
        nameof(Settings.InlineDictionaryShowPastTense),
        nameof(Settings.InlineDictionaryShowPastParticiple),
        nameof(Settings.InlineDictionaryShowPresentParticiple),
        nameof(Settings.InlineDictionaryShowThirdPersonSingular)
    ];

    [Theory]
    [InlineData(nameof(Settings.InlineDictionaryShowPlural), "复数")]
    [InlineData(nameof(Settings.InlineDictionaryShowPastTense), "过去式")]
    [InlineData(nameof(Settings.InlineDictionaryShowPastParticiple), "过去分词")]
    [InlineData(nameof(Settings.InlineDictionaryShowPresentParticiple), "现在分词")]
    [InlineData(nameof(Settings.InlineDictionaryShowThirdPersonSingular), "第三人称单数")]
    public void WordFormsCanBeHiddenIndependently(string property, string label)
    {
        var settings = new Settings();
        var before = InlineReadingController.FormatDictionary(Result(), settings);
        typeof(Settings).GetProperty(property)!.SetValue(settings, false);
        var after = InlineReadingController.FormatDictionary(Result(), settings);

        Assert.Contains(label + "：", before);
        Assert.DoesNotContain(label + "：", after);
        Assert.Equal(before.Split('\n').Where(line => !line.StartsWith(label + "：", StringComparison.Ordinal)), after.Split('\n'));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void ComparativeAndSuperlativeAreIndependent(bool comparative, bool superlative)
    {
        var settings = new Settings {
            InlineDictionaryShowComparative = comparative,
            InlineDictionaryShowSuperlative = superlative
        };

        var text = InlineReadingController.FormatDictionary(Result(), settings);

        Assert.Equal(comparative, text.Contains("比较级：faster"));
        Assert.Equal(superlative, text.Contains("最高级：fastest"));
        Assert.Contains("adj. 快速的", text);
    }

    [Fact]
    public void DefinitionsPartOfSpeechAndOtherFormsCanBeHiddenSeparately()
    {
        var settings = new Settings { InlineDictionaryShowPartOfSpeech = false };
        var text = InlineReadingController.FormatDictionary(Result(), settings);
        Assert.Contains("快速的", text);
        Assert.DoesNotContain("adj.", text);
        Assert.Contains("过去式：fasted", text);

        settings.InlineDictionaryShowDefinitions = false;
        settings.InlineDictionaryShowOtherForms = false;
        text = InlineReadingController.FormatDictionary(Result(), settings);
        Assert.DoesNotContain("快速的", text);
        Assert.DoesNotContain("过去式", text);
        Assert.Contains("比较级：faster", text);
        Assert.Contains("最高级：fastest", text);
    }

    [Fact]
    public void OldSettingsKeepExistingContentAndNewPreferencesRoundTrip()
    {
        var settings = JsonSerializer.Deserialize<Settings>("""{"InlineDictionaryEnabled":true}""")!;
        Assert.False(settings.InlineDictionaryCompactMode);
        Assert.Equal(11, settings.InlineDictionaryFontSize);
        Assert.Equal(InlineDictionaryAccentMode.Both, settings.InlineDictionaryAccent);
        Assert.True(settings.InlineDictionaryShowPhonetics);
        Assert.True(settings.InlineDictionaryShowPronunciationButtons);
        Assert.True(settings.InlineDictionaryShowDefinitions);
        Assert.True(settings.InlineDictionaryShowPartOfSpeech);
        Assert.True(settings.InlineDictionaryShowComparative);
        Assert.True(settings.InlineDictionaryShowSuperlative);
        Assert.True(settings.InlineDictionaryShowOtherForms);
        foreach (var property in WordFormSettings)
        {
            Assert.Equal(true, typeof(Settings).GetProperty(property)!.GetValue(settings));
            typeof(Settings).GetProperty(property)!.SetValue(settings, false);
        }

        settings.InlineDictionaryShowPhonetics = false;
        settings.InlineDictionaryShowPronunciationButtons = false;
        settings.InlineDictionaryShowComparative = false;
        settings.InlineDictionaryShowOtherForms = false;
        settings.InlineDictionaryCompactMode = true;
        settings.InlineDictionaryAccent = InlineDictionaryAccentMode.American;
        settings.InlineDictionaryFontSize = 14;
        var saved = JsonSerializer.SerializeToElement(settings);
        var preferences = saved.EnumerateObject()
            .Where(property => property.Name.StartsWith("InlineDictionary", StringComparison.Ordinal))
            .ToDictionary(property => property.Name, property => property.Value);
        var restored = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(preferences))!;
        Assert.True(restored.InlineDictionaryEnabled);
        Assert.True(restored.InlineDictionaryCompactMode);
        Assert.Equal(14, restored.InlineDictionaryFontSize);
        Assert.Equal(InlineDictionaryAccentMode.American, restored.InlineDictionaryAccent);
        Assert.False(restored.InlineDictionaryShowPhonetics);
        Assert.False(restored.InlineDictionaryShowPronunciationButtons);
        Assert.False(restored.InlineDictionaryShowComparative);
        Assert.False(restored.InlineDictionaryShowOtherForms);
        Assert.True(restored.InlineDictionaryShowSuperlative);
        foreach (var property in WordFormSettings)
            Assert.Equal(false, typeof(Settings).GetProperty(property)!.GetValue(restored));
    }

    private static DictionaryResult Result() => new() {
        ResultType = DictionaryResultType.Success,
        DictMeans = [new DictMean { PartOfSpeech = "adj.", Means = ["快速的"] }],
        PastTense = ["fasted"],
        Plurals = ["fasts"],
        PastParticiple = ["fasted"],
        PresentParticiple = ["fasting"],
        ThirdPersonSingular = ["fasts"],
        Comparative = ["faster"],
        Superlative = ["fastest"]
    };
}
