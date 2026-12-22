using iNKORE.UI.WPF.Modern;
using iNKORE.UI.WPF.Modern.Controls;
using iNKORE.UI.WPF.Modern.Controls.Helpers;
using iNKORE.UI.WPF.Modern.Controls.Primitives;
using STranslate.Helpers;
using STranslate.Core;
using System.IO.Pipes;
using System.Collections;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace STranslate.Tests;

[Collection("WPF theme resources")]
public class ModernWindowLifecycleTests
{
    [Fact]
    public async Task InstanceListenerHandlesRepeatedActivationAndCancelsWhileIdle()
    {
        var channel = $"STranslate-test-{Guid.NewGuid():N}";
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var dispatcher = Dispatcher.CurrentDispatcher;
        var count = 0;
        DispatcherFrame frame = new();
        var listener = SingleInstance<App>.ListenAsync(channel, dispatcher, () =>
        {
            count++;
            frame.Continue = false;
        }, stop.Token);
        for (var i = 1; i <= 2; i++)
        {
            frame = new DispatcherFrame();
            using var client = new NamedPipeClientStream(".", channel, PipeDirection.Out);
            client.Connect(1000);
            using var timeout = stop.Token.Register(() => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Assert.Equal(i, count);
        }
        stop.Cancel();
        try { await listener.WaitAsync(TimeSpan.FromSeconds(1)); }
        catch (OperationCanceledException) when (listener.IsCanceled) { }
    }

    [Fact]
    public void ReadingSkinsSwitchWithoutAccumulatingLayersOrOverwritingTheOriginalBrush()
    {
        RunOnStaThread(() =>
        {
            var window = new Window();
            try
            {
                var original = new ResourceDictionary { ["ReadingSurface"] = Brushes.Transparent };
                window.Resources.MergedDictionaries.Add(original);
                foreach (var style in Enum.GetValues<Core.SurfaceStyle>().Where(s => s != Core.SurfaceStyle.Classic))
                {
                    Core.SurfacePalette.Apply(window, style);
                    if (SystemParameters.HighContrast) continue;
                    Assert.Equal(2, window.Resources.MergedDictionaries.Count);
                    var surface = Assert.IsAssignableFrom<Brush>(window.FindResource("ReadingSurface"));
                    Assert.True(surface.IsFrozen);
                    Assert.Equal(style == Core.SurfaceStyle.Paper, surface is ImageBrush);
                    var dark = style is Core.SurfaceStyle.Midnight or Core.SurfaceStyle.Charcoal;
                    Assert.Equal(dark ? ElementTheme.Dark : ElementTheme.Light, Core.SurfacePalette.ThemeFor(style));
                    CheckContrast(ThemeKeys.TextFillColorPrimaryBrushKey, ThemeKeys.SolidBackgroundFillColorBaseBrushKey);
                    CheckContrast(ThemeKeys.ToggleButtonForegroundCheckedKey, ThemeKeys.ToggleButtonBackgroundCheckedKey);
                    CheckContrast("ButtonForegroundPointerOver", "ButtonBackgroundPointerOver");
                    CheckContrast(ThemeKeys.ToolTipForegroundBrushKey, ThemeKeys.ToolTipBackgroundBrushKey);
                    CheckContrast(ThemeKeys.ContentDialogForegroundKey, ThemeKeys.ContentDialogBackgroundKey);
                    CheckContrast(ThemeKeys.MenuFlyoutItemForegroundKey, ThemeKeys.MenuFlyoutPresenterBackgroundKey);
                    CheckContrast(ThemeKeys.ComboBoxDropDownForegroundKey, ThemeKeys.ComboBoxDropDownBackgroundKey);
                    CheckContrast(ThemeKeys.TextControlForegroundKey, ThemeKeys.TextControlBackgroundKey);
                    CheckContrast("SettingsCardForeground", "SettingsCardBackground");
                    CheckContrast(ThemeKeys.TextFillColorSecondaryBrushKey, ThemeKeys.SolidBackgroundFillColorTertiaryBrushKey);
                    CheckContrast(ThemeKeys.TextFillColorPrimaryBrushKey, ThemeKeys.SolidBackgroundFillColorQuarternaryBrushKey);
                    CheckContrast(ThemeKeys.TextOnAccentFillColorPrimaryBrushKey, ThemeKeys.AccentFillColorDefaultBrushKey);
                    CheckContrast(ThemeKeys.TextOnAccentFillColorPrimaryBrushKey, ThemeKeys.AccentFillColorSecondaryBrushKey);
                    CheckContrast(ThemeKeys.TextOnAccentFillColorPrimaryBrushKey, ThemeKeys.AccentFillColorTertiaryBrushKey);
                    foreach (var control in new[] { "NavigationViewItem", "ComboBoxItem", "ListBoxItem", "ListViewItem" })
                    {
                        CheckContrast(control + "ForegroundSelected", control + "BackgroundSelected");
                        CheckContrast(control + "ForegroundSelectedPointerOver", control + "BackgroundSelectedPointerOver");
                        CheckContrast(control + "ForegroundSelectedPressed", control + "BackgroundSelectedPressed");
                    }

                    void CheckContrast(object foreground, object background)
                    {
                        double Luminance(object key)
                        {
                            var color = Assert.IsType<SolidColorBrush>(window.FindResource(key)).Color;
                            return .2126 * color.ScR + .7152 * color.ScG + .0722 * color.ScB;
                        }
                        var a = Luminance(foreground);
                        var b = Luminance(background);
                        Assert.True((Math.Max(a, b) + .05) / (Math.Min(a, b) + .05) >= 4.5, $"{style}: {foreground} / {background}");
                    }
                }
                Core.SurfacePalette.Apply(window, Core.SurfaceStyle.Classic);
                Assert.Same(original, Assert.Single(window.Resources.MergedDictionaries));
                Assert.Same(Brushes.Transparent, window.FindResource("ReadingSurface"));
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void ImmediateReopenDoesNotLeaveTheNativeWindowHidden()
    {
        RunOnStaThread(() =>
        {
            var window = new Window { ShowActivated = false, ShowInTaskbar = false, Left = -8000, Top = -8000, Width = 80, Height = 60 };
            try
            {
                var handle = new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
                Win32Helper.HideFromAltTab(window);
                Win32Helper.ShowMainWindow(window);
                Assert.True(Win32Helper.IsWindowShown(window));
                window.Hide();
                Win32Helper.ShowMainWindow(window);
                window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
                Assert.True(window.IsVisible);
                Assert.True(Win32Helper.IsWindowShown(window));
                ShowWindow(handle, 0);
                Assert.False(Win32Helper.IsWindowShown(window));
                Win32Helper.ShowMainWindow(window);
                Assert.True(Win32Helper.IsWindowShown(window));
            }
            finally { window.Close(); }
        });
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(nint handle, int command);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MainWindowHidesOnlyIfFocusRemainsLost(bool reactivated)
    {
        RunOnStaThread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            var active = false;
            var visible = true;
            Views.MainWindow.HandleDeactivation(dispatcher, () => visible && !active, () => visible = false);
            dispatcher.BeginInvoke(DispatcherPriority.Input, () => active = reactivated);
            dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
            Assert.Equal(reactivated, visible);
        });
    }

    [Fact]
    public void DetachVisualTreeClearsWindowOwnedReferences()
    {
        RunOnStaThread(() =>
        {
            var dataContext = new object();
            var child = new Border { DataContext = dataContext };
            var panel = new Grid();
            panel.Children.Add(child);
            var window = new Window
            {
                Content = panel,
                DataContext = dataContext
            };

            ModernWindowLifecycle.DetachVisualTree(window);

            Assert.Null(window.Content);
            Assert.Null(window.DataContext);
            Assert.Null(child.DataContext);
            Assert.Empty(panel.Children);
        });
    }

    [Fact]
    public void ClosingModernWindowRemovesPropertyDescriptorTrackers()
    {
        RunOnStaThread(() =>
        {
            var window = CreateModernWindow();
            Assert.True(IsTrackedByDescriptor(window, Window.WindowStyleProperty));
            Assert.True(IsTrackedByDescriptor(window, Window.ResizeModeProperty));

            window.Close();

            Assert.False(IsTrackedByDescriptor(window, Window.WindowStyleProperty));
            Assert.False(IsTrackedByDescriptor(window, Window.ResizeModeProperty));
        });
    }

    private static LifecycleTestWindow CreateModernWindow()
    {
        var window = new LifecycleTestWindow
        {
            Width = 1,
            Height = 1,
            Opacity = 0,
            ShowInTaskbar = false,
            Content = new Grid()
        };
        window.Resources.MergedDictionaries.Add(new ThemeResources());
        window.Resources.MergedDictionaries.Add(new XamlControlsResources());
        WindowHelper.SetUseModernWindowStyle(window, true);

        window.Show();
        window.ApplyTemplate();
        window.UpdateLayout();

        Assert.NotNull(FindVisualChild<TitleBarControl>(window));
        return window;
    }

    private static bool IsTrackedByDescriptor(Window window, DependencyProperty property)
    {
        var descriptor = DependencyPropertyDescriptor.FromProperty(property, typeof(Window));
        var propertyField = typeof(DependencyPropertyDescriptor)
            .GetField("_property", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var innerDescriptor = propertyField.GetValue(descriptor)!;
        var trackersField = innerDescriptor.GetType()
            .GetField("_trackers", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var trackers = (IDictionary)trackersField.GetValue(innerDescriptor)!;
        return trackers.Contains(window);
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
                return match;

            var descendant = FindVisualChild<T>(child);
            if (descendant != null)
                return descendant;
        }

        return null;
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                exception = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (exception != null)
            ExceptionDispatchInfo.Capture(exception).Throw();
    }

    private sealed class LifecycleTestWindow : Window
    {
        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            base.OnClosing(e);
            if (!e.Cancel)
                ModernWindowLifecycle.DetachModernWindowStyle(this);
        }

        protected override void OnClosed(EventArgs e)
        {
            ModernWindowLifecycle.DetachVisualTree(this);
            base.OnClosed(e);
        }
    }
}
