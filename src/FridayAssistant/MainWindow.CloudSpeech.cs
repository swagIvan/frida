using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace FridayAssistant;

public partial class MainWindow
{
    private static readonly HttpClient GroqHttp = new(new HttpClientHandler { AllowAutoRedirect = false });
    private static readonly GroqSpeechRecognition GroqSpeech = new(GroqHttp);
    private static readonly GroqAnswerService GroqAnswers = new(GroqHttp);
    private bool UsesGroq => ResponseModeCombo?.SelectedIndex == 1;
    private CancellationTokenSource? _answerAttempt;
    private CancellationTokenSource? _groqAttempt;
    private string? _groqKey;
    private bool _groqEnabled;

    private sealed record CloudSpeechSettings(bool Enabled, string EncryptedKey);

    private string CloudSettingsPath => Path.Combine(SettingsDirectory, "cloud-speech.json");

    private void LoadCloudSpeech()
    {
        try
        {
            if (!File.Exists(CloudSettingsPath)) return;
            var saved = JsonSerializer.Deserialize<CloudSpeechSettings>(File.ReadAllText(CloudSettingsPath));
            if (saved is null) return;
            byte[] bytes = ProtectedData.Unprotect(Convert.FromBase64String(saved.EncryptedKey), null, DataProtectionScope.CurrentUser);
            try
            {
                string key = Encoding.UTF8.GetString(bytes);
                if (!GroqSpeechRecognition.IsKey(key)) return;
                _groqKey = key;
                _groqEnabled = saved.Enabled;
                GroqSpeechCheck.IsChecked = saved.Enabled;
                UpdateGroqSettingsLabel();
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or FormatException or JsonException or ArgumentException)
        {
            GroqSpeechFeedback.Text = "Введи ключ Groq заново.";
        }
    }

    private void SaveGroqSpeech_Click(object sender, RoutedEventArgs e)
    {
        bool enabled = GroqSpeechCheck.IsChecked == true;
        string key = GroqSpeechKeyBox.Password.Trim();
        if (key.Length == 0) key = _groqKey ?? "";
        if ((enabled || key.Length > 0) && !GroqSpeechRecognition.IsKey(key))
        {
            GroqSpeechFeedback.Text = "Введи API-ключ Groq.";
            return;
        }
        if (key.Length == 0)
        {
            GroqSpeechFeedback.Text = "Groq выключен. Фрида распознаёт речь локально.";
            return;
        }

        byte[] bytes = Encoding.UTF8.GetBytes(key);
        try
        {
            string encrypted = Convert.ToBase64String(ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
            Directory.CreateDirectory(SettingsDirectory);
            string temporary = CloudSettingsPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(new CloudSpeechSettings(enabled, encrypted)));
            File.Move(temporary, CloudSettingsPath, overwrite: true);
            _groqAttempt?.Cancel();
            _groqKey = key;
            _groqEnabled = enabled;
            GroqSpeechKeyBox.Clear();
            UpdateGroqSettingsLabel();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            GroqSpeechFeedback.Text = "Не удалось сохранить настройки распознавания.";
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private async Task<string?> TranscribeHoldWithGroqAsync(byte[] samples)
    {
        if (!UsesGroq || !_groqEnabled || _groqKey is not { } key) return null;
        using var attempt = new CancellationTokenSource();
        _groqAttempt = attempt;
        SetStatus("Распознаю через Groq", "#B49BFF");
        try
        {
            var result = await GroqSpeech.TranscribeAsync(key, samples, attempt.Token);
            if (_closing || attempt.IsCancellationRequested) return null;
            if (result.Text is not null) Log("Речь распознана через Groq.");
            else if (result.Error is not null) Log($"{result.Error}. Пробую локальное распознавание.");
            return result.Text;
        }
        catch (OperationCanceledException) when (attempt.IsCancellationRequested)
        {
            return null;
        }
        finally { _groqAttempt = null; }
    }

    private void UpdateGroqSettingsLabel()
    {
        GroqSpeechFeedback.Text = _groqKey is null
            ? "Укажи ключ Groq для режима с нейросетью."
            : UsesGroq
                ? (_groqEnabled ? "Ключ сохранён. Groq используется для распознавания и ответов." : "Ключ сохранён. Groq используется для ответов.")
                : "Ключ сохранён. В локальном режиме Groq не используется.";
    }

    private async Task AskGroqAsync(string question, bool deliberateFollowup)
    {
        if (_groqKey is not { } key)
        {
            Speak("Укажи ключ Groq в настройках, чтобы я могла ответить на общий вопрос.");
            return;
        }
        if (!await _aiLock.WaitAsync(0))
        {
            ReplyText.Text = "Я ещё отвечаю на предыдущий вопрос.";
            return;
        }

        using var attempt = new CancellationTokenSource();
        _answerAttempt = attempt;
        try
        {
            SetStatus("Готовлю ответ", "#B49BFF");
            ReplyText.Text = "Обращаюсь к Groq…";
            _weatherUntil = default;
            (string Question, string Answer)? previous = deliberateFollowup &&
                _previousAi is { } turn && turn.Until >= DateTimeOffset.UtcNow ? (turn.Question, turn.Answer) : null;
            GroqAnswer result = await GroqAnswers.AskAsync(key, question, previous, attempt.Token);
            if (_closing || attempt.IsCancellationRequested) return;
            if (result.Text is not { } answer)
            {
                string error = result.Error ?? "Не удалось получить ответ Groq.";
                Log(error);
                Speak(error);
                return;
            }
            Log("Ответ Groq получен.");
            _previousAi = (question, answer, DateTimeOffset.UtcNow.AddMinutes(2));
            Speak(answer);
        }
        catch (OperationCanceledException) when (attempt.IsCancellationRequested)
        {
            if (!_closing && ReplyText.Text == "Обращаюсь к Groq…") ReplyText.Text = "Запрос отменён.";
        }
        finally
        {
            _answerAttempt = null;
            _aiLock.Release();
            if (!_closing) SetStatus(_isListening ? "Слушаю" : "Готова", _isListening ? "#45D483" : "#A0A4B4");
        }
    }
}
