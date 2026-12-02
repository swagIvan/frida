using NAudio.Wave;

namespace FridayAssistant;

public partial class MainWindow
{
    private VoiceActivityCapture? _voiceActivity;
    private string _keywordModelPath = "";
    private OnDemandRecognition? _preparedWakeWorker;
    private OnDemandRecognition? _activeWakeWorker;
    private byte[]? _nextWakeAudio;

    private void PrepareWakeWorker()
    {
        if (_activeWakeWorker is not null || _preparedWakeWorker is not null) return;
        try { _preparedWakeWorker = new OnDemandRecognition(_keywordModelPath); }
        catch (System.ComponentModel.Win32Exception ex) { Log("Предзагрузка вызова по имени: " + ex.Message); }
    }

    private async void ReceiveWakeAudio(byte[] audio, WaveInEvent recording)
    {
        if (_activeWakeWorker is not null)
        {
            _nextWakeAudio ??= audio;
            return;
        }

        OnDemandRecognition? worker = null;
        try
        {
            worker = _preparedWakeWorker ?? new OnDemandRecognition(_keywordModelPath);
            _preparedWakeWorker = null;
            _activeWakeWorker = worker;
            string wake = WakeWord;
            var phrases = _recipes.Keys.Concat(CustomRecipeCatalog.SpokenPhrases(_customCommands)).ToArray();
            string text = await worker.RecognizeAsync(new OnDemandRecognition.Request(wake, audio, false, UsesGroq,
                _corrections.Keys.ToArray(), _recipes.Keys.ToArray(), phrases, RequireWakeWord: !IsAwaitingCommand));
            if (!ReferenceEquals(worker, _activeWakeWorker) || _closing || _hold is not null || _decodingHold ||
                !ReferenceEquals(recording, _waveIn) || string.IsNullOrWhiteSpace(text)) return;
            if (_isSpeaking) InterruptForWake(text);
            else ProcessRecognizedText(text);
        }
        catch (Exception ex)
        {
            if (!_closing && (worker is null || ReferenceEquals(worker, _activeWakeWorker)))
                Log("Ошибка вызова по имени: " + ex.Message);
        }
        finally
        {
            worker?.Dispose();
            if (worker is not null && ReferenceEquals(worker, _activeWakeWorker))
            {
                _activeWakeWorker = null;
                byte[]? next = _nextWakeAudio;
                _nextWakeAudio = null;
                if (next is not null && !_isSpeaking && !_closing && _hold is null && ReferenceEquals(recording, _waveIn))
                    ReceiveWakeAudio(next, recording);
            }
        }
    }

    private void CancelWakeRecognition()
    {
        _preparedWakeWorker?.Dispose();
        _preparedWakeWorker = null;
        _activeWakeWorker?.Dispose();
        _activeWakeWorker = null;
        _nextWakeAudio = null;
    }
}
