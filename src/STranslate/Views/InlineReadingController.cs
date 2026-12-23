using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Input;
using Gma.System.MouseKeyHook;
using STranslate.Core;
using STranslate.Plugin;
using STranslate.ViewModels;
using STranslate.Controls;
using STranslate.Helpers;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Automation;
using System.Windows.Data;
using iNKORE.UI.WPF.Modern;
using Modern = iNKORE.UI.WPF.Modern.Controls;

namespace STranslate.Views;

internal sealed class InlineReadingController : IDisposable
{
    private readonly Window _window;
    private readonly InputControl _input;
    private readonly MainWindowViewModel _vm;
    private readonly Settings _settings;
    private readonly Popup _popup;
    private readonly TextBlock _word;
    private readonly TextBlock _status;
    private readonly StackPanel _pronunciations;
    private readonly StackPanel _headerAudio;
    private readonly Grid _header;
    private readonly StackPanel _translationAudio;
    private ToolTip? _quickFeedback;
    private DispatcherTimer? _feedbackTimer;
    private readonly TextBlock _details;
    private readonly ScrollViewer _scroll;
    private LangEnum _speechLanguage;
    private LangEnum _translationLanguage;
    private IKeyboardMouseEvents? _outsideClicks;
    private bool _compact;
    private readonly Dictionary<string, DictionaryResult> _dictionaryCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Key, Control Button, string Label, bool IsTts)> _pronunciationButtons = [];
    private CancellationTokenSource? _debounce;
    private CancellationTokenSource? _request;
    private int _selectionStart;
    private int _selectionLength;
    private string _lookupText = "";
    private DictionaryResult? _displayedDictionary;
    private bool _displayedTranslation;
    private TextBox? _selectionBox;

    public bool IsPopupOpen => !_compact && _popup.IsOpen;

    public InlineReadingController(Window window, InputControl input, MainWindowViewModel vm, Settings settings)
    {
        _window = window; _input = input; _vm = vm; _settings = settings;
        _word = new TextBlock { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        _headerAudio = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
        _header = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_headerAudio, 1);
        _header.Children.Add(_word); _header.Children.Add(_headerAudio);
        _status = new TextBlock { Margin = new Thickness(0, 0, 0, 4), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        _pronunciations = new StackPanel { Margin = new Thickness(0, 0, 0, 4), Visibility = Visibility.Collapsed };
        _details = new TextBlock { TextWrapping = TextWrapping.Wrap };
        _translationAudio = new StackPanel { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top,
            Background = Brushes.Transparent, Visibility = Visibility.Collapsed };
        _translationAudio.PreviewMouseRightButtonUp += OnQuickAudioRightClick;
        ApplyFontSize();
        var translationRow = new Grid();
        translationRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        translationRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_translationAudio, 1);
        var body = new StackPanel { Children = { _status, _pronunciations, _details } };
        _scroll = new ScrollViewer { MaxHeight = 240, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = body };
        translationRow.Children.Add(_scroll); translationRow.Children.Add(_translationAudio);
        var content = new StackPanel { Children = { _header, translationRow } };
        _popup = new Popup {
            Placement = PlacementMode.RelativePoint, AllowsTransparency = true, StaysOpen = false,
            Child = new Border {
                MaxWidth = 320, Padding = new Thickness(10), CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1), Child = content
            }
        };
        ((Border)_popup.Child).SetResourceReference(Border.BorderBrushProperty, ThemeKeys.CardStrokeColorDefaultBrushKey);
        _popup.Opened += (_, _) => ApplyAppearance();
        ThemeManager.AddActualThemeChangedHandler(_window, OnThemeChanged);
        _popup.Closed += OnPopupClosed;
        _vm.HotkeySettings.PropertyChanged += OnHotkeyChanged;
        _settings.PropertyChanged += OnSettingsChanged;
        _window.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnMouseUp), true);
        _window.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnMouseDown), true);
        _window.AddHandler(UIElement.PreviewKeyUpEvent, new KeyEventHandler(OnKeyUp), true);
        _vm.PropertyChanged += OnViewModelChanged;
        _vm.AudioPlaybackStateChanged += OnAudioPlaybackStateChanged;
        _vm.TranslateService.Services.CollectionChanged += OnServicesChanged;
        foreach (var service in _vm.TranslateService.Services) Watch(service, true);
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Settings.InlineDictionaryResumeBehavior) or nameof(Settings.QuickResumeBehavior)) UpdatePronunciationButtons();
        if (e.PropertyName is nameof(Settings.InlineDictionaryFontSize) or nameof(Settings.FontSize) or nameof(Settings.FontFamily))
        {
            ApplyFontSize();
            ApplyAppearance();
        }
        if (e.PropertyName is nameof(Settings.Surface) or nameof(Settings.ColorScheme) or nameof(Settings.InlineDictionaryUseThemeBackground) or nameof(Settings.InlineDictionaryBackgroundColor) or nameof(Settings.InlineDictionaryBackgroundOpacity) or nameof(Settings.QuickBackgroundOpacity))
        {
            ApplyAppearance();
            if (_displayedDictionary != null && _popup.IsOpen) ShowPronunciations(_displayedDictionary, _lookupText);
        }
        if (e.PropertyName is nameof(Settings.SourceLang) or nameof(Settings.TargetLang) or nameof(Settings.Language)
            || (_compact && e.PropertyName == nameof(Settings.QuickTranslationServiceId))
            || (!_compact && e.PropertyName is nameof(Settings.InlineDictionaryEnabled) or nameof(Settings.InlineDictionaryTranslationServiceId))) Clear();
        else if (_displayedTranslation && e.PropertyName == nameof(Settings.QuickReadTarget))
        {
            if (_settings.QuickReadTarget == QuickSpeechTarget.Translation)
                _vm.StopQuickSpeech(_lookupText, _speechLanguage);
            else
                _vm.StopQuickSpeech(_details.Text, _translationLanguage);
            ShowTranslationAudio();
        }
        else if (_compact)
        {
            if (_displayedTranslation && e.PropertyName is nameof(Settings.QuickShowAudio) or nameof(Settings.QuickAccent) or nameof(Settings.FontSize))
                ShowTranslationAudio();
        }
        else if ((e.PropertyName?.StartsWith("InlineDictionaryShow", StringComparison.Ordinal) == true ||
                  e.PropertyName is nameof(Settings.InlineDictionaryCompactMode) or nameof(Settings.InlineDictionaryAccent) or nameof(Settings.InlineDictionaryFontSize)) &&
                 _popup.IsOpen)
        {
            if (_displayedDictionary != null)
            {
                _details.Text = FormatDictionary(_displayedDictionary, _settings);
                ShowPronunciations(_displayedDictionary, _lookupText);
            }
            else if (_displayedTranslation) ShowTranslationAudio();
        }
    }

    private void ApplyFontSize()
    {
        var size = _compact ? _settings.FontSize : _settings.InlineDictionaryFontSize;
        var family = new FontFamily(_settings.FontFamily);
        _word.FontSize = size;
        _status.FontSize = _details.FontSize = size;
        _word.FontFamily = _status.FontFamily = _details.FontFamily = family;
        _details.LineHeight = _compact ? double.NaN : size + 5;
    }

    private void OnThemeChanged(object sender, RoutedEventArgs e)
    {
        if (_popup.IsOpen && e.OriginalSource == _window) ApplyAppearance();
    }

    private void ApplyAppearance()
    {
        var border = (Border)_popup.Child;
        var useTheme = _compact || _settings.InlineDictionaryUseThemeBackground;
        // Popup 有独立的视觉树，先应用与主窗口一致的主题，再从同一层读取面板和文字颜色。
        ThemeManager.SetRequestedTheme(border, _settings.ColorScheme);
        SurfacePalette.Apply(border, useTheme ? _settings.ActiveSurface : SurfaceStyle.Classic);
        var key = _compact ? ThemeKeys.SolidBackgroundFillColorSecondaryBrushKey : ThemeKeys.SolidBackgroundFillColorBaseBrushKey;
        var panel = (border.TryFindResource(key) as SolidColorBrush)?.Color ?? SystemColors.WindowColor;
        var background = _compact
            ? new SolidColorBrush(panel) { Opacity = _settings.QuickBackgroundOpacity }
            : CreateBackgroundBrush(_settings, panel);
        var text = useTheme ? border.TryFindResource(ThemeKeys.TextFillColorPrimaryBrushKey) as SolidColorBrush : null;
        var foreground = ReadableForeground(background.Color, text);
        border.Background = background;
        border.Child.SetValue(TextBlock.ForegroundProperty, foreground);
        // ScrollViewer 和 TextBlock 的默认样式可能覆盖继承的前景色。
        _word.Foreground = _status.Foreground = _details.Foreground = foreground;
    }

    internal static SolidColorBrush CreateBackgroundBrush(Settings settings, Color themeColor) =>
        new(settings.InlineDictionaryUseThemeBackground ? themeColor : (Color)ColorConverter.ConvertFromString(settings.InlineDictionaryBackgroundColor)) {
            Opacity = settings.InlineDictionaryBackgroundOpacity
        };

    private static double Luminance(Color color) => .2126 * color.ScR + .7152 * color.ScG + .0722 * color.ScB;

    internal static Color GetContrastColor(Color color) => Luminance(color) > 0.179 ? Colors.Black : Colors.White;

    internal static SolidColorBrush ReadableForeground(Color background, SolidColorBrush? text)
    {
        if (text != null)
        {
            var a = Luminance(background);
            var b = Luminance(text.Color);
            if ((Math.Max(a, b) + .05) >= 4.5 * (Math.Min(a, b) + .05))
                return text.Color.A == 255 && text.Opacity == 1 ? text : new SolidColorBrush(text.Color with { A = 255 });
        }
        return GetContrastColor(background) == Colors.Black ? Brushes.Black : Brushes.White;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.InputText)) Clear();
    }

    private void OnServicesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _dictionaryCache.Clear();
        if (e.OldItems != null) foreach (Service service in e.OldItems) Watch(service, false);
        if (e.NewItems != null) foreach (Service service in e.NewItems) Watch(service, true);
        Clear();
    }

    private void Watch(Service service, bool subscribe)
    {
        if (subscribe) service.PropertyChanged += OnServiceSettingsChanged;
        else service.PropertyChanged -= OnServiceSettingsChanged;
        if (service.Plugin is not ITranslatePlugin translate) return;
        if (subscribe) translate.TransResult.PropertyChanged += OnTranslationChanged;
        else translate.TransResult.PropertyChanged -= OnTranslationChanged;
    }

    private void OnServiceSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Service.IsEnabled) or nameof(Service.Options) or nameof(TranslationOptions.ExecMode))
        {
            if (sender is Service { Plugin: IDictionaryPlugin }) _dictionaryCache.Clear();
            Clear();
        }
    }

    private void OnTranslationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(TranslateResult.Text)) return;
        void ClearChangedSelection()
        {
            if (_selectionBox?.DataContext is Service { Plugin: ITranslatePlugin plugin } &&
                ReferenceEquals(sender, plugin.TransResult)) Clear();
        }
        if (_window.Dispatcher.CheckAccess()) ClearChangedSelection();
        else _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ClearChangedSelection));
    }

    private void OnKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.LeftShift or Key.RightShift or Key.A)
            QueueLookup(e.OriginalSource as DependencyObject);
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e) => QueueLookup(e.OriginalSource as DependencyObject);
    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject origin && _popup.Child.IsAncestorOf(origin)) return;
        var box = FindTextBox(e.OriginalSource as DependencyObject);
        if (box == null || (box != InputTextBox() && !IsReadingResultBox(box))) Clear();
    }

    private void QueueLookup(DependencyObject? origin)
    {
        if (!_settings.InlineDictionaryEnabled) return;
        var box = FindTextBox(origin);
        if (box == null || (box != InputTextBox() && !IsReadingResultBox(box))) return;
        if (box.SelectionLength == 0) { Clear(); return; }
        _debounce?.Cancel();
        var debounce = new CancellationTokenSource();
        _debounce = debounce;
        _ = LookupAfterRender(box, debounce);
    }

    private async Task LookupAfterRender(TextBox box, CancellationTokenSource debounce)
    {
        try
        {
            await Task.Delay(200, debounce.Token);
            await _window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background, debounce.Token);
            if (!ReferenceEquals(_debounce, debounce)) return;
            await Lookup(box);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_debounce, debounce)) _debounce = null;
            debounce.Dispose();
        }
    }

    private async Task Lookup(TextBox box)
    {
        var selected = box.SelectedText;
        if (string.IsNullOrWhiteSpace(selected)) { Clear(); return; }
        var lookupText = selected.Trim();
        var from = box.Text;
        var start = box.SelectionStart;
        if (start + selected.Length > from.Length || !from.AsSpan(start, selected.Length).SequenceEqual(selected)) return;
        if (box == _selectionBox && start == _selectionStart && selected.Length == _selectionLength &&
            lookupText == _lookupText && (_request != null || _displayedDictionary != null || _displayedTranslation)) return;
        Cancel();
        ResetContent(false);
        _selectionStart = start;
        _selectionLength = selected.Length;
        _selectionBox = box;
        _lookupText = lookupText;
        _word.Text = lookupText;
        _header.Visibility = InlineLookup.IsDictionaryCandidate(lookupText) ? Visibility.Visible : Visibility.Collapsed;
        SetStatus(Message("Inline_LookingUp"));
        ShowPopup(box, start, selected.Length);
        var origin = box == InputTextBox() ? null : box.DataContext as Service;
        var service = InlineLookup.SelectTranslator(_vm.TranslateService.Services, origin, _settings.InlineDictionaryTranslationServiceId);
        var backup = OfflineFallback.Find(_vm.TranslateService.Services);
        var disconnected = OfflineFallback.Disconnected(backup);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30)); _request = cts;
        try {
            var result = await InlineLookup.QueryAsync(lookupText,
                ct => QueryDictionary(lookupText, disconnected, ct),
                async ct => {
                    if (Current(cts))
                    {
                        _header.Visibility = Visibility.Collapsed;
                        SetStatus(Message("TranslatingText"));
                    }
                    return await QueryTranslation(lookupText, service, backup, disconnected,
                        box.Tag?.ToString() == "ReadingTranslation", ct, _settings.InlineDictionaryTranslationServiceId);
                }, cts.Token);
            if (!Current(cts)) return;
            if (result.Dictionary is { } dictionaryResult)
            {
                _displayedDictionary = dictionaryResult;
                _details.Text = FormatDictionary(dictionaryResult, _settings);
                ShowPronunciations(dictionaryResult, lookupText);
            }
            else
            {
                DisplayTranslation(result.Translation!);
            }
            SetStatus("");
        } catch (OperationCanceledException) {
            if (ReferenceEquals(_request, cts) && _settings.InlineDictionaryEnabled) {
                SetStatus("");
                _details.Text = Message("Inline_Timeout");
                _details.Visibility = Visibility.Visible;
            }
        } catch { if (Current(cts)) SetStatus(Message("TranslateFail")); }
        finally { if (_request == cts) _request = null; }
    }

    private bool Current(CancellationTokenSource request) => ReferenceEquals(_request, request) && !request.IsCancellationRequested && _settings.InlineDictionaryEnabled;

    private void ResetContent(bool compact)
    {
        CloseQuickFeedback();
        if (_compact)
        {
            CtrlSameCHelper.EscapePressed -= DismissCompact;
            _outsideClicks?.Dispose();
            _outsideClicks = null;
        }
        if (_compact != compact)
        {
            _compact = compact;
            ApplyFontSize();
        }
        _speechLanguage = _translationLanguage = LangEnum.Auto;
        _displayedDictionary = null;
        _displayedTranslation = false;
        _pronunciationButtons.Clear();
        _pronunciations.Children.Clear();
        _headerAudio.Children.Clear();
        _translationAudio.Children.Clear();
        _header.Visibility = _pronunciations.Visibility = _headerAudio.Visibility =
            _translationAudio.Visibility = _details.Visibility = Visibility.Collapsed;
        _details.Text = _word.Text = "";
        _scroll.ScrollToTop();
        SetResultLayout(compact);
    }

    private void SetResultLayout(bool translation)
    {
        var border = (Border)_popup.Child;
        border.UseLayoutRounding = translation;
        border.Padding = translation ? new Thickness(10, 5, 8, 5) : new Thickness(10);
        _scroll.VerticalAlignment = translation ? VerticalAlignment.Center : VerticalAlignment.Stretch;
    }

    private void OnHotkeyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(HotkeySettings.QuickTranslateEnabled) or nameof(HotkeySettings.CrosswordTranslateByCtrlSameC))
            DismissCompact();
    }

    internal void DismissCompact()
    {
        if (!_window.Dispatcher.CheckAccess())
        {
            _window.Dispatcher.BeginInvoke(DismissCompact);
            return;
        }
        if (_compact) Clear();
    }

    private void WatchOutsideClicks()
    {
        // 快捷窗不激活主窗口。只在显示时监听按下，保留外部应用收到的第一次点击。
        try
        {
            _outsideClicks = Hook.GlobalEvents();
            _outsideClicks.MouseDown += OnScreenMouseDown;
            _popup.StaysOpen = true;
        }
        catch (Win32Exception)
        {
            _outsideClicks?.Dispose();
            _outsideClicks = null;
            _popup.StaysOpen = false;
        }
    }

    private void OnScreenMouseDown(object? sender, System.Windows.Forms.MouseEventArgs e)
        => QueueOutsideClick(new Point(e.X, e.Y));

    internal void QueueOutsideClick(Point point)
    {
        var watcher = _outsideClicks;
        _window.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (watcher == null || watcher != _outsideClicks || !_popup.IsOpen) return;
            var panel = _popup.Child;
            if (PresentationSource.FromVisual(panel) == null ||
                !new Rect(panel.RenderSize).Contains(panel.PointFromScreen(point)))
                DismissCompact();
        }));
    }

    internal async Task ShowCompactAsync(string text)
    {
        Clear();
        ResetContent(true);
        _lookupText = text;
        ApplyAppearance();
        // 主窗口可能从未显示过，浮窗直接以鼠标为锚点，不依赖主窗口的坐标或焦点。
        _popup.PlacementTarget = null;
        _popup.PlacementRectangle = Rect.Empty;
        _popup.Placement = PlacementMode.Mouse;
        _popup.HorizontalOffset = 18;
        _popup.VerticalOffset = 18;
        var empty = string.IsNullOrWhiteSpace(text);
        SetStatus(Message(empty ? "NoTextRecognized" : "TranslatingText"));
        OpenCompactPopup();
        if (empty) return;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        _request = cts;
        try
        {
            var services = _vm.TranslateService.Services;
            var service = InlineLookup.SelectTranslator(services, null, _settings.QuickTranslationServiceId);
            var backup = OfflineFallback.Find(services);
            var disconnected = OfflineFallback.Disconnected(backup);
            if (!disconnected && service != null && _settings.QuickShowAudio) _vm.PrepareSpeechConnection();
            var result = await QueryTranslation(text, service, backup, disconnected,
                    false, cts.Token, _settings.QuickTranslationServiceId)
                .WaitAsync(cts.Token);
            if (_request != cts || !_popup.IsOpen) return;
            cts.Token.ThrowIfCancellationRequested();
            if (OfflineFallback.Usable(result))
            {
                SetStatus("");
                DisplayTranslation(result);
            }
            else SetStatus(string.IsNullOrWhiteSpace(result.Text) ? Message("TranslateFail") : result.Text);
        }
        catch (OperationCanceledException) { if (_request == cts) SetStatus(Message("Inline_Timeout")); }
        catch (Exception) { if (_request == cts) SetStatus(Message("TranslateFail")); }
        finally { if (_request == cts) _request = null; }
    }

    private void OpenCompactPopup()
    {
        CtrlSameCHelper.EscapePressed += DismissCompact;
        WatchOutsideClicks();
        try { _popup.IsOpen = true; }
        catch { Clear(); throw; }
    }

    private void DisplayTranslation(TranslateResult result)
    {
        SetResultLayout(true);
        _header.Visibility = Visibility.Collapsed;
        _details.Text = result.Text;
        _details.Visibility = Visibility.Visible;
        _displayedTranslation = result.IsSuccess;
        if (_displayedTranslation) ShowTranslationAudio();
    }

    private void ShowTranslationAudio()
    {
        CloseQuickFeedback();
        _pronunciationButtons.Clear();
        _translationAudio.Children.Clear();
        _translationAudio.Visibility = Visibility.Collapsed;
        if (_compact && !_settings.QuickShowAudio) return;
        if (!_compact && (!_settings.InlineDictionaryShowPronunciationButtons || _settings.InlineDictionaryAccent == InlineDictionaryAccentMode.None)) return;
        var text = _settings.QuickReadTarget == QuickSpeechTarget.Translation ? _details.Text : _lookupText;
        _translationAudio.Children.Add(_compact ? CreateQuickAudioButton(text) : CreatePronunciationButton("", text, ""));
        _translationAudio.Visibility = Visibility.Visible;
    }

    private string QuickTargetLabel => _settings.QuickReadTarget == QuickSpeechTarget.Translation
        ? Localized("QuickTranslate_SpeakTranslation", "Read translation")
        : Localized("QuickTranslate_SpeakSelection", "Read selected text");

    private static string QuickSwitchHint => Localized("QuickTranslate_SwitchSpeech", "Right-click to switch between original and translation");

    private void OnQuickAudioRightClick(object sender, MouseButtonEventArgs e)
    {
        if (!_displayedTranslation || !_translationAudio.IsVisible || !_popup.IsOpen) return;
        e.Handled = true;
        _settings.QuickReadTarget = _settings.QuickReadTarget == QuickSpeechTarget.Original
            ? QuickSpeechTarget.Translation : QuickSpeechTarget.Original;
        ShowQuickFeedback();
    }

    private void ShowQuickFeedback()
    {
        _quickFeedback = new ToolTip
        {
            PlacementTarget = _translationAudio, Placement = PlacementMode.Bottom,
            Content = QuickTargetLabel, IsHitTestVisible = false, StaysOpen = true
        };
        if (_feedbackTimer == null)
        {
            _feedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            _feedbackTimer.Tick += (_, _) => CloseQuickFeedback();
        }
        _quickFeedback.IsOpen = true;
        _feedbackTimer.Start();
    }

    private void CloseQuickFeedback()
    {
        if (_quickFeedback == null) return;
        _feedbackTimer?.Stop();
        _quickFeedback.IsOpen = false;
        _quickFeedback = null;
    }

    private LangEnum QuickLanguage => _settings.QuickReadTarget == QuickSpeechTarget.Translation
        ? _translationLanguage : _speechLanguage;

    private string? QuickLocale => QuickLanguage is LangEnum.English or LangEnum.Auto ? _settings.QuickAccent switch
    {
        QuickEnglishAccent.American => "en-US",
        QuickEnglishAccent.British => "en-GB",
        _ => null
    } : null;

    private IconButton CreateQuickAudioButton(string text)
    {
        var language = QuickLanguage;
        var button = new IconButton
        {
            MinWidth = 26, MinHeight = 22,
            Command = new RelayCommand(() => _vm.ToggleInlineTts(text, language, QuickLocale, _settings.QuickResumeBehavior))
        };
        if (_vm.TtsService.GetActiveSvc<ITtsPlugin>() is ISourceSpeech speech && !speech.SupportsSourceLanguage(language))
        {
            button.IsEnabled = false;
            button.ToolTip = QuickTargetLabel + "\n" + Localized("QuickTranslate_UnsupportedVoice", "No voice is configured for this language.") + "\n" + QuickSwitchHint;
            ToolTipService.SetShowOnDisabled(button, true);
            AutomationProperties.SetName(button, (string)button.ToolTip);
            button.Icon = iNKORE.UI.WPF.Modern.Common.IconKeys.FluentSystemIcons.Speaker2_24_Regular;
            return button;
        }
        _pronunciationButtons.Add((text, button, "", true));
        UpdatePronunciationButton(text, button, "", true);
        return button;
    }

    private static string Message(string key) => Ioc.Default.GetRequiredService<Internationalization>().GetTranslation(key);

    private void SetStatus(string text)
    {
        _status.Text = text;
        _status.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowPronunciations(DictionaryResult? result, string word)
    {
        _pronunciationButtons.Clear();
        _details.Visibility = string.IsNullOrWhiteSpace(_details.Text) ? Visibility.Collapsed : Visibility.Visible;
        _pronunciations.Margin = new Thickness(0, 0, 0, _details.Visibility == Visibility.Visible ? 4 : 0);
        RenderPronunciations(result, _settings, _pronunciations, _headerAudio,
            (url, label) => CreatePronunciationButton(url, word, label));
    }

    internal static void RenderPronunciations(DictionaryResult? result, Settings settings,
        StackPanel pronunciations, StackPanel headerAudio, Func<string, string, Button> createButton)
    {
        pronunciations.Children.Clear();
        pronunciations.Visibility = Visibility.Collapsed;
        headerAudio.Children.Clear();
        headerAudio.Visibility = Visibility.Collapsed;
        if (result?.ResultType != DictionaryResultType.Success) return;
        if (settings.InlineDictionaryAccent == InlineDictionaryAccentMode.None) return;
        var showPhonetics = !settings.InlineDictionaryCompactMode && settings.InlineDictionaryShowPhonetics;
        if (!showPhonetics && !settings.InlineDictionaryShowPronunciationButtons) return;
        var audioCount = 0;
        foreach (var symbol in result.Symbols)
        {
            var accent = symbol.Label.ToLowerInvariant();
            if ((accent == "uk" && settings.InlineDictionaryAccent == InlineDictionaryAccentMode.American) ||
                (accent == "us" && settings.InlineDictionaryAccent == InlineDictionaryAccentMode.British)) continue;
            var label = accent switch { "uk" => "英", "us" => "美", _ => symbol.Label };
            var hasAudio = settings.InlineDictionaryShowPronunciationButtons && !string.IsNullOrWhiteSpace(symbol.AudioUrl);
            var hasPhonetic = showPhonetics && !string.IsNullOrWhiteSpace(symbol.Phonetic);
            if (!hasPhonetic && !hasAudio) continue;
            var tag = new TextBlock { Text = label, FontSize = Math.Max(10, settings.InlineDictionaryFontSize - 1), VerticalAlignment = VerticalAlignment.Center };
            if (settings.InlineDictionaryUseThemeBackground)
                tag.SetResourceReference(TextBlock.ForegroundProperty, iNKORE.UI.WPF.Modern.ThemeKeys.AccentTextFillColorPrimaryBrushKey);
            if (hasPhonetic)
            {
                var row = new Grid { MinHeight = Math.Max(22, settings.InlineDictionaryFontSize + 8), HorizontalAlignment = HorizontalAlignment.Left };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(20, settings.InlineDictionaryFontSize * 1.5)) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var phonetic = new TextBlock {
                    Text = $"/{symbol.Phonetic.Trim('/')}/", FontSize = settings.InlineDictionaryFontSize,
                    TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(phonetic, 1);
                row.Children.Add(tag); row.Children.Add(phonetic);
                if (hasAudio)
                {
                    var button = createButton(symbol.AudioUrl, label);
                    Grid.SetColumn(button, 2);
                    row.Children.Add(button);
                    audioCount++;
                }
                pronunciations.Children.Add(row);
            }
            else if (hasAudio)
            {
                var audio = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 0, 0) };
                audio.Children.Add(tag);
                audio.Children.Add(createButton(symbol.AudioUrl, label));
                headerAudio.Children.Add(audio);
                audioCount++;
            }
        }
        if (audioCount == 0 && settings.InlineDictionaryShowPronunciationButtons && settings.InlineDictionaryAccent == InlineDictionaryAccentMode.Both)
            headerAudio.Children.Add(createButton("", ""));
        pronunciations.Visibility = pronunciations.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        headerAudio.Visibility = headerAudio.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string Localized(string key, string fallback) =>
        Application.Current?.TryFindResource(key) as string ?? fallback;

    private Button CreatePronunciationButton(string url, string word, string label)
    {
        var hasAudio = !string.IsNullOrWhiteSpace(url);
        var button = new Button {
            Width = 24, Height = 24, Padding = new Thickness(2), BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Content = new Modern.FontIcon { FontSize = Math.Min(18, _details.FontSize + 2), Icon = iNKORE.UI.WPF.Modern.Common.IconKeys.FluentSystemIcons.Speaker1_24_Regular }
        };
        if (hasAudio)
        {
            button.Click += (_, _) => _vm.ToggleInlinePronunciation(url);
            _pronunciationButtons.Add((url, button, label, false));
            UpdatePronunciationButton(url, button, label);
        }
        else
        {
            if (_displayedTranslation)
            {
                var language = QuickLanguage;
                button.Click += (_, _) => _vm.ToggleInlineTts(word, language, null, _settings.InlineDictionaryResumeBehavior);
            }
            else button.Click += (_, _) => _vm.ToggleInlineTts(word);
            _pronunciationButtons.Add((word, button, label, true));
            UpdatePronunciationButton(word, button, label, true);
        }
        var foreground = new Binding { Source = ((Border)_popup.Child).Child, Path = new PropertyPath(TextBlock.ForegroundProperty) };
        button.SetBinding(Control.ForegroundProperty, foreground);
        ((Modern.FontIcon)button.Content).SetBinding(Modern.IconElement.ForegroundProperty, foreground);
        return button;
    }

    private void OnAudioPlaybackStateChanged(object? sender, EventArgs e)
    {
        if (!_window.Dispatcher.CheckAccess())
        {
            _window.Dispatcher.BeginInvoke(new Action(UpdatePronunciationButtons));
            return;
        }
        UpdatePronunciationButtons();
    }

    private void UpdatePronunciationButtons()
    {
        foreach (var (key, button, label, isTts) in _pronunciationButtons)
            UpdatePronunciationButton(key, button, label, isTts);
    }

    private void UpdatePronunciationButton(string key, Control button, string label, bool isTts = false)
    {
        LangEnum? language = _displayedTranslation ? QuickLanguage : null;
        var locale = _compact ? QuickLocale : null;
        var playing = isTts ? _vm.IsInlineTtsPlaying(key, language, locale) : _vm.IsInlinePronunciationPlaying(key);
        var paused = isTts ? _vm.IsInlineTtsPaused(key, language, locale) : _vm.IsInlinePronunciationPaused(key);
        var resumeBehavior = _compact ? _settings.QuickResumeBehavior : _settings.InlineDictionaryResumeBehavior;
        var restart = paused && resumeBehavior == InlineDictionaryResumeMode.Restart;
        var tooltip = playing ? Localized("Inline_Pause", "Pause")
            : restart ? Localized("InlineDictionary_ResumeRestart", "Play from start")
            : paused ? Localized("InlineDictionary_ResumeContinue", "Resume")
            : _displayedTranslation ? QuickTargetLabel
            : isTts ? Localized("QuickTranslate_SpeakSelection", "Read selected text")
            : string.IsNullOrEmpty(label) ? Localized("PlayPronunciation", "Play pronunciation")
            : string.Format(Localized("Inline_PlayPronunciationAccent", "Play {0} pronunciation"), label);
        if (_displayedTranslation)
        {
            if (playing || paused) tooltip += " · " + QuickTargetLabel;
            tooltip += "\n" + QuickSwitchHint;
        }
        button.ToolTip = tooltip;
        AutomationProperties.SetName(button, tooltip);
        var icon = playing
            ? iNKORE.UI.WPF.Modern.Common.IconKeys.FluentSystemIcons.Pause_24_Regular
            : restart
                ? iNKORE.UI.WPF.Modern.Common.IconKeys.FluentSystemIcons.Replay_20_Regular
            : paused
                ? iNKORE.UI.WPF.Modern.Common.IconKeys.FluentSystemIcons.Play_24_Regular
                : _compact ? iNKORE.UI.WPF.Modern.Common.IconKeys.FluentSystemIcons.Speaker2_24_Regular
                : iNKORE.UI.WPF.Modern.Common.IconKeys.FluentSystemIcons.Speaker1_24_Regular;
        if (button is IconButton quick) quick.Icon = icon;
        else ((Modern.FontIcon)((Button)button).Content).Icon = icon;
    }

    private async Task<DictionaryResult?> QueryDictionary(string word, bool disconnected, CancellationToken ct)
    {
        var service = _vm.TranslateService.Services.FirstOrDefault(s =>
            s.IsEnabled &&
            s.MetaData.PluginID == "0f6892a390a543709926092aba510273" &&
            s.Plugin is IDictionaryPlugin);
        if (service == null) return null;
        if (_dictionaryCache.TryGetValue(word, out var cached)) return cached;
        if (disconnected) return null;
        var result = new DictionaryResult();
        try
        {
            using var plugin = service.MetaData.CreatePluginService();
            plugin.Init(new ReadingPluginContext(service));
            await ((IDictionaryPlugin)plugin).TranslateAsync(word, result, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
        ct.ThrowIfCancellationRequested();
        if (result.ResultType != DictionaryResultType.Success) return result;
        if (_dictionaryCache.Count >= 200) _dictionaryCache.Remove(_dictionaryCache.Keys.First());
        _dictionaryCache[word] = result;
        return result;
    }

    private async Task<TranslateResult> QueryTranslation(string text, Service? service, Service? backup,
        bool disconnected, bool fromTranslation, CancellationToken ct, string? requestedServiceId = null)
    {
        var result = new TranslateResult();
        if (service == null && backup == null)
        {
            result.Fail(Message(string.IsNullOrEmpty(requestedServiceId)
                ? "NoTranslateService" : "InlineDictionary_ServiceUnavailable"));
            return result;
        }
        var source = _settings.SourceLang;
        var target = _settings.TargetLang;
        if (fromTranslation)
        {
            var originalSource = source == LangEnum.Auto ? _vm.SelectedIdentifiedLanguage : source;
            (source, target) = (originalSource == LangEnum.Auto ? target : LanguageDetector.GetTargetLanguage(originalSource, target), originalSource);
        }
        var (_, detectedSource, detectedTarget) = await LanguageDetector.GetLanguageAsync(text, source, target, ct,
            preferLocal: disconnected, retryLocal: backup != null);
        ct.ThrowIfCancellationRequested();
        _translationLanguage = detectedTarget;
        _speechLanguage = source == LangEnum.Auto && (_settings.LanguageDetector == LanguageDetectorType.Local || disconnected)
            ? LangEnum.Auto : detectedSource;
        // 插件的生命周期属于在线任务，超时切换服务时不提前释放仍在退出的实例。
        async Task RunOnline(TranslateRequest request, TranslateResult output, CancellationToken token)
        {
            using var plugin = service!.MetaData.CreatePluginService();
            plugin.Init(new ReadingPluginContext(service));
            if (plugin is not ITranslatePlugin translator || translator.GetSourceLanguage(detectedSource) == null ||
                translator.GetTargetLanguage(detectedTarget) == null)
            {
                output.Fail(Message("Inline_UnsupportedLanguage"));
                return;
            }
            await translator.TranslateAsync(request, output, token);
        }
        result = await OfflineFallback.RouteAsync(service == null ? null : RunOnline, backup,
            new TranslateRequest(text, detectedSource, detectedTarget), disconnected, ct, TimeSpan.FromSeconds(10));
        if (string.IsNullOrWhiteSpace(result.Text)) result.Fail(Message("NoResultsFound"));
        return result;
    }

    internal static string FormatDictionary(DictionaryResult? result, Settings settings)
    {
        if (result == null) return "金山词霸暂时不可用。";
        if (result.ResultType != DictionaryResultType.Success) return "金山词霸未收录此词或短语。";
        var lines = new List<string>();
        if (settings.InlineDictionaryCompactMode || settings.InlineDictionaryShowDefinitions)
            lines.AddRange(result.DictMeans.Select(m =>
                ((settings.InlineDictionaryCompactMode || settings.InlineDictionaryShowPartOfSpeech) && !string.IsNullOrWhiteSpace(m.PartOfSpeech) ? m.PartOfSpeech + " " : "") +
                string.Join("；", m.Means)));
        if (settings.InlineDictionaryCompactMode) return string.Join("\n", lines);
        foreach (var (label, values, enabled) in new[] {
            (Localized("Plural", "复数"), result.Plurals, settings.InlineDictionaryShowOtherForms && settings.InlineDictionaryShowPlural),
            (Localized("PastTense", "过去式"), result.PastTense, settings.InlineDictionaryShowOtherForms && settings.InlineDictionaryShowPastTense),
            (Localized("PastParticiple", "过去分词"), result.PastParticiple, settings.InlineDictionaryShowOtherForms && settings.InlineDictionaryShowPastParticiple),
            (Localized("PresentParticiple", "现在分词"), result.PresentParticiple, settings.InlineDictionaryShowOtherForms && settings.InlineDictionaryShowPresentParticiple),
            (Localized("ThirdPersonSingular", "第三人称单数"), result.ThirdPersonSingular, settings.InlineDictionaryShowOtherForms && settings.InlineDictionaryShowThirdPersonSingular),
            (Localized("Comparative", "比较级"), result.Comparative, settings.InlineDictionaryShowComparative),
            (Localized("Superlative", "最高级"), result.Superlative, settings.InlineDictionaryShowSuperlative)
        }) if (enabled && values.Count > 0) lines.Add(label + "：" + string.Join("、", values));
        return string.Join("\n", lines);
    }

    private TextBox? InputTextBox() { _input.ApplyTemplate(); return _input.Template.FindName("PART_TextBox", _input) as TextBox; }
    private static bool IsReadingResultBox(TextBox box) => box.Tag?.ToString() is "ReadingTranslation" or "ReadingBackTranslation";
    private static TextBox? FindTextBox(DependencyObject? obj)
    {
        while (obj != null && obj is not TextBox)
            obj = obj is ContentElement content ? ContentOperations.GetParent(content) : VisualTreeHelper.GetParent(obj);
        return obj as TextBox;
    }

    private void ShowPopup(TextBox box, int start, int length)
    {
        _popup.StaysOpen = false;
        ApplyAppearance();
        _popup.PlacementTarget = box; _popup.Placement = PlacementMode.Bottom;
        var safeStart = Math.Clamp(start, 0, box.Text.Length);
        var safeEnd = safeStart + Math.Clamp(length, 0, box.Text.Length - safeStart);
        _popup.PlacementRectangle = GetSelectionBounds(box.GetRectFromCharacterIndex(safeStart), box.GetRectFromCharacterIndex(safeEnd));
        _popup.HorizontalOffset = 0; _popup.VerticalOffset = 8; _popup.IsOpen = true;
    }

    internal static Rect GetSelectionBounds(Rect start, Rect end) => Rect.Union(start, end);

    private void Cancel() { var cts = _request; _request = null; cts?.Cancel(); }
    private void OnPopupClosed(object? sender, EventArgs e)
    {
        if (!_popup.IsOpen) Clear();
    }

    private void Clear()
    {
        _debounce?.Cancel();
        Cancel();
        if (!_compact && _selectionBox == null && !_popup.IsOpen && !_displayedTranslation) return;
        _selectionBox = null;
        _lookupText = "";
        ResetContent(false);
        _popup.IsOpen = false;
        _popup.PlacementTarget = null;
    }

    public void Dispose()
    {
        Clear();
        ThemeManager.RemoveActualThemeChangedHandler(_window, OnThemeChanged);
        _window.RemoveHandler(UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnMouseUp));
        _window.RemoveHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnMouseDown));
        _window.RemoveHandler(UIElement.PreviewKeyUpEvent, new KeyEventHandler(OnKeyUp));
        _settings.PropertyChanged -= OnSettingsChanged;
        _vm.HotkeySettings.PropertyChanged -= OnHotkeyChanged;
        _vm.PropertyChanged -= OnViewModelChanged;
        _vm.AudioPlaybackStateChanged -= OnAudioPlaybackStateChanged;
        _vm.TranslateService.Services.CollectionChanged -= OnServicesChanged;
        foreach (var service in _vm.TranslateService.Services) Watch(service, false);
    }

}
