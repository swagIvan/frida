using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace FridayAssistant;

public partial class MainWindow
{
    private enum ThemeMode { Light, Dark, System }
    private ThemeMode _themeMode = ThemeMode.Dark;
    private bool _compactHome;

    private static readonly (string Key, string Dark, string Light)[] Palette =
    [
        ("ThemeWindow", "#101B2D", "#F3F8FE"),
        ("ThemeCard", "#16243B", "#FFFFFF"),
        ("ThemePanel", "#172840", "#FFFFFF"),
        ("ThemeInput", "#1B2D47", "#EAF2FD"),
        ("ThemeButton", "#223955", "#E5EFFC"),
        ("ThemeBorder", "#2E4668", "#C9DAEF"),
        ("ThemeText", "#ECF5FF", "#142C49"),
        ("ThemeTextSoft", "#C5D6EC", "#304F71"),
        ("Muted", "#AFC2DE", "#496687"),
        ("Accent", "#28569A", "#1C62BC"),
        ("ThemeFocus", "#9AC7FF", "#0A61BC"),
        ("ThemeActiveText", "#CAE3FF", "#124B8C"),
        ("ThemeSelected", "#254A77", "#D9E9FD"),
        ("ThemeHover", "#274365", "#DCEBFC"),
        ("ThemeMeter", "#8DBDFA", "#2367BC"),
        ("ThemeScroll", "#506C93", "#8EACD0"),
        ("ThemeSuccess", "#82DCB5", "#166944")
    ];

    private void ThemeMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string value } && int.TryParse(value, out int number))
        {
            _themeMode = (ThemeMode)number;
            ApplyAppearance();
            SettingsFeedback.Text = SaveSettings() ? "Тема сохранена" : "Не удалось сохранить тему";
        }
    }

    private void HomeMode_Click(object sender, RoutedEventArgs e)
    {
        _compactHome = sender is RadioButton { Tag: "1" };
        ApplyHomeMode();
        SettingsFeedback.Text = SaveSettings() ? "Вид главного экрана сохранён" : "Не удалось сохранить вид";
    }

    private void WindowsPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (!_closing && _themeMode == ThemeMode.System) ApplyAppearance();
        });
    }

    private static bool WindowsUsesLightTheme()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is int value && value != 0;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException) { return false; }
    }

    private void ApplyAppearance()
    {
        bool light = _themeMode == ThemeMode.Light || _themeMode == ThemeMode.System && WindowsUsesLightTheme();
        foreach (var entry in Palette)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? entry.Light : entry.Dark));
            brush.Freeze();
            Resources[entry.Key] = brush;
        }
        Resources[SystemColors.WindowBrushKey] = Resources["ThemeInput"];
        Resources[SystemColors.WindowTextBrushKey] = Resources["ThemeText"];
        Resources[SystemColors.ControlBrushKey] = Resources["ThemeButton"];
        Resources[SystemColors.ControlTextBrushKey] = Resources["ThemeText"];
        Resources[SystemColors.HighlightBrushKey] = Resources["ThemeSelected"];
        Resources[SystemColors.HighlightTextBrushKey] = Resources["ThemeText"];
        LightThemeButton.IsChecked = _themeMode == ThemeMode.Light;
        DarkThemeButton.IsChecked = _themeMode == ThemeMode.Dark;
        SystemThemeButton.IsChecked = _themeMode == ThemeMode.System;
        int enabled = light ? 0 : 1;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero) DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int));
        ApplyHomeMode();
    }

    private void ApplyHomeMode()
    {
        ReadoutHeader.Visibility = TranscriptText.Visibility = _compactHome ? Visibility.Collapsed : Visibility.Visible;
        HomeReadout.MinHeight = _compactHome ? 0 : 106;
        CompactHomeButton.IsChecked = _compactHome;
        DetailedHomeButton.IsChecked = !_compactHome;
    }
}
