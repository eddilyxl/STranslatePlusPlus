using iNKORE.UI.WPF.Modern;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace STranslate.Core;

public enum SurfaceStyle { Classic, Paper, Snow, Sage, Midnight, Charcoal }

internal sealed class SurfacePalette : ResourceDictionary
{
    private static readonly Lazy<ImageBrush> Paper = new(CreatePaper);

    private sealed record Colors(string Canvas, string Panel, string Text, string Secondary, string Accent, string OnAccent);
    private static readonly Dictionary<SurfaceStyle, Colors> Palettes = new()
    {
        [SurfaceStyle.Paper] = new("#F2EAD7", "#FFFBF0", "#382E23", "#655846", "#864316", "#FFFFFF"),
        [SurfaceStyle.Snow] = new("#F4F6F9", "#FFFFFF", "#1C2634", "#475569", "#115492", "#FFFFFF"),
        [SurfaceStyle.Sage] = new("#DDECE3", "#F4FBF6", "#17372F", "#3A5C50", "#105741", "#FFFFFF"),
        [SurfaceStyle.Midnight] = new("#141D30", "#222E45", "#EDF4FF", "#B3C5DD", "#9DE2F2", "#102339"),
        [SurfaceStyle.Charcoal] = new("#181A1B", "#25282A", "#F4F4F5", "#C3C4C7", "#ED9ADF", "#271528")
    };
    private readonly SurfaceStyle _style;
    internal static string Swatch(SurfaceStyle style) => Palettes.GetValueOrDefault(style)?.Canvas ?? "#808080";
    internal static ElementTheme? ThemeFor(SurfaceStyle style) => style switch
    {
        SurfaceStyle.Paper or SurfaceStyle.Snow or SurfaceStyle.Sage => ElementTheme.Light,
        SurfaceStyle.Midnight or SurfaceStyle.Charcoal => ElementTheme.Dark,
        _ => null
    };

    internal static void Apply(FrameworkElement element, SurfaceStyle style) => Apply(element.Resources, style);

    internal static void Apply(ResourceDictionary resources, SurfaceStyle style)
    {
        var layers = resources.MergedDictionaries;
        if (SystemParameters.HighContrast) style = SurfaceStyle.Classic;
        var old = layers.OfType<SurfacePalette>().FirstOrDefault();
        if (old?._style == style) return;
        if (old != null) layers.Remove(old);
        if (ThemeFor(style) != null) layers.Add(new SurfacePalette(style));
    }

    internal SurfacePalette(SurfaceStyle style)
    {
        _style = style;
        var palette = Palettes[style];
        var background = Solid(palette.Canvas);
        var panel = Solid(palette.Panel);
        var text = Solid(palette.Text);
        var secondary = Solid(palette.Secondary);
        var accent = Solid(palette.Accent);
        var onAccent = Solid(palette.OnAccent);
        var hover = Blend(panel, accent, .11);
        var pressed = Blend(panel, accent, .18);
        var control = Blend(panel, text, .04);
        var border = Blend(panel, text, .18);
        var disabled = Blend(panel, text, .45);
        var accentHover = Blend(accent, text, .18);
        var accentPressed = Blend(accent, text, .32);
        this["ReadingSurface"] = style == SurfaceStyle.Paper ? Paper.Value : background;
        Set(background, ThemeKeys.SolidBackgroundFillColorBaseBrushKey, ThemeKeys.LayerFillColorAltBrushKey,
            ThemeKeys.SystemFillColorNeutralBackgroundBrushKey);
        Set(panel, "SettingsCardBackground", ThemeKeys.CardBackgroundFillColorDefaultBrushKey,
            ThemeKeys.CardBackgroundFillColorSecondaryBrushKey, ThemeKeys.SolidBackgroundFillColorSecondaryBrushKey,
            ThemeKeys.LayerFillColorDefaultBrushKey, ThemeKeys.ExpanderHeaderBackgroundKey,
            ThemeKeys.ExpanderContentBackgroundKey, ThemeKeys.ControlFillColorInputActiveBrushKey,
            ThemeKeys.FlyoutPresenterBackgroundKey, ThemeKeys.MenuFlyoutPresenterBackgroundKey,
            ThemeKeys.ToolTipBackgroundBrushKey, ThemeKeys.ComboBoxDropDownBackgroundKey,
            ThemeKeys.ContentDialogBackgroundKey, ThemeKeys.ControlSolidFillColorDefaultBrushKey,
            ThemeKeys.TextControlBackgroundFocusedKey);
        if (style == SurfaceStyle.Paper)
            this["SettingsCardBackground"] = this[ThemeKeys.CardBackgroundFillColorDefaultBrushKey] = Solid("#BCFFFCF2");
        Set(text, ThemeKeys.TextFillColorPrimaryBrushKey, ThemeKeys.TextControlForegroundKey,
            ThemeKeys.TextControlForegroundFocusedKey, ThemeKeys.TextControlForegroundPointerOverKey,
            ThemeKeys.ExpanderHeaderForegroundKey, ThemeKeys.MenuFlyoutItemForegroundKey,
            ThemeKeys.ToolTipForegroundBrushKey, ThemeKeys.ContentDialogForegroundKey, ThemeKeys.ComboBoxDropDownForegroundKey,
            ThemeKeys.MenuFlyoutItemForegroundPointerOverKey, ThemeKeys.MenuFlyoutItemForegroundPressedKey,
            ThemeKeys.MenuFlyoutSubItemForegroundKey, "SettingsCardForeground", "SettingsExpanderForeground");
        Set(secondary, ThemeKeys.TextFillColorSecondaryBrushKey, ThemeKeys.TextFillColorTertiaryBrushKey,
            ThemeKeys.SystemControlForegroundBaseMediumBrushKey, ThemeKeys.TextControlPlaceholderForegroundKey,
            ThemeKeys.ExpanderChevronForegroundKey, "SettingsCardDescriptionForeground", "SettingsExpanderDescriptionForeground");
        Set(border, "SettingsCardBorderBrush", ThemeKeys.CardStrokeColorDefaultBrushKey,
            ThemeKeys.ControlElevationBorderBrushKey, ThemeKeys.ControlStrokeColorDefaultBrushKey,
            ThemeKeys.ExpanderHeaderBorderBrushKey, ThemeKeys.ExpanderContentBorderBrushKey,
            ThemeKeys.ToolTipBorderBrushKey, ThemeKeys.MenuFlyoutPresenterBorderBrushKey,
            ThemeKeys.MenuFlyoutSeparatorBackgroundKey, ThemeKeys.ContentDialogBorderBrushKey,
            ThemeKeys.ContentDialogSeparatorBorderBrushKey, ThemeKeys.ComboBoxDropDownBorderBrushKey);
        Set(control, ThemeKeys.ControlFillColorDefaultBrushKey, ThemeKeys.ButtonBackgroundKey, ThemeKeys.TextControlBackgroundKey,
            ThemeKeys.ToggleButtonBackgroundKey, ThemeKeys.ComboBoxBackgroundKey, ThemeKeys.SolidBackgroundFillColorQuarternaryBrushKey);
        Set(hover, ThemeKeys.SolidBackgroundFillColorTertiaryBrushKey, ThemeKeys.SystemFillColorAttentionBackgroundBrushKey,
            ThemeKeys.SubtleFillColorSecondaryBrushKey, ThemeKeys.ControlFillColorSecondaryBrushKey,
            ThemeKeys.MenuFlyoutItemBackgroundPointerOverKey, ThemeKeys.ExpanderChevronPointerOverBackgroundKey,
            ThemeKeys.TextControlBackgroundPointerOverKey, "SettingsCardBackgroundPointerOver");
        Set(pressed, ThemeKeys.SubtleFillColorTertiaryBrushKey, ThemeKeys.ControlFillColorTertiaryBrushKey,
            ThemeKeys.MenuFlyoutItemBackgroundPressedKey, ThemeKeys.ExpanderChevronPressedBackgroundKey, "SettingsCardBackgroundPressed");
        Set(accent, "AccentBrush", ThemeKeys.SystemControlBackgroundAccentBrushKey, ThemeKeys.SystemControlForegroundAccentBrushKey,
            ThemeKeys.AccentFillColorDefaultBrushKey, ThemeKeys.AccentAAFillColorDefaultBrushKey,
            ThemeKeys.AccentTextFillColorPrimaryBrushKey, ThemeKeys.AccentTextFillColorSecondaryBrushKey,
            ThemeKeys.AccentTextFillColorTertiaryBrushKey, ThemeKeys.FocusStrokeColorOuterBrushKey,
            ThemeKeys.NavigationViewSelectionIndicatorForegroundKey, ThemeKeys.TextControlBorderBrushFocusedKey,
            ThemeKeys.NavigationViewItemForegroundCheckedKey, ThemeKeys.ExpanderChevronPointerOverForegroundKey);
        Set(onAccent, ThemeKeys.TextOnAccentFillColorPrimaryBrushKey, ThemeKeys.TextOnAccentFillColorSelectedTextBrushKey);
        Set(disabled, ThemeKeys.TextFillColorDisabledBrushKey, ThemeKeys.TextControlForegroundDisabledKey);
        this[ThemeKeys.FocusStrokeColorInnerBrushKey] = panel;
        this[ThemeKeys.AccentFillColorSelectedTextBackgroundBrushKey] = accent;
        this[ThemeKeys.NavigationViewItemBackgroundCheckedKey] = pressed;
        foreach (var key in new[] { "Button", "ToggleButton", "ComboBox", "NavigationViewItem", "ComboBoxItem", "ListBoxItem", "ListViewItem" })
        {
            this[key + "Foreground"] = text;
            this[key + "ForegroundDisabled"] = disabled;
            this[key + "ForegroundPointerOver"] = accent;
            this[key + "ForegroundPressed"] = text;
            this[key + "BackgroundPointerOver"] = hover;
            this[key + "BackgroundPressed"] = pressed;
        }
        foreach (var key in new[] { "NavigationViewItem", "ComboBoxItem", "ListBoxItem", "ListViewItem" })
        {
            this[key + "BackgroundSelected"] = pressed;
            this[key + "ForegroundSelected"] = text;
            this[key + "BackgroundSelectedPointerOver"] = hover;
            this[key + "ForegroundSelectedPointerOver"] = accent;
            this[key + "BackgroundSelectedPressed"] = pressed;
            this[key + "ForegroundSelectedPressed"] = text;
        }
        Set(accent, ThemeKeys.ToggleButtonBackgroundCheckedKey, ThemeKeys.AccentButtonBackgroundKey, "ToggleSwitchFillOn");
        Set(accentHover, ThemeKeys.AccentFillColorSecondaryBrushKey, ThemeKeys.ToggleButtonBackgroundCheckedPointerOverKey,
            ThemeKeys.AccentButtonBackgroundPointerOverKey, "ToggleSwitchFillOnPointerOver");
        Set(accentPressed, ThemeKeys.AccentFillColorTertiaryBrushKey, ThemeKeys.ToggleButtonBackgroundCheckedPressedKey,
            ThemeKeys.AccentButtonBackgroundPressedKey, "ToggleSwitchFillOnPressed");
        Set(onAccent, ThemeKeys.ToggleButtonForegroundCheckedKey, ThemeKeys.ToggleButtonForegroundCheckedPointerOverKey,
            ThemeKeys.ToggleButtonForegroundCheckedPressedKey, ThemeKeys.AccentButtonForegroundKey,
            ThemeKeys.AccentButtonForegroundPointerOverKey, ThemeKeys.AccentButtonForegroundPressedKey);
    }

    private void Set(Brush brush, params object[] keys)
    {
        foreach (var key in keys) this[key] = brush;
    }

    private static SolidColorBrush Blend(SolidColorBrush from, SolidColorBrush to, double ratio)
    {
        byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * ratio);
        var (a, b) = (from.Color, to.Color);
        return Solid(Color.FromRgb(Mix(a.R,b.R), Mix(a.G,b.G), Mix(a.B,b.B)));
    }

    private static SolidColorBrush Solid(string hex) => Solid((Color)ColorConverter.ConvertFromString(hex));

    private static SolidColorBrush Solid(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static ImageBrush CreatePaper()
    {
        const int side = 144;
        var pixels = new byte[side * side * 3];
        var random = new Random(37);
        for (var i = 0; i < pixels.Length; i += 3)
        {
            int offset = random.Next(-7, 7);
            pixels[i] = (byte)(242 + offset);
            pixels[i + 1] = (byte)(234 + offset);
            pixels[i + 2] = (byte)(215 + offset);
        }
        var tile = BitmapSource.Create(side, side, 96, 96, PixelFormats.Rgb24, null, pixels, side * 3);
        var brush = new ImageBrush(tile)
        {
            TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, side, side)
        };
        brush.Freeze();
        return brush;
    }
}
