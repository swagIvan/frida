using System.Text.Encodings.Web;
using System.Text.Json;

namespace FridayAssistant;

internal static class WakeWordDetector
{
    public static bool MightStartWithName(SpeechModel model, string word, byte[] samples)
    {
        string[] names = WakePhrase.Variants(word).Where(name => name.Split(' ').All(model.ContainsWord)).ToArray();
        // The general decoder can still try a name missing from the restricted vocabulary.
        if (names.Length == 0) return true;

        var prefixes = new[] { "эй", "ну", "слушай", "привет" }.Where(model.ContainsWord).ToArray();
        var forms = names.Concat(names.SelectMany(name => prefixes.Select(prefix => $"{prefix} {name}")));
        var grammar = forms.SelectMany(form => new[] { form, $"{form} [unk]" }).Append("[unk]").Distinct();
        using var decoder = new SpeechDecoder(model, JsonSerializer.Serialize(grammar,
            new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        byte[] buffer = new byte[2560];
        for (int offset = 0; offset < samples.Length; offset += buffer.Length)
        {
            int count = Math.Min(samples.Length - offset, buffer.Length);
            Buffer.BlockCopy(samples, offset, buffer, 0, count);
            bool finished = decoder.AcceptWaveform(buffer, count);
            if (ContainsName(finished ? decoder.Result() : decoder.PartialResult(), finished ? "text" : "partial")) return true;
        }
        return ContainsName(decoder.FinalResult(), "text");

        bool ContainsName(string json, string property)
        {
            using var result = JsonDocument.Parse(json);
            return result.RootElement.TryGetProperty(property, out var transcript) &&
                WakePhrase.GetPrefixLength(transcript.GetString() ?? "", word) > 0;
        }
    }
}
