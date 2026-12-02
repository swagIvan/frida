using NAudio.CoreAudioApi;
using NAudio.Wave;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Speech.Synthesis;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using Vosk;
using Model = FridayAssistant.SpeechModel;
namespace FridayAssistant
{
    public partial class MainWindow : Window
    {

        private const string AppRegistryName = "FridayAssistant";

        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(25) };

        private SpeechRecognitionSession? _recognizer;
        private Model? _model;
        private string _lastPartial = "";
        private string _wakeHint = "";
        private DateTime _discardAudioUntil;
        private WaveInEvent? _waveIn;
        private SpeechSynthesizer? _speech;

        private readonly object _recognitionLock = new object();
        private readonly SemaphoreSlim _aiLock = new SemaphoreSlim(1, 1);

        private volatile bool _isListening;
        private volatile bool _isSpeaking;
        private long _awaitingUntil;
        private bool IsAwaitingCommand => Environment.TickCount64 < Volatile.Read(ref _awaitingUntil);
        private CancellationTokenSource? _voiceRequest;
        private Prompt? _speechPrompt;
        private bool _closing;
        private bool _starting;
        private readonly DispatcherTimer _speechMeterTimer;
        private double _speechLevel;
        private bool _loadingSettings = true;
        private int _selectedMicrophone;
        private string _microphoneName = "";
        private bool _refreshingMicrophones;

        private string SettingsDirectory => PortableProfile.SettingsDirectory;

        private string SettingsFile =>
            Path.Combine(SettingsDirectory, "settings.json");

        private string WakeWord => CommandLanguage.Normalize(WakeWordBox.Text) is { Length: > 0 } word ? word : "фрида";

        private sealed class AppSettings
        {
            public string WakeWord { get; set; } = "Фрида";
            public int Microphone { get; set; } = 0;
            public string MicrophoneName { get; set; } = "";
            public string? VoiceOutputId { get; set; }
            public bool AutoStart { get; set; }
            public bool UseAi { get; set; }
            public bool SemanticCommands { get; set; } = true;
            public bool ListenOnStartup { get; set; }
            public HotkeyChord? Hotkey { get; set; }
            public HotkeyChord? DictationHotkey { get; set; }
            public int SettingsFormat { get; set; }
            public int ThemeMode { get; set; } = 1;
            public bool CompactHome { get; set; }
            public string? Recipes { get; set; }
            public CustomRecipe[]? CustomCommands { get; set; }
            public string? Corrections { get; set; }
            public string? MusicFolder { get; set; }
            public MusicSettings? Music { get; set; }
            public int FeedbackMode { get; set; }
            public int VoiceIdleSeconds { get; set; } = 120;
            public int ListeningMode { get; set; }
        }

        public MainWindow()
        {
            InitializeComponent();
            _speechMeterTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(33)
            };
            _speechMeterTimer.Tick += (_, _) =>
            {
                double level = Volatile.Read(ref _speechLevel);
                VoiceOrb.Level = level;
                if (level > .02 && OrbCaption.Text == "Готовлю голос…")
                    OrbCaption.Text = "Отвечаю";
            };
        }

        private SpeechSynthesizer GetSystemSpeech()
        {
            if (_speech is not null) return _speech;
            _speech = new SpeechSynthesizer { Rate = 0, Volume = 100 };
            SelectRussianVoice(_speech);

            _speech.SpeakCompleted += (_, e) => Dispatcher.InvokeAsync(() =>
            {
                if (!ReferenceEquals(e.Prompt, _speechPrompt))
                    return;
                _speechPrompt = null;
                EndSpeech();
            });
            return _speech;
        }

        // ---------------------------------------------------------
        // ЗАПУСК И ЗАКРЫТИЕ ОКНА
        // ---------------------------------------------------------

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            int enabled = 1;
            DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref enabled, sizeof(int));
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            InitializeRecipeEditor();
            LoadSettings();
            if (PortableProfile.Enabled)
            {
                AutoStartCheck.IsEnabled = false;
                AutoStartCheck.ToolTip = "Автозапуск Windows недоступен в переносимой версии.";
            }
            RefreshListeningModeSettings();
            LoadCloudSpeech();
            ApplyAppearance();
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += WindowsPreferenceChanged;
            RefreshMicrophones();
            RefreshVoiceOutputs();
            VoiceDescription.Text = NaturalVoice.IsAvailable ? NaturalVoice.Description : "Резервный голос · Ирина";

            Height = Math.Min(840, SystemParameters.WorkArea.Height - 24);
            Width = 460;
            Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width - Width) / 2;
            Top = SystemParameters.WorkArea.Top + (SystemParameters.WorkArea.Height - Height) / 2;
            SetStatus("Готова", "#A0A4B4");
            try { StartDesktopControls(); }
            catch (Exception ex) { Log("Не удалось включить управление Windows: " + ex.Message); }
            StartReminders();
            AnimatePage(AppSurface);
            Log("Фрида готова к работе.");
            if (!IsOnDemand && ListenOnStartupCheck.IsChecked == true) _ = StartListeningAsync();
        }

        private void Window_Closing(
            object? sender,
            System.ComponentModel.CancelEventArgs e)
        {
            _closing = true;
            _musicRequest?.Cancel();
            _groqAttempt?.Cancel();
            _answerAttempt?.Cancel();
            _decodingWorker?.Dispose();
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= WindowsPreferenceChanged;
            CancelHold();
            _reminderTimer?.Stop();
            _hotkey?.Dispose();
            _dictationHotkey?.Dispose();
            if (_tray is not null)
            {
                _tray.Visible = false;
                _tray.ContextMenuStrip?.Dispose();
                _tray.Icon?.Dispose();
                _tray.Dispose();
            }
            _voiceRequest?.Cancel();
            _speechMeterTimer.Stop();
            NaturalVoice.Shutdown();
            StopListening();

            try
            {
                _speech?.SpeakAsyncCancelAll();
                _speech?.Dispose();
                Http.Dispose();
            }
            catch
            {
                // Завершение приложения.
            }
        }

        // ---------------------------------------------------------
        // НАСТРОЙКИ
        // ---------------------------------------------------------

        private void LoadSettings()
        {
            try
            {
                _loadingSettings = true;

                Directory.CreateDirectory(SettingsDirectory);

                if (!File.Exists(SettingsFile))
                    return;

                string json = File.ReadAllText(SettingsFile);

                AppSettings? settings =
                    JsonSerializer.Deserialize<AppSettings>(json);

                if (settings == null)
                    return;

                if (WakeWordBox != null)
                    WakeWordBox.Text = settings.WakeWord;

                _selectedMicrophone = settings.Microphone;
                _microphoneName = settings.MicrophoneName;
                _voiceOutputId = settings.VoiceOutputId;
                ResponseModeCombo.SelectedIndex = settings.UseAi ? 1 : 0;
                SemanticCommandsCheck.IsChecked = settings.SemanticCommands;
                ListenOnStartupCheck.IsChecked = settings.ListenOnStartup;

                if (AutoStartCheck != null)
                    AutoStartCheck.IsChecked = !PortableProfile.Enabled && settings.AutoStart;
                ReadFeatureSettings(settings);
            }
            catch (Exception ex)
            {
                Log("Ошибка загрузки настроек: " + ex.Message);
            }
            finally
            {
                _loadingSettings = false;
            }
        }

        private bool SaveSettings()
        {
            try
            {
                Directory.CreateDirectory(SettingsDirectory);

                AppSettings settings = new AppSettings
                {
                    WakeWord = WakeWordBox?.Text?.Trim() ?? "Фрида",
                    Microphone = MicrophoneCombo?.SelectedIndex ?? 0,
                    MicrophoneName = MicrophoneCombo?.SelectedItem?.ToString() ?? "",
                    VoiceOutputId = _voiceOutputId,
                    AutoStart = AutoStartCheck?.IsChecked == true,
                    UseAi = UsesGroq,
                    SemanticCommands = SemanticCommandsCheck?.IsChecked ?? true,
                    ListenOnStartup = ListenOnStartupCheck.IsChecked == true,
                    Hotkey = _requestedHotkey,
                    DictationHotkey = _requestedDictationHotkey,
                    SettingsFormat = 2,
                    ThemeMode = (int)_themeMode,
                    CompactHome = _compactHome,
                    Recipes = _recipeText,
                    CustomCommands = _customCommands,
                    Corrections = _correctionText,
                    MusicFolder = _musicFolder,
                    Music = _musicSettings,
                    FeedbackMode = FeedbackCombo.SelectedIndex,
                    VoiceIdleSeconds = SelectedVoiceIdleTime(),
                    ListeningMode = (int)_listeningMode
                };

                string json = JsonSerializer.Serialize(
                    settings,
                    new JsonSerializerOptions
                    {
                        WriteIndented = true
                    });

                string temporaryFile = SettingsFile + ".tmp";
                File.WriteAllText(temporaryFile, json);
                File.Move(temporaryFile, SettingsFile, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                Log("Ошибка сохранения настроек: " + ex.Message);
                return false;
            }
        }

        private void SaveSettings_Click(object sender, RoutedEventArgs e)
        {
            if (!SaveSettings()) { SettingsFeedback.Text = "Не удалось сохранить настройки — смотри журнал"; return; }
            ApplyAutoStart();
            SettingsFeedback.Text = "Настройки сохранены";
            if (_isListening) { StopListening(); _ = StartListeningAsync(); }
        }

        private void WakeWordBox_TextChanged(
            object sender,
            TextChangedEventArgs e)
        {
            if (!_loadingSettings)
                SaveSettings();
        }

        private void AutoStartCheck_Changed(
            object sender,
            RoutedEventArgs e)
        {
            if (_loadingSettings || AutoStartCheck == null)
                return;

            SaveSettings();
            ApplyAutoStart();
        }

        private void ApplyAutoStart()
        {
            if (PortableProfile.Enabled || AutoStartCheck == null)
                return;

            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run",
                    true);

                if (key == null)
                    return;

                if (AutoStartCheck.IsChecked == true)
                {
                    string exePath =
                        Process.GetCurrentProcess().MainModule?.FileName ?? "";

                    if (!string.IsNullOrWhiteSpace(exePath))
                        key.SetValue(AppRegistryName, "\"" + exePath + "\"");
                }
                else
                {
                    key.DeleteValue(AppRegistryName, false);
                }
            }
            catch (Exception ex)
            {
                Log("Ошибка автозапуска: " + ex.Message);
            }
        }

        // ---------------------------------------------------------
        // МИКРОФОНЫ
        // ---------------------------------------------------------

        private void RefreshMicrophones()
        {
            try
            {
                _refreshingMicrophones = true;
                if (MicrophoneCombo.SelectedItem is string selected) _microphoneName = selected;
                MicrophoneCombo.Items.Clear();

                int count = WaveIn.DeviceCount;

                for (int i = 0; i < count; i++)
                {
                    WaveInCapabilities capabilities =
                        WaveIn.GetCapabilities(i);

                    MicrophoneCombo.Items.Add(capabilities.ProductName);
                }

                if (MicrophoneCombo.Items.Count > 0)
                {
                    int index = Math.Clamp(
                        _selectedMicrophone,
                        0,
                        MicrophoneCombo.Items.Count - 1);

                    int named = MicrophoneCombo.Items.IndexOf(_microphoneName);
                    MicrophoneCombo.SelectedIndex = named >= 0 ? named : index;
                }
                else
                {
                    Log("Микрофоны не обнаружены.");
                }
            }
            catch (Exception ex)
            {
                Log("Ошибка поиска микрофонов: " + ex.Message);
            }
            finally { _refreshingMicrophones = false; }
        }

        private void RefreshMicrophones_Click(
            object sender,
            RoutedEventArgs e)
        {
            RefreshMicrophones();
            Log("Список микрофонов обновлён.");
        }

        private async void MicrophoneCombo_SelectionChanged(
            object sender,
            SelectionChangedEventArgs e)
        {
            if (!_refreshingMicrophones && MicrophoneCombo.SelectedIndex >= 0)
            {
                _selectedMicrophone = MicrophoneCombo.SelectedIndex;

                _microphoneName = MicrophoneCombo.SelectedItem?.ToString() ?? "";
                if (!_loadingSettings) SaveSettings();
                if (_isListening) { StopListening(); await StartListeningAsync(); }
            }
        }

        // ---------------------------------------------------------
        // ЗАПУСК РАСПОЗНАВАНИЯ
        // ---------------------------------------------------------

        private async void StartButton_Click(object sender, RoutedEventArgs e)
        {
            await StartListeningAsync();
        }

        private void StopButton_Click(object sender, RoutedEventArgs e)
        {
            StopListening();
        }

        private async Task StartListeningAsync()
        {
            if (IsOnDemand || _isListening || _starting || _closing || _hold is not null || _decodingHold)
                return;

            try
            {
                if (MicrophoneCombo.SelectedIndex < 0)
                {
                    MessageBox.Show(
                        "Сначала выбери микрофон.",
                        "F.R.I.D.A.Y.",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    return;
                }

                string modelPath = FindModelPath();

                if (string.IsNullOrWhiteSpace(modelPath))
                {
                    MessageBox.Show(
                        "Не найдена модель Vosk.\n\n" +
                        "Создай папку model рядом с проектом и помести туда " +
                        "распакованную русскую модель Vosk.",
                        "Модель распознавания не найдена",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);

                    return;
                }

                _starting = true;
                SetStatus("Загружаю распознавание", "#5144C9");

                string wake = WakeWord;
                var recipePhrases = _recipes.Keys.Concat(CustomRecipeCatalog.SpokenPhrases(_customCommands)).ToArray();
                bool keywordOnly = _listeningMode == ListeningMode.Keyword;
                if (keywordOnly)
                {
                    _keywordModelPath = modelPath;
                    lock (_recognitionLock) _voiceActivity = new VoiceActivityCapture();
                }
                else
                {
                    var (model, session) = await Task.Run(() => LoadRecognizer(modelPath, wake, recipePhrases));
                    if (_closing)
                    {
                        session.Dispose();
                        model.Dispose();
                        return;
                    }
                    lock (_recognitionLock)
                    {
                        _recognizer = session;
                        _model = model;
                    }
                }

                _waveIn?.Dispose();

                _waveIn = new WaveInEvent
                {
                    DeviceNumber = MicrophoneCombo.SelectedIndex,
                    WaveFormat = new WaveFormat(16000, 16, 1),
                    BufferMilliseconds = 80,
                    NumberOfBuffers = 4
                };

                _waveIn.DataAvailable += WaveIn_DataAvailable;
                _waveIn.RecordingStopped += WaveIn_RecordingStopped;

                Volatile.Write(ref _awaitingUntil, 0);
                _isListening = true;
                _waveIn.StartRecording();
                if (!IsEconomical) PrepareVoiceForInteraction();

                SetStatus("Слушаю", "#45D483");
                Log("Распознавание речи запущено.");

                _wakeHint = $"Скажи «{WakeWord}, …»";
                ListeningHint.Text = _wakeHint;
                ReplyText.Text = "Готова. Можешь говорить.";
            }
            catch (Exception ex)
            {
                if (_closing)
                    return;
                StopListening();
                SetStatus("Ошибка запуска", "#FF6262");
                ReplyText.Text = ex.Message;
                Log("Ошибка запуска: " + ex.Message);
            }
            finally
            {
                _starting = false;
                if (!_closing)
                {
                    StartButton.IsEnabled = !IsOnDemand && !_isListening;
                    CommandVoiceButton.IsEnabled = !_decodingHold && _hold is null;
                }
            }
        }

        private static (Model Model, SpeechRecognitionSession Session) LoadRecognizer(string path, string wake, string[] recipePhrases)
        {
            var model = LoadSpeechModel(path);
            try { return (model, new SpeechRecognitionSession(model, wake, recipePhrases)); }
            catch { model.Dispose(); throw; }
        }

        private static Model LoadSpeechModel(string path)
        {
            Vosk.Vosk.SetLogLevel(-1);
            return new Model(path);
        }

        private string FindModelPath()
        {
            string basePath = AppContext.BaseDirectory;

            string[] possiblePaths =
            {
                Path.Combine(basePath, "model"),
                Path.Combine(basePath, "vosk-model-small-ru-0.22"),
                Path.Combine(basePath, "Models", "vosk-model-small-ru-0.22"),
                Path.Combine(
                    Directory.GetCurrentDirectory(),
                    "model")
            };

            foreach (string path in possiblePaths)
            {
                if (Directory.Exists(path) &&
                    Directory.Exists(Path.Combine(path, "am")) &&
                    Directory.Exists(Path.Combine(path, "conf")))
                {
                    return path;
                }
            }

            return "";
        }

        private void WaveIn_DataAvailable(object? sender, WaveInEventArgs e)
        {
            if (!_isListening || !ReferenceEquals(sender, _waveIn)) return;
            if (_hold is { } hold)
            {
                hold.Add(e.Buffer, e.BytesRecorded);
                return;
            }
            if (_decodingHold || DateTime.UtcNow < _discardAudioUntil)
                return;
            try
            {
                SpeechFrame? frame = null;
                bool startedWakeCapture = false;
                byte[]? wakeAudio = null;
                double sum = 0;
                int peak = 0;
                for (int i = 0; i + 1 < e.BytesRecorded; i += 2)
                {
                    int sample = (short)(e.Buffer[i] | e.Buffer[i + 1] << 8);
                    sum += (double)sample * sample;
                    peak = Math.Max(peak, Math.Abs(sample));
                }
                double rms = Math.Sqrt(sum / Math.Max(1, e.BytesRecorded / 2)) / 32768;
                lock (_recognitionLock)
                {
                    if (!_isListening || !ReferenceEquals(sender, _waveIn)) return;
                    if (_voiceActivity is { } capture)
                        startedWakeCapture = capture.Accept(e.Buffer, e.BytesRecorded, rms, out wakeAudio);
                    else frame = _recognizer?.Accept(e.Buffer, e.BytesRecorded);
                }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_closing || !_isListening || _hold is not null || _decodingHold || !ReferenceEquals(sender, _waveIn)) return;
                    double level = Math.Min(1, rms * 7);
                    InputLevel.Value = level;
                    VoiceOrb.Level = level;
                    bool awaiting = IsAwaitingCommand;
                    string hint = peak > 32300 ? "Сигнал громкий — отодвинь микрофон немного дальше" :
                        awaiting ? "Я слушаю команду. Слово активации можно не повторять." : _wakeHint;
                    if (ListeningHint.Text != hint)
                        ListeningHint.Text = hint;
                    if (startedWakeCapture) PrepareWakeWorker();
                    if (wakeAudio is not null && sender is WaveInEvent recording) ReceiveWakeAudio(wakeAudio, recording);
                    if (frame is null) return;
                    if (_isSpeaking)
                    {
                        var heard = frame.Candidates?.FirstOrDefault(c => !c.Guided)?.Text ?? frame.Partial;
                        if (WakePhrase.GetPrefixLength(heard, WakeWord) > 0) InterruptForWake(frame.Candidates == null ? WakeWord : heard);
                        return;
                    }
                    if (frame.Partial.Length > 0 && frame.Partial != _lastPartial)
                    {
                        _lastPartial = frame.Partial;
                        TranscriptText.Text = frame.Partial + "…";
                        if (WakePhrase.GetPrefixLength(frame.Partial, WakeWord) > 0)
                            PrepareVoiceForInteraction();
                    }
                    if (frame.Candidates is not null)
                    {
                        _lastPartial = "";
                        string wake = WakeWord;
                        string selected = SpeechRecognitionSession.Select(frame.Candidates, wake, awaiting,
                            UsesGroq, _corrections.ContainsKey, _recipes.ContainsKey);
                        LogRecognition(frame.Candidates, selected, wake, awaiting);
                        if (selected.Length > 0) ProcessRecognizedText(selected);
                        else if (frame.Candidates.FirstOrDefault(c => !c.Guided) is { } heard)
                            TranscriptText.Text = heard.Text;
                    }
                }));
            }
            catch (Exception ex)
            {
                Dispatcher.BeginInvoke(new Action(() => { if (!_closing) Log("Ошибка распознавания: " + ex.Message); }));
            }
        }

        private void LogRecognition(IReadOnlyList<SpeechCandidate> candidates, string selected, string wake, bool awaiting)
        {
            if (candidates.Count == 0 || (!awaiting && selected.Length == 0 &&
                !candidates.Any(candidate => WakePhrase.GetPrefixLength(candidate.Text, wake) > 0)))
                return;

            static string Display(string? value) => string.IsNullOrEmpty(value) ? "—" :
                value.Length <= 160 ? value : value[..160] + "…";
            var free = candidates.FirstOrDefault(candidate => !candidate.Guided);
            var guided = candidates.FirstOrDefault(candidate => candidate.Guided);
            Log($"Распознано: {Display(free?.Text)} | Словарь: {Display(guided?.Text)} | Выбрано: {Display(selected)}");
        }

        private void WaveIn_RecordingStopped(
            object? sender,
            StoppedEventArgs e)
        {
            if (e.Exception != null)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!ReferenceEquals(sender, _waveIn))
                        return;
                    StopListening();
                    SetStatus("Ошибка микрофона", "#FF6262");
                    Log("Ошибка микрофона: " + e.Exception.Message);
                }));
            }
        }

        private void StopListening()
        {
            CancelHold();
            CancelWakeRecognition();
            _isListening = false;
            Volatile.Write(ref _awaitingUntil, 0);
            InputLevel.Value = 0;
            _lastPartial = "";

            WaveInEvent? recording = _waveIn;
            _waveIn = null;

            try
            {
                if (recording is not null)
                {
                    recording.DataAvailable -= WaveIn_DataAvailable;
                    recording.RecordingStopped -= WaveIn_RecordingStopped;
                    recording.Dispose();
                }
            }
            catch
            {
                // Микрофон уже остановлен.
            }

            lock (_recognitionLock)
            {
                _recognizer?.Dispose();
                _recognizer = null;
                _voiceActivity?.Dispose();
                _voiceActivity = null;
                _model?.Dispose();
                _model = null;
            }

            SetStatus("Остановлено", "#777F91");
        }

        // ---------------------------------------------------------
        // ОБРАБОТКА РЕЧИ
        // ---------------------------------------------------------

        private async void ProcessRecognizedText(string text)
        {
            if (!_isListening || _isSpeaking || string.IsNullOrWhiteSpace(text))
                return;

            text = CommandLanguage.Normalize(text);
            TranscriptText.Text = text;
            int wakeLength = WakePhrase.GetPrefixLength(text, WakeWord);
            if (wakeLength == 0 && !IsAwaitingCommand)
                return;

            if (wakeLength > 0)
                text = text[wakeLength..];

            if (string.IsNullOrWhiteSpace(text))
            {
                Volatile.Write(ref _awaitingUntil, Environment.TickCount64 + 12_000);
                PrepareVoiceForInteraction();
                OrbCaption.Text = "Да, я слушаю";
                ListeningHint.Text = "Теперь скажи команду";
                ReplyText.Text = "";
                return;
            }

            Volatile.Write(ref _awaitingUntil, 0);
            Log("Команда: " + text);
            try
            {
                await ExecuteCommandAsync(text);
            }
            catch (Exception ex)
            {
                Log("Ошибка выполнения: " + ex.Message);
                Speak("Не удалось выполнить команду.");
            }
        }

        private async Task ExecuteCommandAsync(string command, bool deliberateFollowup = false)
        {
            long turn = ++_intentTurn;
            string spoken = CommandLanguage.Clean(command);
            command = CommandLanguage.Canonicalize(command);
            _lastCommandTranscript = command;
            if (MediaCommandLanguage.IsNegative(spoken))
            {
                Speak("Оставляю как есть.", brief: true);
                return;
            }
            if (await HandlePowerAsync(command)) return;
            if (_corrections.TryGetValue(command, out string? correction))
            {
                Log($"Поправка: «{command}» → «{correction}»");
                command = correction;
            }
            if (RunRecipe(command) || HandleReminders(command)) return;
            if (command is "режим диктовки" or "включи диктовку" or "открой диктовку") { EnableDictation(); return; }
            if (command is "ты тут" or "ты здесь") { Speak("Да, да, я на месте."); return; }
            if (command is "анализ и диагностика проблем" or "диагностика компьютера" or "проверь компьютер") { var report = await QuickDiagnostics.ReadAsync(); if (!_closing && turn == _intentTurn) Speak(report); return; }
            if (await HandleMusicAsync(command)) return;

            if (VolumeCommand.TryMatch(command, out int? percent))
            {
                if (percent is int value)
                    ChangeVolume(value / 100f, absolute: true);
                else
                    Speak("Назови громкость от нуля до ста.");
                return;
            }

            // -----------------------------------------------------
            // ОСНОВНЫЕ ФРАЗЫ
            // -----------------------------------------------------

            if (command is "я выиграл" or "я победил" or "мы выиграли" or "я выиграла")
            {
                Speak("Поздравляю с победой!");
                return;
            }

            if (ContainsAny(command,
                "привет",
                "здравствуй",
                "доброе утро",
                "добрый вечер"))
            {
                Speak("Приветствую. Чем могу помочь?");
                return;
            }

            if (ContainsAny(command,
                "как дела",
                "как ты"))
            {
                Speak("Работаю стабильно. Все системы в норме.");
                return;
            }

            if (ContainsAny(command,
                "молодец",
                "красава",
                "хорошая работа"))
            {
                Speak("Спасибо!");
                return;
            }

            if (ContainsAny(command,
                "спасибо",
                "благодарю"))
            {
                Speak("Всегда пожалуйста.");
                return;
            }

            // -----------------------------------------------------
            // ПОМОЩЬ И ОСТАНОВКА
            // -----------------------------------------------------

            if (ContainsAny(command, "список команд", "что ты умеешь", "помощь"))
            {
                Speak(
                    "Я умею управлять компьютером, запускать приложения, " +
                    "управлять музыкой и громкостью, сообщать время, дату " +
                    "и погоду, а также отвечать на вопросы.");

                return;
            }

            if (ContainsAny(command,
                "прекрати слушать",
                "останови прослушивание",
                "выключи микрофон",
                "остановись"))
            {
                StopListening();
                Speak("Голосовое управление остановлено.");
                return;
            }

            // -----------------------------------------------------
            // ВРЕМЯ И ДАТА
            // -----------------------------------------------------

            if (ContainsAny(command, "который час", "скажи время", "текущее время"))
            {
                Speak("Сейчас " + DateTime.Now.ToString("HH:mm"));
                return;
            }

            if (ContainsAny(command, "какое сегодня число", "какая сегодня дата", "сегодняшняя дата"))
            {
                Speak(DateTime.Now.ToString(
                    "d MMMM yyyy года",
                    new CultureInfo("ru-RU")));

                return;
            }

            // -----------------------------------------------------
            // ПОГОДА
            // -----------------------------------------------------

            if (await HandleWeatherAsync(command, deliberateFollowup)) return;

            // -----------------------------------------------------
            // ВЫКЛЮЧЕНИЕ И ПИТАНИЕ
            // -----------------------------------------------------


            // -----------------------------------------------------
            // ГРОМКОСТЬ
            // -----------------------------------------------------

            if (ContainsAny(command, "увеличь громкость", "громче", "прибавь звук"))
            {
                ChangeVolume(0.10f);
                return;
            }

            if (ContainsAny(command, "уменьши громкость", "тише", "убавь звук"))
            {
                ChangeVolume(-0.10f);
                return;
            }

            if (ContainsAny(command, "выключи звук", "отключи звук", "без звука"))
            {
                SetMute(true);
                return;
            }

            if (ContainsAny(command, "включи звук", "верни звук"))
            {
                SetMute(false);
                return;
            }

            // -----------------------------------------------------
            // МУЗЫКА
            // -----------------------------------------------------

            if (ContainsAny(command, "следующий трек", "следующая песня", "переключи песню"))
            {
                PressMediaKey(0xB0);
                Speak("Следующий трек.", brief: true);
                return;
            }

            if (ContainsAny(command, "предыдущий трек", "предыдущая песня"))
            {
                PressMediaKey(0xB1);
                Speak("Предыдущий трек.", brief: true);
                return;
            }

            if (MediaCommandLanguage.ExactPlayback(command) is string playback)
            {
                await SetPlaybackAsync(playback);
                return;
            }

            // -----------------------------------------------------
            // ЗАПУСК ПРОГРАММ
            // -----------------------------------------------------

            string? desktopTarget = DesktopCommands.GetTarget(command);
            if (desktopTarget is not null)
            {
                string? launchTarget = DesktopCommands.ResolveLaunchTarget(desktopTarget);
                if (launchTarget is null)
                    Speak($"Не удалось найти {desktopTarget} на этом компьютере.");
                else
                    LaunchTarget(launchTarget, $"Открываю {desktopTarget}.");
                return;
            }

            if (ContainsAny(command, "открой гугл", "открой браузер", "запусти браузер"))
            {
                LaunchTarget("https://www.google.com/", "Открываю браузер.");
                return;
            }

            if (ContainsAny(command, "открой блокнот"))
            {
                LaunchTarget("notepad.exe", "Открываю блокнот.");
                return;
            }

            if (ContainsAny(command, "открой калькулятор"))
            {
                LaunchTarget("calc.exe", "Открываю калькулятор.");
                return;
            }

            if (ContainsAny(command, "открой проводник"))
            {
                LaunchTarget("explorer.exe", "Открываю проводник.");
                return;
            }

            if (await TrySemanticMediaAsync(spoken, turn)) return;
            if (UsesGroq)
                await AskGroqAsync(command, deliberateFollowup);
            else
                Speak("Не поняла. Повтори?");
        }

        private static bool ContainsAny(string text, params string[] phrases)
        {
            foreach (string phrase in phrases)
            {
                if (string.Equals(text, CommandLanguage.Normalize(phrase), StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        // ---------------------------------------------------------
        // УПРАВЛЕНИЕ ГРОМКОСТЬЮ
        // ---------------------------------------------------------

        private bool ChangeVolume(float change, bool absolute = false, bool announce = true)
        {
            try
            {
                using MMDeviceEnumerator enumerator = new MMDeviceEnumerator();

                using MMDevice device = enumerator.GetDefaultAudioEndpoint(
                    DataFlow.Render,
                    Role.Multimedia);

                float volume =
                    device.AudioEndpointVolume.MasterVolumeLevelScalar;

                volume = Math.Clamp(absolute ? change : volume + change, 0f, 1f);

                device.AudioEndpointVolume.MasterVolumeLevelScalar = volume;
                device.AudioEndpointVolume.Mute = false;
                int percent = (int)Math.Round(device.AudioEndpointVolume.MasterVolumeLevelScalar * 100);
                if (announce) Speak($"Готово. Громкость {percent} процентов.", brief: true);
                return true;
            }
            catch (Exception ex)
            {
                Log("Ошибка управления громкостью: " + ex.Message);
                if (announce) Speak("Не удалось изменить громкость.");
                return false;
            }
        }

        private void SetMute(bool mute)
        {
            try
            {
                using MMDeviceEnumerator enumerator = new MMDeviceEnumerator();

                using MMDevice device = enumerator.GetDefaultAudioEndpoint(
                    DataFlow.Render,
                    Role.Multimedia);

                device.AudioEndpointVolume.Mute = mute;
                Speak(mute ? "Звук выключен." : "Звук включён.");
            }
            catch (Exception ex)
            {
                Log("Ошибка управления звуком: " + ex.Message);
                Speak("Не удалось изменить звук.");
            }
        }

        // ---------------------------------------------------------
        // МЕДИА-КЛАВИШИ
        // ---------------------------------------------------------

        [DllImport("user32.dll")]
        private static extern void keybd_event(
            byte bVk,
            byte bScan,
            uint dwFlags,
            UIntPtr dwExtraInfo);

        private static void PressMediaKey(byte key)
        {
            const uint KEYEVENTF_KEYUP = 0x0002;

            keybd_event(key, 0, 0, UIntPtr.Zero);
            keybd_event(key, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        // ---------------------------------------------------------
        // РЕЖИМ СНА
        // ---------------------------------------------------------

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern bool SetSuspendState(
            bool hibernate,
            bool forceCritical,
            bool disableWakeEvent);

        // ---------------------------------------------------------
        // ЗАПУСК ПРОГРАММ И ПАПОК
        // ---------------------------------------------------------

        private void LaunchTarget(string target, string confirmation)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = target,
                    UseShellExecute = true
                });
                Log("Цель запуска: " + target);
                Speak(confirmation, brief: true);
            }
            catch (Exception ex)
            {
                Log("Ошибка запуска: " + ex.Message);
                Speak("Не удалось открыть приложение или папку.");
            }
        }

        // ---------------------------------------------------------
        // РЕЧЬ
        // ---------------------------------------------------------

        private static void SelectRussianVoice(SpeechSynthesizer speech)
        {
            try
            {
                foreach (InstalledVoice voice in speech.GetInstalledVoices())
                {
                    if (voice.Enabled &&
                        voice.VoiceInfo.Culture.Name.StartsWith(
                            "ru",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        speech.SelectVoice(voice.VoiceInfo.Name);
                        return;
                    }
                }
            }
            catch
            {
                // Используется системный голос по умолчанию.
            }
        }

        private void PreviewVoice_Click(object sender, RoutedEventArgs e)
        {
            Speak("Привет! Я Фрида. Рада тебя слышать. Если понадобится помощь, просто позови меня. Что будем делать сегодня?");
        }

        private async void Speak(string text, bool brief = false)
        {
            if (_closing || string.IsNullOrWhiteSpace(text)) return;
            Log("Фрида: " + text);
            ReplyText.Text = text;
            if (brief && FeedbackCombo.SelectedIndex is 1 or 2)
            {
                if (FeedbackCombo.SelectedIndex == 1)
                {
                    _discardAudioUntil = DateTime.UtcNow.AddMilliseconds(350);
                    System.Media.SystemSounds.Asterisk.Play();
                }
                return;
            }
            _voiceRequest?.Cancel();
            _speechPrompt = null;
            _speech?.SpeakAsyncCancelAll();
            using var request = new CancellationTokenSource();
            _voiceRequest = request;
            string? outputId = _voiceOutputId;
            _isSpeaking = true;
            Volatile.Write(ref _speechLevel, 0);
            _speechMeterTimer.Start();
            UpdateOrb();
            void ReportLevel(double level)
            {
                if (!request.IsCancellationRequested)
                    Volatile.Write(ref _speechLevel, level);
            }
            void Finished()
            {
                if (ReferenceEquals(_voiceRequest, request) && !_closing) EndSpeech();
            }
            try
            {
                if (NaturalVoice.IsAvailable)
                {
                    try
                    {
                        if (!NaturalVoice.IsPrepared) OrbCaption.Text = "Готовлю голос…";
                        await NaturalVoice.SpeakAsync(text, request.Token, ReportLevel, outputId);
                        VoiceDescription.Text = NaturalVoice.Description;
                        Finished();
                        return;
                    }
                    catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
                    catch (Exception ex)
                    {
                        if (_closing) return;
                        VoiceDescription.Text = "Резервный голос · Ирина";
                        Log("Естественный голос недоступен: " + ex.Message);
                    }
                }
                request.Token.ThrowIfCancellationRequested();
                if (PiperVoice.IsAvailable)
                {
                    try { await PiperVoice.SpeakAsync(NaturalVoice.PrepareText(text), request.Token, ReportLevel, outputId); Finished(); return; }
                    catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
                    catch (Exception ex) { Log("Резервный нейроголос недоступен: " + ex.Message); }
                }
                request.Token.ThrowIfCancellationRequested();
                VoiceDescription.Text = "Резервный голос Windows";
                string prepared = NaturalVoice.PrepareText(text);
                if (outputId is not null)
                {
                    await SpeakSystemOnOutputAsync(prepared, outputId, request.Token, ReportLevel);
                    Finished();
                    return;
                }
                _speechPrompt = GetSystemSpeech().SpeakAsync(prepared);
                if (_speechPrompt is null) Finished();
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception ex) { Finished(); Log("Ошибка озвучивания: " + ex.Message); }
            finally { if (ReferenceEquals(_voiceRequest, request)) _voiceRequest = null; }
        }

        private Task? _voicePreparation;
        private long _lastPrepare;

        private void PrepareVoiceForInteraction()
        {
            long now = Environment.TickCount64;
            if (_closing || _isSpeaking || _voicePreparation is { IsCompleted: false } ||
                (now - _lastPrepare < 3000 && _lastPrepare != 0) || !NaturalVoice.IsAvailable || NaturalVoice.IsPrepared)
                return;
            _lastPrepare = now;
            _voicePreparation = PrepareVoiceAsync();
        }

        private async Task PrepareVoiceAsync()
        {
            try { await NaturalVoice.PrepareAsync(); }
            catch (Exception ex) { if (!_closing) Log("Предзагрузка голоса: " + ex.Message); }
        }

        private void EndSpeech()
        {
            CancelWakeRecognition();
            lock (_recognitionLock)
                ResetSpeechInput();
            _isSpeaking = false;
            _speechMeterTimer.Stop();
            Volatile.Write(ref _speechLevel, 0);
            _discardAudioUntil = DateTime.UtcNow.AddMilliseconds(180);
            if (!_closing)
                UpdateOrb();
        }

        private void InterruptForWake(string heard)
        {
            if (WakePhrase.GetPrefixLength(heard, WakeWord) == 0) return;
            _voiceRequest?.Cancel();
            _speechPrompt = null;
            _speech?.SpeakAsyncCancelAll();
            EndSpeech();
            _discardAudioUntil = DateTime.MinValue;
            ProcessRecognizedText(heard);
        }

        private void ResetSpeechInput()
        {
            _recognizer?.Reset();
            _voiceActivity?.Reset();
        }

        private void UpdateOrb()
        {
            OrbCaption.Text = _isSpeaking ? "Отвечаю" : _isListening ? "Я тебя слушаю" : "Всегда рядом";
            if (_hold is not null) OrbCaption.Text = "Говори, я слушаю";
            VoiceOrb.Mode = _isSpeaking ? VoiceOrbMode.Speaking :
                _isListening || _hold is not null ? VoiceOrbMode.Listening : VoiceOrbMode.Idle;
            VoiceOrb.Level = _isSpeaking ? Volatile.Read(ref _speechLevel) : InputLevel.Value;
        }

        private void Log(string message)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => Log(message)));
                return;
            }

            string line = DateTime.Now.ToString("HH:mm:ss") +
                          "  " + message;

            LogList.Items.Add(line);

            while (LogList.Items.Count > 150)
                LogList.Items.RemoveAt(0);

            if (LogList.IsVisible && LogList.Items.Count > 0)
                LogList.ScrollIntoView(LogList.Items[^1]);
        }

        private void SetStatus(string description, string color)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() =>
                    SetStatus(description, color)));

                return;
            }

            StatusDescription.Text = description;
            if (_hold is { } hold)
                ListeningHint.Text = hold.Key == 0 ? "Нажми «Готово» в конце фразы" : "Отпусти клавишу в конце фразы";
            else if (!_isListening)
                ListeningHint.Text = IsOnDemand ? "Удерживай клавишу вызова или нажми «Сказать команду»." :
                    $"Нажми «Сказать команду» или включи вызов по имени «{WakeWord}».";
            CommandVoiceButton.Content = _hold is { Key: 0 } ? "Готово" : "Сказать команду";
            CommandVoiceButton.IsEnabled = !_decodingHold && !_starting && (_hold is null || _hold.Key == 0);
            StartButton.IsEnabled = !IsOnDemand && !_isListening && !_starting;
            StopButton.IsEnabled = _isListening;
            UpdateOrb();
            if (color is "#5144C9" or "#B49BFF")
                StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Accent");
            else StatusDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        }

        private void TitleBar_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.OriginalSource is System.Windows.Shapes.Ellipse || e.OriginalSource is Button) return;
            if (e.LeftButton == System.Windows.Input.MouseButtonState.Pressed) DragMove();
        }
        private void Close_Click(object sender, RoutedEventArgs e) => Close();
        private void Resize_Click(object sender, RoutedEventArgs e)
        {
            bool compact = Width > 480;
            Width = compact ? 460 : 520;
            Height = Math.Min(compact ? 840 : 940, SystemParameters.WorkArea.Height - 24);
            Top = SystemParameters.WorkArea.Top + (SystemParameters.WorkArea.Height - Height) / 2;
        }
        private void Navigation_Checked(object sender, RoutedEventArgs e)
        {
            if (HomePage is null || CommandsPage is null || SettingsPage is null) return;
            string page = (sender as RadioButton)?.Tag?.ToString() ?? "home";
            if (page == "commands") CommandsHint.Text = $"При включённом прослушивании начни со слова «{WakeWord}». Можно сделать паузу, а затем произнести команду.";
            HomePage.Visibility = page == "home" ? Visibility.Visible : Visibility.Collapsed;
            CommandsPage.Visibility = page == "commands" ? Visibility.Visible : Visibility.Collapsed;
            SettingsPage.Visibility = page == "settings" ? Visibility.Visible : Visibility.Collapsed;
            AnimatePage(page == "home" ? HomePage : page == "commands" ? CommandsPage : SettingsPage);
        }
        private static void AnimatePage(UIElement page)
        {
            if (!SystemParameters.ClientAreaAnimation) return;
            page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(230)));
            var move = new TranslateTransform();
            page.RenderTransform = move;
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(7, 0, TimeSpan.FromMilliseconds(260))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
        private void Example_Click(object sender, RoutedEventArgs e)
        {
            CommandsTab.IsChecked = true;
            CommandBox.Text = (sender as Button)?.Tag?.ToString() ?? "";
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
            {
                CommandBox.BringIntoView();
                CommandBox.Focus();
                CommandBox.CaretIndex = CommandBox.Text.Length;
            }));
        }
        private async void SendCommand_Click(object sender, RoutedEventArgs e) => await SendTypedCommandAsync();
        private async void CommandBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; await SendTypedCommandAsync(); }
        }
        private async Task SendTypedCommandAsync()
        {
            string text = CommandLanguage.Normalize(CommandBox.Text);
            if (text.Length == 0) return;
            TranscriptText.Text = text;
            text = WakePhrase.RemoveOptionalPrefix(text, WakeWord);
            if (text.Length == 0) return;
            HomeTab.IsChecked = true;
            Log("Текстовая команда: " + text);
            PrepareVoiceForInteraction();
            try { await ExecuteCommandAsync(text); }
            catch (Exception ex) { Log("Ошибка команды: " + ex.Message); Speak("Не удалось выполнить команду."); }
        }
        private void ResponseMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded || _loadingSettings) return;
            _previousAi = null;
            if (!UsesGroq)
            {
                _groqAttempt?.Cancel();
                _answerAttempt?.Cancel();
            }
            UpdateGroqSettingsLabel();
            ModeSettingsFeedback.Text = SaveSettings() ? "Режим сохранён." : "Не удалось сохранить режим.";
        }

        private void ListenOnStartup_Click(object sender, RoutedEventArgs e)
        {
            ModeSettingsFeedback.Text = SaveSettings() ? "Настройка сохранена." : "Не удалось сохранить настройку.";
        }
    }
}





