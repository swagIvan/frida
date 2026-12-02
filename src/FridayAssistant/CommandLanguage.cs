using System.Text.RegularExpressions;

namespace FridayAssistant;

internal static class CommandLanguage
{
    public static string Normalize(string text) => Regex.Replace(
        Regex.Replace(text.ToLowerInvariant().Replace('ё', 'е'), @"[^\p{L}\p{N}%\[\]]+", " "), @"\s+", " ").Trim();

    public static string Clean(string text)
    {
        text = Normalize(text);
        text = Regex.Replace(text, @"^(?:(?:ну|эй|слушай|пожалуйста|можешь ли ты|можешь|не могла бы ты|не мог бы ты|давай|а теперь)\s+)+", "");
        text = Regex.Replace(text, @"\s+(?:пожалуйста|плиз)$", "");
        text = Regex.Replace(text, @"^(сделай|поставь|установи|открой|запусти|включи|выключи|скажи|покажи)\s+пожалуйста\s+", "$1 ");
        return text.Trim();
    }

    private static readonly Dictionary<string, string> Aliases = new()
    {
        ["сколько времени"] = "скажи время", ["сколько сейчас времени"] = "скажи время",
        ["время"] = "скажи время", ["какой сегодня день"] = "какая сегодня дата",
        ["какое число"] = "какая сегодня дата", ["дата"] = "какая сегодня дата",
        ["какая погода"] = "погода", ["расскажи погоду"] = "погода",
        ["какая погода сегодня"] = "погода", ["какая сейчас погода"] = "погода",
        ["погода сегодня"] = "погода", ["погода в иваново"] = "погода",
        ["сделай погромче"] = "громче", ["прибавь громкость"] = "громче",
        ["добавь громкость"] = "громче", ["сделай громче"] = "громче",
        ["сделай потише"] = "тише", ["сделай тише"] = "тише", ["убавь громкость"] = "тише",
        ["убери звук"] = "выключи звук", ["отключи громкость"] = "выключи звук",
        ["сними с паузы"] = "продолжи музыку", ["включи музыку"] = "продолжи музыку",
        ["поставь на паузу"] = "пауза", ["поставь музыку на паузу"] = "пауза",
        ["переключи трек"] = "следующий трек", ["дальше"] = "следующий трек",
        ["предыдущая композиция"] = "предыдущий трек", ["следующая композиция"] = "следующий трек",
        ["что умеешь"] = "что ты умеешь", ["покажи команды"] = "список команд",
        ["хватит слушать"] = "прекрати слушать", ["отключи микрофон"] = "выключи микрофон"
    };

    public static string Canonicalize(string text)
    {
        text = Clean(text);
        if (Aliases.TryGetValue(text, out string? canonical)) return canonical;
        if (BasicCommands.Contains(text)) return text;
        if (Regex.IsMatch(text, @"^(?:открыть|открои|откройте|запусти|запустить|включи|покажи)\s+"))
            text = Regex.Replace(text, @"^\S+\s+", "открой ");
        text = Regex.Replace(text, @"^открой\s+(?:(?:мне|пожалуйста|приложение|программу)\s+)+", "открой ");
        return text;
    }

    public static readonly string[] BasicCommands =
    [
        "привет", "здравствуй", "доброе утро", "добрый вечер", "как дела", "как ты",
        "спасибо", "благодарю", "молодец", "красава", "хорошая работа", "я выиграл", "я победил", "мы выиграли", "я выиграла",
        "список команд", "что ты умеешь", "помощь", "прекрати слушать", "останови прослушивание", "выключи микрофон", "остановись",
        "который час", "скажи время", "текущее время", "какое сегодня число", "какая сегодня дата", "сегодняшняя дата",
        "погода", "температура на улице",
        "ты тут", "ты здесь", "анализ и диагностика проблем", "диагностика компьютера", "проверь компьютер",
        "громче", "тише", "увеличь громкость", "уменьши громкость", "прибавь звук", "убавь звук",
        "выключи звук", "отключи звук", "без звука", "включи звук", "верни звук",
        "следующий трек", "следующая песня", "переключи песню", "предыдущий трек", "предыдущая песня",
        "пауза", "приостанови музыку", "останови музыку", "продолжи музыку",
        "открой гугл", "открой браузер", "открой блокнот", "открой калькулятор", "открой проводник"
    ];

    public static bool IsKnown(string text)
    {
        text = Canonicalize(text);
        return BasicCommands.Contains(text) || DesktopCommands.GetTarget(text) is not null ||
            (VolumeCommand.TryMatch(text, out int? value) && value.HasValue);
    }

    public static bool IsPowerCommand(string text) => Canonicalize(text) is
        "выключи компьютер" or "выключи компьютер полностью" or "заверши работу" or
        "перезагрузи компьютер" or "перезагрузка" or "режим сна" or "усыпи компьютер" or "переведи компьютер в сон";

    public static bool IsPowerConfirmation(string text) => text is "подтверждаю" or "да подтверждаю";

    public static IEnumerable<string> GrammarPhrases(string wakeWord)
    {
        var commands = new HashSet<string>(BasicCommands.Concat(Aliases.Keys));
        string[] targets = ["дискорд", "дискорда", "дискорт", "дис корт", "дис корд", "дискомфорт", "стим", "с тим", "с тем", "телеграм", "телеграмм", "ютуб", "загрузки", "настройки", "браузер", "гугл", "блокнот", "калькулятор", "проводник"];
        foreach (string verb in new[] { "открой", "запусти", "включи", "покажи" })
            foreach (string target in targets.Concat(DesktopCommands.VpnSpokenNames)) commands.Add($"{verb} {target}");
        for (int i = 0; i <= 100; i++)
            foreach (string prefix in new[] { "громкость", "звук", "поставь громкость на", "сделай звук", "установи громкость", "сделай громкость на" })
                commands.Add($"{prefix} {VolumeCommand.NumberWords(i)}");
        foreach (string wake in WakePhrase.Variants(wakeWord))
        {
            yield return wake;
            foreach (string command in commands)
                yield return wake + " " + command;
        }
        foreach (string command in commands) yield return command;
        yield return "[unk]";
    }
}
