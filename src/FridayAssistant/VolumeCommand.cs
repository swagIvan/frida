using System.Text.RegularExpressions;

namespace FridayAssistant;

internal static class VolumeCommand
{
    private static readonly string[] Small = ["ноль", "один", "два", "три", "четыре", "пять", "шесть", "семь", "восемь", "девять", "десять", "одиннадцать", "двенадцать", "тринадцать", "четырнадцать", "пятнадцать", "шестнадцать", "семнадцать", "восемнадцать", "девятнадцать"];
    private static readonly string[] Tens = ["", "", "двадцать", "тридцать", "сорок", "пятьдесят", "шестьдесят", "семьдесят", "восемьдесят", "девяносто"];
    private static readonly Regex Pattern = new(@"^(?:(?:сделай|поставь|установи|выставь|измени|включи)\s+)?(?:звук|громкость)(?:\s+(?:на|до))?\s+(?<value>.+?)(?:\s*(?:%|процент(?:а|ов)?))?$", RegexOptions.CultureInvariant);

    public static string NumberWords(int value) => value == 100 ? "сто" : value < 20 ? Small[value] :
        Tens[value / 10] + (value % 10 == 0 ? "" : " " + Small[value % 10]);

    public static bool TryMatch(string command, out int? percent)
    {
        percent = null;
        command = CommandLanguage.Clean(command);
        Match match = Pattern.Match(command);
        if (!match.Success) return false;
        string text = match.Groups["value"].Value;
        text = text switch { "нуль" => "ноль", "одна" => "один", "две" => "два", "максимум" or "максимальную" or "полную" => "сто", "половину" => "пятьдесят", _ => text };
        if (int.TryParse(text, out int number))
            percent = number is >= 0 and <= 100 ? number : null;
        else
            for (int i = 0; i <= 100; i++)
                if (text == NumberWords(i)) { percent = i; break; }
        return true;
    }
}
