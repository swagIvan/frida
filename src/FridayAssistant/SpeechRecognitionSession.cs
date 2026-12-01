using System.Text.Json;
using System.Text.RegularExpressions;
using Vosk;

namespace FridayAssistant;

internal sealed record SpeechCandidate(string Text, double Confidence, bool Guided);
internal sealed record SpeechFrame(string Partial, IReadOnlyList<SpeechCandidate>? Candidates);

// The free decoder preserves questions. The command decoder gives the small offline
// model a useful vocabulary; it can only supply a complete, known local command.
internal sealed class SpeechRecognitionSession : IDisposable
{
    private readonly SpeechDecoder _free;
    private readonly SpeechDecoder? _commands;
    private readonly List<SpeechCandidate> _segments = [];
    private string _guidedPrefix = "";

    public SpeechRecognitionSession(SpeechModel model, string wakeWord, IEnumerable<string>? customPhrases = null, bool includeCommands = true)
    {
        _free = new SpeechDecoder(model);
        _free.SetMaxAlternatives(4);
        _free.SetWords(true);
        if (!includeCommands) return;
        try { _commands = CreateCommandDecoder(model, wakeWord, customPhrases); }
        catch { _free.Dispose(); throw; }
    }

    private static SpeechDecoder CreateCommandDecoder(SpeechModel model, string wakeWord, IEnumerable<string>? customPhrases)
    {
        var vocabulary = new Dictionary<string,bool>();
        bool Supported(string phrase) => phrase == "[unk]" || phrase.Split(' ').All(word =>
        {
            if (!vocabulary.TryGetValue(word,out bool exists)) vocabulary[word] = exists = model.ContainsWord(word);
            return exists;
        });
        IEnumerable<string> grammar = CommandLanguage.GrammarPhrases(wakeWord);
        if (customPhrases is not null)
            grammar = grammar.Concat(customPhrases.SelectMany(phrase => WakePhrase.Variants(wakeWord)
                .Select(wake => $"{wake} {phrase}").Prepend(phrase)));
        var decoder = new SpeechDecoder(model,
            JsonSerializer.Serialize(grammar.Distinct().Where(Supported),
                new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        // N-best results in Vosk 0.3.38 omit word confidence; the guided decoder
        // needs the single-result format so the acceptance threshold is real.
        decoder.SetMaxAlternatives(0);
        decoder.SetWords(true);
        return decoder;
    }

    public SpeechFrame Accept(byte[] buffer, int count)
    {
        bool finished = _free.AcceptWaveform(buffer, count);
        if (_commands is { } commands && commands.AcceptWaveform(buffer, count))
        {
            var segment = Parse(commands.Result(), true);
            AddSegment(segment);
        }
        if (!finished)
        {
            using var doc = JsonDocument.Parse(_free.PartialResult());
            string partial = doc.RootElement.TryGetProperty("partial", out var p) ? p.GetString() ?? "" : "";
            return new SpeechFrame(partial, null);
        }
        return new SpeechFrame("", Complete(_free.Result()));
    }

    public IReadOnlyList<SpeechCandidate> Finish() => Complete(_free.FinalResult());

    private IReadOnlyList<SpeechCandidate> Complete(string freeResult)
    {
        var candidates = Parse(freeResult, false).ToList();
        if (_commands is { } commands) AddSegment(Parse(commands.FinalResult(), true));
        candidates.AddRange(_segments);
        Reset();
        return candidates;
    }

    private void AddSegment(IReadOnlyList<SpeechCandidate> segment)
    {
        if (segment.Count == 0) return;
        _segments.Clear();
        foreach (var candidate in segment)
            _segments.Add(candidate with { Text = (_guidedPrefix + " " + candidate.Text).Trim() });
        _guidedPrefix = _segments[0].Text;
    }

    private static IReadOnlyList<SpeechCandidate> Parse(string json, bool guided)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var result = new List<SpeechCandidate>();
        if (root.TryGetProperty("alternatives", out var alternatives))
        {
            foreach (var entry in alternatives.EnumerateArray()) Read(entry);
        }
        else Read(root);
        return result;

        void Read(JsonElement entry)
        {
            string text = entry.TryGetProperty("text", out var t) ? t.GetString() ?? "" : "";
            if (string.IsNullOrWhiteSpace(text)) return;
            double confidence = 0;
            if (entry.TryGetProperty("result", out var words))
            {
                var values = words.EnumerateArray().Where(w => w.TryGetProperty("conf", out _))
                    .Select(w => w.GetProperty("conf").GetDouble()).ToArray();
                if (values.Length > 0) confidence = values.Average();
            }
            result.Add(new SpeechCandidate(CommandLanguage.Normalize(text), confidence, guided));
        }
    }

    public static string Select(IReadOnlyList<SpeechCandidate> candidates, string wakeWord, bool awaiting, bool useAi,
        Func<string, bool>? hasCorrection = null, Func<string, bool>? isCustomCommand = null)
    {
        bool Eligible(SpeechCandidate c) => !c.Text.Contains("[unk]") &&
            (WakePhrase.GetPrefixLength(c.Text, wakeWord) > 0 || awaiting);
        string Body(SpeechCandidate c) => CommandLanguage.Canonicalize(c.Text[WakePhrase.GetPrefixLength(c.Text, wakeWord)..]);
        var free = candidates.Where(c => !c.Guided && Eligible(c)).ToArray();
        var primary = free.FirstOrDefault();
        if (primary is not null && Regex.IsMatch(Body(primary), @"\b(?:не|нет|нельзя|отмена)\b"))
            return primary.Text;
        // Power actions require the primary unrestricted transcript, never a lower-ranked
        // alternative or one reconstructed by the command decoder.
        if (primary is not null && (CommandLanguage.IsPowerCommand(Body(primary)) || CommandLanguage.IsPowerConfirmation(Body(primary))))
            return primary.Text;
        if (primary is not null && hasCorrection?.Invoke(Body(primary)) == true)
            return primary.Text;
        bool isLaunch = primary is not null && DesktopCommands.HasLaunchTarget(Body(primary));
        if (primary is not null && WeatherService.TryParse(Body(primary), awaiting, out _)) return primary.Text;
        var known = free.FirstOrDefault(c => isCustomCommand?.Invoke(Body(c)) == true ||
            (CommandLanguage.IsKnown(Body(c)) && (isLaunch || DesktopCommands.GetTarget(Body(c)) != DesktopCommands.VpnTarget)));
        if (known is not null) return known.Text;

        if (free.Any(c => Regex.IsMatch(Body(c), @"\b(?:не|нет|нельзя|отмена)\b")))
            return primary?.Text ?? "";

        // Apply the VPN correction before sending a failed local launch to the AI.
        // A full VPN result alone cannot override an unrelated question or a missing wake word.
        if (isLaunch && free.Any(c => DesktopCommands.IsVpnRecognitionFragment(Body(c))))
        {
            var vpn = candidates.FirstOrDefault(c => c.Guided && c.Confidence >= .85 && Eligible(c) &&
                DesktopCommands.GetTarget(Body(c)) == DesktopCommands.VpnTarget);
            if (vpn is not null) return vpn.Text;
        }

        // Open-ended AI questions must retain the unrestricted transcript.
        if (useAi && primary is not null) return primary.Text;
        var guided = candidates.FirstOrDefault(c => c.Guided && Eligible(c) &&
            ((c.Confidence >= .90 && isCustomCommand?.Invoke(Body(c)) == true) ||
             (c.Confidence >= .78 && CommandLanguage.IsKnown(Body(c)) &&
              DesktopCommands.GetTarget(Body(c)) != DesktopCommands.VpnTarget) ||
             (c.Confidence >= .9 && Body(c).Length == 0)));
        return guided?.Text ?? primary?.Text ?? "";
    }

    public void Reset()
    {
        _free.Reset();
        _commands?.Reset();
        _segments.Clear();
        _guidedPrefix = "";
    }

    public void Dispose() { _free.Dispose(); _commands?.Dispose(); }
}
