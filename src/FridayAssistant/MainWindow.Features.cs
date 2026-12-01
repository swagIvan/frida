using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Threading;

namespace FridayAssistant;

public partial class MainWindow
{
    private string _recipeText = "";
    private string _correctionText = "";
    private string _musicFolder = "";
    private Dictionary<string, RecipeAction[]> _recipes = new();
    private Dictionary<string, string> _corrections = new();
    private readonly List<Reminder> _reminders = new();
    private readonly List<string> _reminderSpeech = new();
    private DispatcherTimer? _reminderTimer;
    private string ReminderFile => Path.Combine(SettingsDirectory, "reminders.json");
    private (string Action, DateTimeOffset Until)? _pendingPower;
    private DateTimeOffset _weatherUntil;
    private (string Question, string Answer, DateTimeOffset Until)? _previousAi;

    private void ReadFeatureSettings(AppSettings settings)
    {
        _requestedHotkey = settings.Hotkey is { IsSupported: true } chord ? chord : HotkeyChord.Default;
        _requestedDictationHotkey = settings.DictationHotkey is { IsSupported: true } dictation ? dictation : HotkeyChord.DefaultDictation;
        _themeMode = Enum.IsDefined(typeof(ThemeMode), settings.ThemeMode) ? (ThemeMode)settings.ThemeMode : ThemeMode.Dark;
        _compactHome = settings.CompactHome;
        CorrectionBox.Text = _correctionText = settings.Corrections ?? "";
        MusicFolderBox.Text = _musicFolder = settings.MusicFolder ?? "";
        ReadMusicSettings(settings);
        FeedbackCombo.SelectedIndex = Math.Clamp(settings.FeedbackMode, 0, 2);
        int warmTime = settings.SettingsFormat < 2 && settings.VoiceIdleSeconds == 45 ? 120 : settings.VoiceIdleSeconds;
        WarmVoiceCombo.SelectedIndex = warmTime switch { 5 => 0, 120 => 2, 600 => 3, _ => 1 };
        LoadListeningMode(settings.ListeningMode);
        ReadRecipeSettings(settings);
        _corrections = AssistantFeatures.ReadCorrections(_correctionText);
    }

    private int SelectedVoiceIdleTime() => WarmVoiceCombo.SelectedIndex switch { 0 => 5, 2 => 120, 3 => 600, _ => 45 };

    private void AdvancedSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var recipes = CustomRecipeCatalog.BuildIndex(RecipeBox.Text, _customCommands);
            var corrections = AssistantFeatures.ReadCorrections(CorrectionBox.Text);
            _recipes = recipes;
            _corrections = corrections;
            _recipeText = RecipeBox.Text;
            _correctionText = CorrectionBox.Text;
            NaturalVoice.SetIdleTime(IsEconomical ? 5 : SelectedVoiceIdleTime());
            AdvancedFeedback.Text = SaveSettings() ? "Настройки сохранены" : "Не удалось сохранить настройки";
        }
        catch (FormatException ex) { AdvancedFeedback.Text = ex.Message; }
    }

    private void CorrectLast_Click(object sender, RoutedEventArgs e)
    {
        string raw = _lastCommandTranscript;
        if (raw.Length == 0) return;
        CorrectionBox.AppendText((CorrectionBox.Text.Length > 0 ? Environment.NewLine : "") + raw + " = ");
        CorrectionBox.CaretIndex = CorrectionBox.Text.Length;
        CorrectionBox.Focus();
    }

    private string _lastCommandTranscript = "";

    private void StartReminders()
    {
        if (File.Exists(ReminderFile))
        {
            try { _reminders.AddRange(JsonSerializer.Deserialize<List<Reminder>>(File.ReadAllText(ReminderFile)) ?? []); }
            catch (Exception ex) { Log("Не удалось открыть напоминания: " + ex.Message); }
        }
        _reminderTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _reminderTimer.Tick += (_, _) => CheckReminders();
        RefreshReminders();
    }

    private void RefreshReminders()
    {
        RemindersList.ItemsSource = _reminders.OrderBy(item => item.Due)
            .Select(item => $"{item.Due.ToLocalTime():dd.MM HH:mm:ss} · {item.Label}").ToArray();
        if (_reminders.Count > 0 || _reminderSpeech.Count > 0) _reminderTimer?.Start(); else _reminderTimer?.Stop();
    }

    private bool PersistReminders()
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            File.WriteAllText(ReminderFile + ".tmp", JsonSerializer.Serialize(_reminders));
            File.Move(ReminderFile + ".tmp", ReminderFile, true);
            return true;
        }
        catch (Exception ex) { Log("Не удалось сохранить напоминания: " + ex.Message); return false; }
    }

    private void CheckReminders()
    {
        if (_closing) return;
        var due = _reminders.Where(item => item.Due <= DateTimeOffset.Now).OrderBy(item => item.Due).ToArray();
        if (due.Length > 0)
        {
            foreach (var item in due) _reminders.Remove(item);
            PersistReminders();
            string message = string.Join(". ", due.Select(item => item.Timer ? "Таймер истёк" : "Напоминаю: " + item.Label));
            _reminderSpeech.Add(message);
            _tray?.ShowBalloonTip(4500, "Фрида", message, System.Windows.Forms.ToolTipIcon.Info);
            if (_hold is null)
            {
                _discardAudioUntil = DateTime.UtcNow.AddMilliseconds(350);
                System.Media.SystemSounds.Asterisk.Play();
            }
            RefreshReminders();
        }
        if (_reminderSpeech.Count > 0 && !_isSpeaking && _hold is null && !_decodingHold)
        {
            string message = string.Join(". ", _reminderSpeech);
            _reminderSpeech.Clear();
            RefreshReminders();
            Speak(message);
        }
    }

    private bool HandleReminders(string command)
    {
        if (command is "покажи таймеры" or "покажи напоминания" or "список напоминаний" or "открой напоминания" or "открой таймеры")
        {
            CommandsTab.IsChecked = true;
            RemindersPanel.IsExpanded = true;
            RemindersPanel.BringIntoView();
            Speak(_reminders.Count == 0 ? "Активных напоминаний нет." : $"Активных напоминаний: {_reminders.Count}.");
            return true;
        }
        if (!AssistantFeatures.TryReminder(command, DateTimeOffset.Now, out var reminder)) return false;
        if (reminder is null) { Speak("Укажи время, например: таймер на пять минут."); return true; }
        _reminders.Add(reminder);
        bool saved = PersistReminders();
        RefreshReminders();
        Speak(saved ? (reminder.Timer ? "Таймер запущен." : "Напоминание поставлено.") :
            "Сработает в текущем сеансе. Сохранить на диск не удалось.", brief: saved);
        return true;
    }

    private bool RunRecipe(string command)
    {
        if (!_recipes.TryGetValue(command, out var actions)) return false;
        int succeeded = 0;
        foreach (var action in actions)
        {
            try
            {
                if (action.Kind == "громкость")
                {
                    if (!ChangeVolume(int.Parse(action.Value) / 100f, absolute: true, announce: false)) continue;
                }
                else
                {
                    if ((action.Kind is "программа" or "ярлык" && !File.Exists(action.Value)) ||
                        (action.Kind == "папка" && !Directory.Exists(action.Value))) throw new IOException("Цель не найдена.");
                    using var process = Process.Start(new ProcessStartInfo(action.Value) { UseShellExecute = true });
                }
                succeeded++;
            }
            catch (Exception ex) { Log($"Сценарий «{command}», {action.Kind}: {ex.Message}"); }
        }
        Speak(succeeded == actions.Length ? $"Готово. Сценарий «{command}» выполнен." :
            $"Сценарий выполнен частично: {succeeded} из {actions.Length} действий.", brief: succeeded == actions.Length);
        return true;
    }

    private async Task<bool> HandlePowerAsync(string command)
    {
        var pending = _pendingPower;
        _pendingPower = null;
        if (command is "отмена" or "отмени действие" or "не подтверждаю")
        {
            if (pending is null) return false;
            Speak("Действие отменено.");
            return true;
        }
        if (CommandLanguage.IsPowerConfirmation(command))
        {
            if (pending is not { } request || request.Until < DateTimeOffset.UtcNow)
            {
                Speak("Сейчас нечего подтверждать.");
                return true;
            }
            Speak("Подтверждение принято.");
            await Task.Delay(1200);
            if (_closing) return true;
            if (request.Action == "сон") SetSuspendState(false, false, false);
            else using (Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"))
                { Arguments = request.Action == "выключение" ? "/s /t 0" : "/r /t 0", CreateNoWindow = true, UseShellExecute = false })) { }
            return true;
        }
        if (!CommandLanguage.IsPowerCommand(command)) return false;
        string action = command.StartsWith("переза") ? "перезагрузка" :
            command is "режим сна" or "усыпи компьютер" or "переведи компьютер в сон" ? "сон" : "выключение";
        _pendingPower = (action, DateTimeOffset.UtcNow.AddSeconds(45));
        Speak($"Запрошено действие: {action}. Скажи «{WakeWord}, подтверждаю» или удерживай клавишу и скажи «подтверждаю».");
        return true;
    }

}
