using System.IO;

namespace FridayAssistant;

internal sealed record CustomRecipe(string Phrase, string Target, string[] Aliases);

internal static class CustomRecipeCatalog
{
    private const int MaxAliases = 24;

    public static CustomRecipe Create(string phrase, string target, IEnumerable<string> aliases, string wakeWord)
    {
        phrase = TrimPhrase(phrase, wakeWord);
        target = target.Trim().Trim('"');
        if (target.Length == 0) throw new FormatException("Вставь ссылку или выбери ярлык, программу либо папку.");

        var action = GetAction(target);
        if (action.Kind is "ярлык" or "программа" && !File.Exists(target))
            throw new FormatException("Файл не найден. Выбери существующий ярлык или программу.");
        if (action.Kind == "папка" && !Directory.Exists(target))
            throw new FormatException("Папка не найдена. Выбери существующую папку.");

        var variants = aliases.Where(text => !string.IsNullOrWhiteSpace(text))
            .Select(text => TrimPhrase(text, wakeWord)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (variants.Length > MaxAliases) throw new FormatException($"Можно добавить до {MaxAliases} дополнительных фраз.");
        return new CustomRecipe(phrase, target, variants);
    }

    public static string[] SpokenPhrases(IEnumerable<CustomRecipe> entries)
    {
        return entries.SelectMany(entry => (entry.Aliases ?? []).Prepend(entry.Phrase))
            .Select(CommandLanguage.Normalize).Where(phrase => phrase.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
    }

    public static Dictionary<string, RecipeAction[]> BuildIndex(string advanced, IEnumerable<CustomRecipe> commands)
    {
        var index = AssistantFeatures.ReadRecipes(advanced);
        foreach (var command in commands)
        {
            var action = GetAction(command.Target);
            foreach (string phrase in (command.Aliases ?? []).Prepend(command.Phrase).Select(ValidatePhrase).Distinct())
            {
                if (!index.TryAdd(phrase, [action]))
                    throw new FormatException($"Фраза «{phrase}» уже используется в другой команде или сценарии.");
            }
        }
        return index;
    }

    public static (string Advanced, CustomRecipe[] Commands) ImportLegacy(string legacy, CustomRecipe[]? existing)
    {
        // A non-null array is the migration marker, even when no simple commands remain.
        if (existing is not null) return (legacy, existing);
        var index = AssistantFeatures.ReadRecipes(legacy);
        var imported = new List<CustomRecipe>();
        var advanced = new List<string>();
        foreach (string raw in legacy.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            string phrase = raw[..raw.IndexOf('=')].Trim();
            var steps = index[CommandLanguage.Canonicalize(phrase)];
            if (steps.Length == 1 && steps[0].Kind is "сайт" or "программа" or "папка" or "ярлык")
                imported.Add(new CustomRecipe(phrase, steps[0].Value, []));
            else
                advanced.Add(raw);
        }
        return (string.Join(Environment.NewLine, advanced), imported.ToArray());
    }

    private static string TrimPhrase(string text, string wakeWord)
    {
        string phrase = text.Trim();
        int prefix = WakePhrase.GetPrefixLength(phrase, wakeWord);
        if (prefix > 0) phrase = phrase[prefix..].Trim();
        ValidatePhrase(phrase);
        return phrase;
    }

    private static string ValidatePhrase(string text)
    {
        string phrase = CommandLanguage.Canonicalize(text);
        if (phrase.Length == 0) throw new FormatException("Введи фразу для запуска команды.");
        if (phrase.Length > 120) throw new FormatException("Фраза слишком длинная. Используй до 120 символов.");
        if (CommandLanguage.IsPowerCommand(phrase) || CommandLanguage.IsPowerConfirmation(phrase) ||
            phrase is "отмена" or "отмени действие" or "не подтверждаю")
            throw new FormatException("Эта фраза используется для подтверждения или управления питанием.");
        return phrase;
    }

    private static RecipeAction GetAction(string target)
    {
        if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" && uri.Host.Length > 0)
            return new RecipeAction("сайт", uri.AbsoluteUri);

        if (!Path.IsPathFullyQualified(target))
            throw new FormatException("Для сайта введи полную ссылку с https://. Для файла или папки используй кнопку выбора.");
        if (Directory.Exists(target)) return new RecipeAction("папка", target);

        string extension = Path.GetExtension(target);
        if (extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase)) return new RecipeAction("ярлык", target);
        if (extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)) return new RecipeAction("программа", target);
        if (File.Exists(target)) throw new FormatException("Для команды можно выбрать ярлык .lnk, программу .exe или папку.");
        // Keep previously saved folder commands editable if their drive is disconnected.
        return new RecipeAction("папка", target);
    }
}
