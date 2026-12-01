using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using NAudio.Wave;
using Forms = System.Windows.Forms;

namespace FridayAssistant;

public partial class MainWindow
{
    private DesktopHotkey? _hotkey;
    private DesktopHotkey? _dictationHotkey;
    private HotkeyChord _requestedHotkey = HotkeyChord.Default;
    private HotkeyChord _requestedDictationHotkey = HotkeyChord.DefaultDictation;
    private HotkeyChord _draftHotkey = HotkeyChord.Default;
    private HotkeyChord _draftDictationHotkey = HotkeyChord.DefaultDictation;
    private DispatcherTimer? _holdTimer;
    private volatile HoldRecording? _hold;
    private volatile bool _decodingHold;
    private OnDemandRecognition? _decodingWorker;
    private Forms.NotifyIcon? _tray;
    private Forms.ToolStripItem? _listenFromTray;
    private bool _dictateNext;

    private sealed class HoldRecording : IDisposable
    {
        private const int MaxBytes = 40 * 32000;
        private readonly MemoryStream _samples = new();
        private bool _closed;
        private double _level;
        public int Key { get; init; }
        public DateTimeOffset Began { get; } = DateTimeOffset.UtcNow;
        public DesktopHotkey.FocusTarget Target { get; init; }
        public bool Dictation { get; init; }
        public WaveInEvent? Device { get; set; }
        public OnDemandRecognition? Worker { get; set; }
        public double Level => Volatile.Read(ref _level);

        public void Add(byte[] buffer, int count)
        {
            double sum = 0;
            for (int index = 0; index + 1 < count; index += 2)
            {
                int sample = (short)(buffer[index] | buffer[index + 1] << 8);
                sum += (double)sample * sample;
            }
            Volatile.Write(ref _level, Math.Min(1, Math.Sqrt(sum / Math.Max(1, count / 2)) * 7 / 32768));
            lock (_samples)
            {
                if (!_closed) _samples.Write(buffer, 0, Math.Min(count, MaxBytes - (int)_samples.Length));
            }
        }

        public byte[] Read()
        {
            lock (_samples)
            {
                _closed = true;
                return _samples.ToArray();
            }
        }

        public void Dispose()
        {
            Device?.Dispose();
            Worker?.Dispose();
            lock (_samples)
            {
                _closed = true;
                _samples.Dispose();
            }
        }
    }

    private void StartDesktopControls()
    {
        if (_hotkey is not null) return;
        var source = (HwndSource)PresentationSource.FromVisual(this);
        _hotkey = new DesktopHotkey(source, 0x4652, () => BeginHold(false));
        _dictationHotkey = new DesktopHotkey(source, 0x4653, () => BeginHold(true));
        if (!_hotkey.TryAssign(_requestedHotkey))
            HotkeyFeedback.Text = "Windows не зарегистрировала сочетание. Назначь другое.";
        if (!_dictationHotkey.TryAssign(_requestedDictationHotkey))
            DictationHotkeyFeedback.Text = "Windows не зарегистрировала сочетание. Назначь другое.";
        _draftHotkey = _requestedHotkey;
        _draftDictationHotkey = _requestedDictationHotkey;
        RefreshHotkeyLabel();

        _holdTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(25) };
        _holdTimer.Tick += (_, _) =>
        {
            if (_hold is not { } hold) return;
            if ((hold.Key != 0 && !DesktopHotkey.KeyDown(hold.Key)) || DateTimeOffset.UtcNow - hold.Began >= TimeSpan.FromSeconds(40))
                _ = FinishHoldAsync();
            else VoiceOrb.Level = InputLevel.Value = hold.Level;
        };

        using var stream = System.Windows.Application.GetResourceStream(new Uri("Assets/Frida.ico", UriKind.Relative)).Stream;
        using var icon = new System.Drawing.Icon(stream);
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Открыть Фриду", null, (_, _) => Dispatcher.InvokeAsync(ShowFromTray));
        _listenFromTray = menu.Items.Add("Начать / остановить прослушивание", null, (_, _) => Dispatcher.InvokeAsync(async () =>
        {
            if (_isListening) StopListening(); else await StartListeningAsync();
        }));
        _listenFromTray.Enabled = !IsOnDemand;
        menu.Items.Add("Диктовать по следующему нажатию", null, (_, _) => Dispatcher.InvokeAsync(EnableDictation));
        menu.Items.Add("Выход", null, (_, _) => Dispatcher.InvokeAsync(Close));
        _tray = new Forms.NotifyIcon { Icon = (System.Drawing.Icon)icon.Clone(), Text = "Фрида", ContextMenuStrip = menu, Visible = true };
        _tray.DoubleClick += (_, _) => Dispatcher.InvokeAsync(ShowFromTray);
    }

    internal void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void Tray_Click(object sender, RoutedEventArgs e)
    {
        if (_tray is not null) Hide(); else WindowState = WindowState.Minimized;
    }

    private void RefreshHotkeyLabel()
    {
        HotkeyBox.Text = _draftHotkey.ToString();
        DictationHotkeyBox.Text = _draftDictationHotkey.ToString();
        HotkeyHint.Text = _hotkey?.Active is { VirtualKey: > 0 } active
            ? $"Удерживай {active}, чтобы говорить" : "Горячая клавиша отключена";
        if (_dictationHotkey?.Active is { VirtualKey: > 0 } dictation)
            HotkeyHint.Text += $"\nДиктовка: {dictation}";
    }

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool dictation = ReferenceEquals(sender, DictationHotkeyBox);
        var feedback = dictation ? DictationHotkeyFeedback : HotkeyFeedback;
        Key key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            Key.DeadCharProcessed => e.DeadCharProcessedKey,
            _ => e.Key
        };
        e.Handled = true;
        if (e.IsRepeat) return;
        var chord = HotkeyChord.Capture(key, Keyboard.Modifiers);
        if (chord.VirtualKey == 0 || !chord.IsSupported)
        {
            feedback.Text = "Windows не передала код этой клавиши. Попробуй другую.";
            return;
        }
        SetHotkeyDraft(dictation, chord);
        if (key is not (Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin))
            (dictation ? SaveDictationHotkeyButton : SaveHotkeyButton).Focus();
    }

    private void ClearHotkey_Click(object sender, RoutedEventArgs e) => SetHotkeyDraft(false, default);
    private void ClearDictationHotkey_Click(object sender, RoutedEventArgs e) => SetHotkeyDraft(true, default);
    private void SaveHotkey_Click(object sender, RoutedEventArgs e) => SaveHotkey(false);
    private void SaveDictationHotkey_Click(object sender, RoutedEventArgs e) => SaveHotkey(true);

    private void SetHotkeyDraft(bool dictation, HotkeyChord chord)
    {
        if (dictation) _draftDictationHotkey = chord; else _draftHotkey = chord;
        RefreshHotkeyLabel();
        (dictation ? DictationHotkeyFeedback : HotkeyFeedback).Text = "Нажми «Сохранить клавишу».";
    }

    private void SaveHotkey(bool dictation)
    {
        var registration = dictation ? _dictationHotkey : _hotkey;
        var feedback = dictation ? DictationHotkeyFeedback : HotkeyFeedback;
        var chord = dictation ? _draftDictationHotkey : _draftHotkey;
        var previous = dictation ? _requestedDictationHotkey : _requestedHotkey;
        var other = dictation ? _requestedHotkey : _requestedDictationHotkey;
        if (chord.VirtualKey != 0 && chord == other)
        {
            feedback.Text = "Эта клавиша уже назначена второй функции.";
            return;
        }
        if (_hold is not null || registration?.TryAssign(chord) != true)
        {
            feedback.Text = "Windows не приняла клавишу: она занята или зарезервирована.";
            return;
        }
        if (dictation) _requestedDictationHotkey = chord; else _requestedHotkey = chord;
        if (SaveSettings()) feedback.Text = "Клавиша сохранена.";
        else
        {
            registration.TryAssign(previous);
            if (dictation) _requestedDictationHotkey = previous; else _requestedHotkey = previous;
            feedback.Text = "Не удалось сохранить. Предыдущее назначение восстановлено.";
        }
        RefreshHotkeyLabel();
    }

    private void Dictation_Click(object sender, RoutedEventArgs e) => EnableDictation();

    private void EnableDictation()
    {
        if (_dictationHotkey?.Active is { VirtualKey: > 0 } dedicated)
        {
            ReplyText.Text = $"Щёлкни нужное поле и удерживай {dedicated}, чтобы диктовать.";
            _tray?.ShowBalloonTip(3000, "Диктовка", ReplyText.Text, Forms.ToolTipIcon.Info);
            return;
        }
        if (_hotkey?.Active is not { VirtualKey: > 0 } chord)
        {
            ReplyText.Text = "Сначала назначь горячую клавишу в настройках.";
            return;
        }
        _dictateNext = true;
        ReplyText.Text = $"Щёлкни нужное поле и удерживай {chord}. Следующая фраза будет вставлена туда.";
        _tray?.ShowBalloonTip(3000, "Диктовка", ReplyText.Text, Forms.ToolTipIcon.Info);
    }

    private async void SpeakCommand_Click(object sender, RoutedEventArgs e)
    {
        if (_hold is { Key: 0 }) await FinishHoldAsync();
        else BeginHold(false, manual: true);
    }

    private void BeginHold(bool dictationKey, bool manual = false)
    {
        var registration = dictationKey ? _dictationHotkey : _hotkey;
        if (_closing || _hold is not null || _decodingHold || _starting) return;
        var chord = manual ? default : registration?.Active ?? default;
        if (!manual && (chord.VirtualKey == 0 || HotkeyBox.IsKeyboardFocused || DictationHotkeyBox.IsKeyboardFocused)) return;
        if (!manual && !DesktopHotkey.KeyDown(chord.VirtualKey))
        {
            ReplyText.Text = "Удерживай сочетание до конца фразы.";
            return;
        }
        if (MicrophoneCombo.SelectedIndex < 0) { ReplyText.Text = "Выбери микрофон в настройках."; SetStatus("Выбери микрофон", "#FF6262"); return; }

        if (_isSpeaking)
        {
            _voiceRequest?.Cancel();
            _speechPrompt = null;
            _speech?.SpeakAsyncCancelAll();
            EndSpeech();
        }
        Volatile.Write(ref _awaitingUntil, 0);
        var hold = new HoldRecording { Key = chord.VirtualKey, Dictation = !manual && (dictationKey || _dictateNext), Target = DesktopHotkey.CurrentFocus() };
        _hold = hold;
        try
        {
            CancelWakeRecognition();
            lock (_recognitionLock) ResetSpeechInput();
            if (!_isListening)
            {
                hold.Device = new WaveInEvent { DeviceNumber = MicrophoneCombo.SelectedIndex,
                    WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 40, NumberOfBuffers = 3 };
                hold.Device.DataAvailable += (_, frame) => hold.Add(frame.Buffer, frame.BytesRecorded);
                hold.Device.RecordingStopped += (_, stopped) =>
                {
                    if (stopped.Exception is not null) Dispatcher.InvokeAsync(() =>
                    {
                        if (!ReferenceEquals(_hold, hold)) return;
                        CancelHold();
                        SetStatus("Ошибка микрофона", "#FF6262");
                        Log(stopped.Exception.Message);
                    });
                };
                hold.Device.StartRecording();
            }
            if (IsEconomical && !(UsesGroq && _groqEnabled && _groqKey is not null) && FindModelPath() is { Length: > 0 } path)
                TryPrepareRecognition(hold, path);
            if (!manual) _dictateNext = false;
            if (!hold.Dictation) PrepareVoiceForInteraction();
            _holdTimer?.Start();
            SetStatus(hold.Dictation ? "Диктовка" : "Говори", "#45D483");
        }
        catch (Exception ex)
        {
            CancelHold();
            SetStatus("Ошибка микрофона", "#FF6262");
            Log(ex.Message);
        }
    }

    private void CancelHold()
    {
        _holdTimer?.Stop();
        var hold = _hold;
        _hold = null;
        hold?.Dispose();
        if (hold is not null) InputLevel.Value = 0;
    }

    private async Task FinishHoldAsync()
    {
        if (_hold is not { } hold) return;
        _decodingHold = true;
        byte[] samples = hold.Read();
        using var preparedWorker = hold.Worker;
        hold.Worker = null;
        CancelHold();
        SetStatus("Распознаю фразу", "#B49BFF");
        try
        {
            if (samples.Length < 3200) { ReplyText.Text = hold.Key == 0 ? "Скажи фразу перед нажатием «Готово»." : "Удерживай клавишу до конца фразы."; return; }
            string wake = WakeWord;
            string? text = await TranscribeHoldWithGroqAsync(samples);
            if (_closing) return;
            if (text is null)
            {
                SetStatus("Распознаю локально", "#B49BFF");
                string path = FindModelPath();
                var recipePhrases = _recipes.Keys.Concat(CustomRecipeCatalog.SpokenPhrases(_customCommands)).ToArray();
                var request = new OnDemandRecognition.Request(wake, samples, hold.Dictation, UsesGroq,
                    _corrections.Keys.ToArray(), _recipes.Keys.ToArray(), recipePhrases);
                if (IsEconomical)
                {
                    if (path.Length == 0) throw new InvalidOperationException("Не найдена русская модель распознавания.");
                    using var worker = preparedWorker ?? new OnDemandRecognition(path);
                    _decodingWorker = worker;
                    text = await worker.RecognizeAsync(request);
                }
                else text = await Task.Run(() => DecodeHold(path, request));
            }
            if (_closing) return;
            if (string.IsNullOrWhiteSpace(text)) { ReplyText.Text = "Не расслышала. Проверь микрофон и повтори."; return; }
            TranscriptText.Text = text;
            if (hold.Dictation)
            {
                await WaitForModifiersAsync();
                ReplyText.Text = DesktopHotkey.TypeText(hold.Target, text) ? "Текст введён." :
                    "Не удалось ввести текст в исходное окно. Расшифровка осталась здесь.";
                return;
            }
            text = WakePhrase.RemoveOptionalPrefix(CommandLanguage.Normalize(text), wake);
            if (text.Length == 0) { ReplyText.Text = "Скажи саму команду или вопрос."; return; }
            Log("Голосовая команда: " + text);
            await ExecuteCommandAsync(text, deliberateFollowup: true);
        }
        catch (Exception ex)
        {
            if (!_closing)
            {
                Log("Ошибка команды по клавише: " + ex.Message);
                ReplyText.Text = "Не удалось выполнить команду по клавише.";
            }
        }
        finally
        {
            _decodingWorker = null;
            _decodingHold = false;
            if (!_closing) SetStatus(_isListening ? "Слушаю" : "Готова", _isListening ? "#45D483" : "#A0A4B4");
        }
    }

    private void TryPrepareRecognition(HoldRecording hold, string path)
    {
        try { hold.Worker = new OnDemandRecognition(path); }
        catch (System.ComponentModel.Win32Exception ex) { Log("Предзагрузка распознавания: " + ex.Message); }
    }

    private static async Task WaitForModifiersAsync()
    {
        for (int i = 0; i < 25 && (DesktopHotkey.KeyDown(0x10) || DesktopHotkey.KeyDown(0x11) || DesktopHotkey.KeyDown(0x12)); i++)
            await Task.Delay(20);
    }

    private string DecodeHold(string path, OnDemandRecognition.Request request)
    {
        lock (_recognitionLock)
        {
            if (path.Length == 0 && _model is null)
                throw new InvalidOperationException("Не найдена русская модель распознавания.");
            using var owned = _model is null ? LoadSpeechModel(path) : null;
            return OnDemandRecognition.Decode(_model ?? owned!, request);
        }
    }
}
