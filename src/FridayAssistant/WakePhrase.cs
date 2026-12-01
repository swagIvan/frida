using System.Text.RegularExpressions;

namespace FridayAssistant;

internal static class WakePhrase
{
    public static string[] Variants(string wakeWord) => CommandLanguage.Normalize(wakeWord) == "фрида"
        ? ["фрида", "фрейда", "фреда", "фри да"] : [CommandLanguage.Normalize(wakeWord)];

    public static string RemoveOptionalPrefix(string text, string wakeWord)
    {
        int prefix = Math.Max(GetPrefixLength(text, wakeWord), GetPrefixLength(text, "фрида"));
        return text[prefix..];
    }

    public static int GetPrefixLength(string text, string wakeWord)
    {
        string prefix = string.Join("|", Variants(wakeWord).Select(Regex.Escape));
        return Regex.Match(text, @"^(?:(?:эй|ну|слушай|привет)\s+)?(?:" + prefix + @")(?=\W|$)[\s,.:;!?-]*",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Length;
    }
}
