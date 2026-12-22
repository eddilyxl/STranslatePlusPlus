using CommunityToolkit.Mvvm.ComponentModel;
using STranslate.Core;
using STranslate.Plugin;
using STranslate.Services;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;
using System.Windows.Media;

namespace STranslate.ViewModels.Pages;

public sealed partial class InlineDictionaryViewModel : ObservableObject, IDisposable
{
    private readonly TranslateService _translateService;
    private readonly Internationalization _i18n;
    public Settings Settings { get; }
    public HotkeySettings HotkeySettings { get; }
    public ObservableCollection<TranslationChoice> TranslationServices { get; } = [];
    public string[] BackgroundColors { get; } = ["#202020", "#303030", "#FFFFFF", "#E8F3EC", "#EFF2F8", "#FCECF0"];
    public Brush BackgroundBrush => new SolidColorBrush((Color)ColorConverter.ConvertFromString(Settings.InlineDictionaryBackgroundColor));
    public string SelectedTranslationService
    {
        get => Settings.InlineDictionaryTranslationServiceId;
        set
        {
            // 刷新下拉列表期间的空选项不覆盖用户保存的服务。
            if (value == null) return;
            Settings.InlineDictionaryTranslationServiceId = value;
            OnPropertyChanged();
        }
    }

    public string SelectedQuickService
    {
        get => Settings.QuickTranslationServiceId;
        set
        {
            if (value == null) return;
            Settings.QuickTranslationServiceId = value;
            OnPropertyChanged();
        }
    }

    public InlineDictionaryViewModel(Settings settings, TranslateService translateService, Internationalization i18n, HotkeySettings hotkeySettings)
    {
        Settings = settings;
        HotkeySettings = hotkeySettings;
        _translateService = translateService;
        _i18n = i18n;
        settings.PropertyChanged += OnSettingsChanged;
    }

    private void OnSettingsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Settings.InlineDictionaryBackgroundColor)) OnPropertyChanged(nameof(BackgroundBrush));
    }

    public void Dispose() => Settings.PropertyChanged -= OnSettingsChanged;

    public void RefreshTranslationServices()
    {
        var current = InlineLookup.SelectTranslator(_translateService.Services, null);
        var followCurrent = _i18n.GetTranslation("InlineDictionary_FollowCurrent");
        var choices = new List<TranslationChoice> { new("", current == null ? followCurrent : $"{followCurrent} · {current.DisplayName}") };
        foreach (var service in _translateService.Services.Where(s => s.IsEnabled && s.Plugin is ITranslatePlugin && !OfflineFallback.IsOffline(s)))
            choices.Add(new(service.ServiceID, service.DisplayName));
        foreach (var selected in new[] { Settings.InlineDictionaryTranslationServiceId, Settings.QuickTranslationServiceId })
            if (selected.Length > 0 && !choices.Any(s => s.Id == selected))
                choices.Add(new(selected, _i18n.GetTranslation("InlineDictionary_ServiceUnavailable")));
        if (TranslationServices.SequenceEqual(choices)) return;
        TranslationServices.Clear();
        foreach (var choice in choices) TranslationServices.Add(choice);
        OnPropertyChanged(nameof(SelectedTranslationService));
        OnPropertyChanged(nameof(SelectedQuickService));
    }

    [RelayCommand]
    private void SelectBackgroundColor(string color) => Settings.InlineDictionaryBackgroundColor = color;

    public sealed record TranslationChoice(string Id, string Name);
}
