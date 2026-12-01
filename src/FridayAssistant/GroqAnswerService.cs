using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace FridayAssistant;

internal readonly record struct GroqAnswer(string? Text, string? Error);

internal sealed class GroqAnswerService(HttpClient http)
{
    private const string Endpoint = "https://api.groq.com/openai/v1/chat/completions";
    private const string Instructions = "Ты Фрида, голосовой помощник Windows. Отвечай по-русски, " +
        "естественно и кратко, обычно одним-тремя предложениями. Не используй разметку. " +
        "Не утверждай, что выполнила действия на компьютере. Не выдумывай актуальные данные.";

    public async Task<GroqAnswer> AskAsync(string key, string question, (string Question, string Answer)? previous,
        CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(14));
        var messages = new List<object> { new { role = "system", content = Instructions } };
        if (previous is { } turn)
        {
            messages.Add(new { role = "user", content = turn.Question });
            messages.Add(new { role = "assistant", content = turn.Answer });
        }
        messages.Add(new { role = "user", content = question });

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = JsonContent.Create(new
            {
                model = "openai/gpt-oss-20b",
                messages,
                reasoning_effort = "low",
                reasoning_format = "hidden",
                max_completion_tokens = 768
            })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);

        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new(null, (int)response.StatusCode switch
                {
                    401 or 403 => "Groq отклонил ключ. Проверь его в настройках.",
                    429 => "Достигнут лимит Groq. Попробуй позже.",
                    _ => $"Groq вернул ошибку {(int)response.StatusCode}. Попробуй ещё раз."
                });
            }

            using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("choices", out var choices) &&
                choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0 &&
                choices[0].ValueKind == JsonValueKind.Object &&
                choices[0].TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object &&
                message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String &&
                content.GetString()?.Trim() is { Length: > 0 } text)
                return new(text.Length > 1800 ? text[..1800].TrimEnd() + "…" : text, null);

            return new(null, "Groq не вернул текст ответа. Попробуй повторить вопрос.");
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return new(null, "Groq не ответил вовремя.");
        }
        catch (HttpRequestException) { return new(null, "Не удалось связаться с Groq. Проверь интернет."); }
        catch (IOException) { return new(null, "Связь с Groq прервалась."); }
        catch (JsonException) { return new(null, "Не удалось прочитать ответ Groq."); }
    }
}
