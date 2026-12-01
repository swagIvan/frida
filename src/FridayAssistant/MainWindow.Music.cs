using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace FridayAssistant;

public partial class MainWindow
{
    private MusicSettings _musicSettings = new();
    private CancellationTokenSource? _musicRequest;

    private void ReadMusicSettings(AppSettings settings)
    {
        if (settings.Music is { } saved && Enum.IsDefined(saved.Service) && Enum.IsDefined(saved.Version))
            _musicSettings = saved with { Launchers = saved.Launchers ?? new() };

        MusicSourceCombo.SelectedIndex = (int)_musicSettings.Service;
        MusicVersionCombo.SelectedIndex = (int)_musicSettings.Version;
        UpdateMusicForm();
    }

    private MusicService SelectedMusicService => (MusicService)Math.Clamp(MusicSourceCombo.SelectedIndex, 0, 4);

    private void MusicSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (MusicSourceCombo is null || MusicVersionCombo is null || MusicModeHint is null) return;
        if (ReferenceEquals(sender, MusicSourceCombo))
            MusicAppBox.Text = _musicSettings.Launchers.GetValueOrDefault(SelectedMusicService) ?? "";
        UpdateMusicForm(restorePath: false);
    }

    private void UpdateMusicForm(bool restorePath = true)
    {
        var service = SelectedMusicService;
        MusicLocalPanel.Visibility = service == MusicService.Local ? Visibility.Visible : Visibility.Collapsed;
        MusicVersionPanel.Visibility = service == MusicService.Local ? Visibility.Collapsed : Visibility.Visible;
        MusicAppPanel.Visibility = service != MusicService.Local && MusicVersionCombo.SelectedIndex == (int)MusicVersion.Desktop
            ? Visibility.Visible : Visibility.Collapsed;
        if (restorePath) MusicAppBox.Text = _musicSettings.Launchers.GetValueOrDefault(service) ?? "";
        MusicModeHint.Text = service == MusicService.Local
            ? "Укажи папку или используй стандартную папку «Музыка»."
            : MusicAppPanel.Visibility == Visibility.Visible
                ? "Выбери EXE или ярлык установленного проигрывателя. Пустое поле — поиск ярлыка в меню «Пуск»."
                : "Фрида открывает выбранный сервис и запускает песню, если проигрыватель даёт доступ к кнопке воспроизведения.";
    }

    private void ChooseMusicApp_Click(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Title = "Выбери приложение или его ярлык",
            Filter = "Приложения и ярлыки (*.exe;*.lnk)|*.exe;*.lnk",
            CheckFileExists = true,
            DereferenceLinks = false
        };
        if (picker.ShowDialog(this) == true) MusicAppBox.Text = picker.FileName;
    }

    private void SaveMusicSettings_Click(object sender, RoutedEventArgs e)
    {
        var service = SelectedMusicService;
        var version = MusicVersionCombo.SelectedIndex == (int)MusicVersion.Desktop ? MusicVersion.Desktop : MusicVersion.Web;
        string folder = MusicFolderBox.Text.Trim().Trim('"');
        string launcher = MusicAppBox.Text.Trim().Trim('"');
        if (service == MusicService.Local && folder.Length > 0 && !Directory.Exists(folder))
        {
            MusicSettingsFeedback.Text = "Папка с музыкой не найдена.";
            return;
        }
        if (service != MusicService.Local && version == MusicVersion.Desktop && launcher.Length > 0 &&
            MusicRouting.ResolveExecutable(launcher) is null)
        {
            MusicSettingsFeedback.Text = "Выбери EXE музыкального приложения или его ярлык.";
            return;
        }
        var previous = _musicSettings;
        string previousFolder = _musicFolder;
        var paths = new Dictionary<MusicService, string>(previous.Launchers);
        if (service != MusicService.Local && version == MusicVersion.Desktop)
        {
            if (launcher.Length == 0) paths.Remove(service); else paths[service] = launcher;
        }
        _musicSettings = new MusicSettings { Service = service, Version = version, Launchers = paths };
        if (service == MusicService.Local) _musicFolder = folder;
        if (SaveSettings()) { MusicSettingsFeedback.Text = "Настройки музыки сохранены."; return; }
        _musicSettings = previous;
        _musicFolder = previousFolder;
        MusicSettingsFeedback.Text = "Не удалось сохранить настройки музыки.";
    }

    private async Task<bool> HandleMusicAsync(string command)
    {
        if (!MusicRouting.TryGetTrack(command, out string title)) return false;
        _musicRequest?.Cancel();
        using var request = new CancellationTokenSource();
        _musicRequest = request;
        try
        {
            MusicSettings settings = _musicSettings;
            if (settings.Service == MusicService.Local)
            {
                string folder = _musicFolder.Length > 0 ? _musicFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
                string? track = await Task.Run(() => MusicRouting.FindLocalTrack(folder, title));
                if (_closing || request.IsCancellationRequested) return true;
                if (track is not null) LaunchTarget(track, $"Включаю {Path.GetFileNameWithoutExtension(track)}.");
                else Speak("Не нашла песню в выбранной папке с музыкой.");
                return true;
            }

            string selected = MusicRouting.Label(settings.Service);
            string? launcher = null;
            if (settings.Version == MusicVersion.Desktop)
            {
                launcher = settings.Launchers.GetValueOrDefault(settings.Service) ??
                    await Task.Run(() => MusicRouting.FindDesktopLauncher(settings.Service), request.Token);
                if (_closing || request.IsCancellationRequested) return true;
                if (launcher is null || MusicRouting.ResolveExecutable(launcher) is null)
                {
                    Speak($"Не нашла установленное приложение {selected}. Укажи его ярлык в настройках музыки.");
                    return true;
                }
            }
            ReplyText.Text = $"Ищу «{title}» в {selected}…";
            var result = await MusicPlayback.PlayAsync(settings, title, launcher, request.Token);
            if (_closing || request.IsCancellationRequested) return true;
            switch (result)
            {
                case MusicPlaybackResult.Activated:
                    Log($"Воспроизведение в {selected}: {title}");
                    ReplyText.Text = $"Воспроизведение в {selected}: {title}";
                    break;
                case MusicPlaybackResult.SearchShown:
                    Speak($"Поиск открыт в {selected}. Выбери песню, чтобы включить её.", brief: true);
                    break;
                default:
                    Speak($"Открыла {selected}. Поиск песни нужно запустить в приложении.", brief: true);
                    ReplyText.Text = $"{selected} открыт. Песня: «{title}».";
                    break;
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Log("Ошибка музыкального проигрывателя: " + ex.Message);
            if (!_closing && !request.IsCancellationRequested) Speak("Не удалось включить песню в выбранном проигрывателе.");
        }
        finally { if (ReferenceEquals(_musicRequest, request)) _musicRequest = null; }
        return true;
    }
}
