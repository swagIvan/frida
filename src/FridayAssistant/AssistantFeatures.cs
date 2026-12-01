using System.IO;
using System.Text.RegularExpressions;

namespace FridayAssistant;

internal sealed record Reminder(DateTimeOffset Due, string Label, bool Timer);
internal sealed record RecipeAction(string Kind, string Value);

internal static partial class AssistantFeatures
{
    [GeneratedRegex(@"^(?:поставь |запусти |открой )?таймер(?: на)? (.+)$")]
    private static partial Regex TimerRequest();

    [GeneratedRegex(@"^(?:через (.+?) напомни(?: мне)? (.+)|напомни(?: мне)? через (.+?) (.+))$")]
    private static partial Regex ReminderRequest();

    [GeneratedRegex(@"^(.+?) (секунд(?:а|у|ы)?|минут(?:а|у|ы)?|час(?:а|ов)?)(?=$| )(?: и )? ?")]
    private static partial Regex DurationPart();

    public static bool TryReminder(string command, DateTimeOffset now, out Reminder? reminder)
    {
        reminder = null;
        Match timer = TimerRequest().Match(command);
        if (timer.Success)
        {
            if (TryDuration(timer.Groups[1].Value, out var duration, out string rest) && rest.Length == 0)
                reminder = new Reminder(now + duration, "Таймер истёк", true);
            return true;
        }
        Match match = ReminderRequest().Match(command);
        if (!match.Success) return false;
        if (match.Groups[1].Success)
        {
            if (TryDuration(match.Groups[1].Value, out var delay, out string rest) && rest.Length == 0)
                reminder = new Reminder(now + delay, match.Groups[2].Value, false);
        }
        else
        {
            // The group boundary is ambiguous when the duration has multiple words.
            string text = match.Groups[3].Value + " " + match.Groups[4].Value;
            if (TryDuration(text, out var delay, out string rest) && rest.Length > 0)
                reminder = new Reminder(now + delay, rest, false);
        }
        return true;
    }

    private static bool TryDuration(string value, out TimeSpan duration, out string rest)
    {
        long seconds = 0;
        rest = value;
        while (DurationPart().Match(rest) is { Success: true } part)
        {
            string what = part.Groups[1].Value;
            if (!int.TryParse(what, out int amount))
            {
                what = what switch { "одну" or "одна" => "один", "две" => "два", _ => what };
                amount = Enumerable.Range(0, 101).FirstOrDefault(n => VolumeCommand.NumberWords(n) == what, -1);
            }
            if (amount is < 0 or > 10000) break;
            string unit = part.Groups[2].Value;
            seconds += (long)amount * (unit.StartsWith("час") ? 3600 : unit.StartsWith("минут") ? 60 : 1);
            rest = rest[part.Length..].Trim();
        }
        duration = TimeSpan.FromSeconds(seconds);
        return seconds is > 0 and <= 2_592_000;
    }

    public static Dictionary<string, string> ReadCorrections(string text)
    {
        var result = new Dictionary<string, string>();
        foreach (var (phrase, value) in Rules(text))
        {
            string correction = CommandLanguage.Canonicalize(value);
            if (correction.Length == 0) throw new FormatException("Укажи правильную фразу после знака =.");
            if (CommandLanguage.IsPowerCommand(correction) || correction is "подтверждаю" or "да подтверждаю")
                throw new FormatException("Команды питания и подтверждение нельзя назначить как исправление.");
            result.Add(phrase, correction);
        }
        return result;
    }

    public static Dictionary<string, RecipeAction[]> ReadRecipes(string text)
    {
        var result = new Dictionary<string, RecipeAction[]>();
        foreach (var (phrase, value) in Rules(text))
        {
            var actions = new List<RecipeAction>();
            if (CommandLanguage.IsPowerCommand(phrase) || phrase is "подтверждаю" or "да подтверждаю" or "отмена")
                throw new FormatException("Эта фраза зарезервирована для системной команды.");
            foreach (string step in value.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                int separator = step.IndexOf(':');
                if (separator < 1) throw new FormatException($"Укажи тип действия в сценарии «{phrase}».");
                string kind = CommandLanguage.Normalize(step[..separator]);
                string target = step[(separator + 1)..].Trim().Trim('"');
                bool valid = kind switch
                {
                    "сайт" => Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http",
                    "папка" => Path.IsPathFullyQualified(target),
                    "программа" => Path.IsPathFullyQualified(target) && Path.GetExtension(target).Equals(".exe", StringComparison.OrdinalIgnoreCase),
                    "ярлык" => Path.IsPathFullyQualified(target) && Path.GetExtension(target).Equals(".lnk", StringComparison.OrdinalIgnoreCase),
                    "громкость" => int.TryParse(target, out int volume) && volume is >= 0 and <= 100,
                    _ => false
                };
                if (!valid) throw new FormatException($"Проверь действие «{step}» в сценарии «{phrase}».");
                actions.Add(new RecipeAction(kind, target));
            }
            if (actions.Count is 0 or > 12) throw new FormatException("В сценарии должно быть от 1 до 12 действий.");
            result.Add(phrase, actions.ToArray());
        }
        return result;
    }

    private static IEnumerable<(string Phrase, string Value)> Rules(string text)
    {
        var seen = new HashSet<string>();
        foreach (string line in text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            int separator = line.IndexOf('=');
            if (separator <= 0 || separator == line.Length - 1) throw new FormatException("Каждая строка должна содержать фразу, знак = и действие.");
            string phrase = CommandLanguage.Canonicalize(line[..separator]);
            if (phrase.Length == 0 || !seen.Add(phrase)) throw new FormatException($"Проверь повторяющуюся или пустую фразу «{phrase}».");
            yield return (phrase, line[(separator + 1)..].Trim());
        }
    }
}
