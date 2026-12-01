using System.Buffers.Binary;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace FridayAssistant;

internal readonly record struct GroqTranscript(string? Text, string? Error)
{
    public static GroqTranscript Empty => new(null, null);
}

internal sealed class GroqSpeechRecognition(HttpClient http)
{
    private static readonly Uri Endpoint = new("https://api.groq.com/openai/v1/audio/transcriptions");
    private const int SampleRate = 16_000;
    private const int MaxPcmLength = SampleRate * 2 * 40;

    internal static bool IsKey(string key) => key.Length is >= 34 and <= 104 &&
        key.StartsWith("gsk_", StringComparison.Ordinal) &&
        key.AsSpan(4).IndexOfAnyExcept("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_-") < 0;

    public async Task<GroqTranscript> TranscribeAsync(string key, byte[] pcm, CancellationToken cancellation)
    {
        if (pcm.Length is < 3200 or > MaxPcmLength || (pcm.Length & 1) != 0 || !HasSignal(pcm))
            return GroqTranscript.Empty;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var form = new MultipartFormDataContent();
        request.Content = form;
        form.Add(new StringContent("whisper-large-v3-turbo"), "model");
        form.Add(new StringContent("ru"), "language");
        form.Add(new StringContent("verbose_json"), "response_format");
        form.Add(new StringContent("0"), "temperature");
        var audio = new ByteArrayContent(ToWave(pcm));
        audio.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(audio, "file", "speech.wav");

        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new GroqTranscript(null, (int)response.StatusCode switch
                {
                    401 or 403 => "Groq отклонил ключ или доступ к распознаванию",
                    429 => "достигнут лимит Groq",
                    _ => $"Groq вернул ошибку {(int)response.StatusCode}"
                });
            }

            using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String)
                return new GroqTranscript(null, "Groq вернул ответ без расшифровки");
            string? transcript = text.GetString()?.Trim();
            if (transcript is null || transcript.Length is 0 or > 3000 || OnlySilence(root))
                return GroqTranscript.Empty;
            return new GroqTranscript(transcript, null);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return new GroqTranscript(null, "Groq не ответил вовремя");
        }
        catch (HttpRequestException) { return new GroqTranscript(null, "не удалось подключиться к Groq"); }
        catch (IOException) { return new GroqTranscript(null, "связь с Groq прервалась"); }
        catch (JsonException) { return new GroqTranscript(null, "Groq вернул некорректный ответ"); }
    }

    private static bool OnlySilence(JsonElement response)
    {
        if (!response.TryGetProperty("segments", out var segments) ||
            segments.ValueKind != JsonValueKind.Array || segments.GetArrayLength() == 0) return false;
        return segments.EnumerateArray().All(segment => segment.ValueKind == JsonValueKind.Object &&
            segment.TryGetProperty("no_speech_prob", out var value) &&
            value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double probability) && probability >= .85);
    }

    private static bool HasSignal(ReadOnlySpan<byte> pcm)
    {
        const int windowBytes = 640;
        const int minimumMeanSquare = 55 * 55;
        int audibleWindows = 0;
        for (int offset = 0; offset + windowBytes <= pcm.Length; offset += windowBytes)
        {
            long power = 0;
            for (int index = offset; index < offset + windowBytes; index += 2)
            {
                int sample = BinaryPrimitives.ReadInt16LittleEndian(pcm[index..]);
                power += (long)sample * sample;
            }
            if (power >= minimumMeanSquare * (windowBytes / 2) && ++audibleWindows >= 2) return true;
        }
        return false;
    }

    private static byte[] ToWave(byte[] pcm)
    {
        var result = new byte[44 + pcm.Length];
        "RIFF"u8.CopyTo(result);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4), 36 + pcm.Length);
        "WAVEfmt "u8.CopyTo(result.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(24), SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(28), SampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(result.AsSpan(34), 16);
        "data"u8.CopyTo(result.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(40), pcm.Length);
        pcm.CopyTo(result, 44);
        return result;
    }
}
