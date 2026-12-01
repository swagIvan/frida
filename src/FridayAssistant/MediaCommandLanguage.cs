using System.Text.RegularExpressions;

namespace FridayAssistant;

internal static class MediaCommandLanguage
{
    private static readonly Regex Topic = new(@"\b(?:музык|воспроизв|проигрыв|громк|трек|песн|песен|звук|пауз|потише|погромче|тише|громче|композици)");
    private static readonly Regex Negative = new(@"\b(?:не|нельзя|отмена|отмени)\b");
    private static readonly Regex Alternative = new(@"\bили\b");
    private static readonly Regex ActionWord = new(@"\b(?:громче|тише|погромче|потише|пауз\w*|возобнов\w*|продолж\w*|приостанов\w*|останов\w*|прерв\w*|прибав\w*|убав\w*)\b");
    private static readonly Regex SeparateAction = new(@"\b(?:или|и|затем|потом|но)\b");
    private static readonly Regex Playback = new(@"\b(?:музык|воспроизв|проигрыв|трек|песн|песен|пауз|композици)");
    private static readonly Regex Volume = new(@"\b(?:звук|громк|тише|громче|потише|погромче)");
    private static readonly Regex RequestStart = new(@"^(?:[а-я]+(?:й|и|ь|йте|ите)|пусть)\b");
    private static readonly Regex OtherAction = new(@"\b(?:рассказыва\w*|обсужда\w*|объясня\w*|скажи\w*|покажи\w*|поиск|искать|найди\w*|запис\w*|загруз\w*|скач\w*|очеред\w*|плейлист\w*|микрофон\w*|уведомлен\w*|перемот\w*|промот\w*|отмот\w*|переключ\w*|пропусти\w*|следующ\w*|предыдущ\w*|сначала|бас\w*|эквалайзер\w*|объемн\w*|друг\w*|исправ\w*|выключи\w*|отключи\w*|замени\w*)\b");
    private static readonly Regex Pause = new(@"^(?:приостанови\w*|останови\w*|прерви\w*|прекрати\w*)\b|^(?:поставь\w*|поставить|сделай\w*|переведи\w*)\b.*\b(?:на паузу|паузу)\b|^(?:музыку|трек|песню) на паузу$");
    private static readonly Regex Play = new(@"^(?:возобнови\w*|продолж\w*|верни\w*|восстанови\w*)\b|^(?:сними\w*|запусти\w*|включи\w*)\b.*\bс паузы\b");
    private static readonly Regex Up = new(@"^(?:увеличь\w*|прибавь\w*|добавь\w*|подними\w*|повысь\w*|накинь\w*|погромче)\b|^(?:сделай\w*|пусть)\b.*\b(?:погромче|громче)\b");
    private static readonly Regex Down = new(@"^(?:уменьши\w*|убавь\w*|сбавь\w*|снизь\w*|понизь\w*|приглуши\w*|потише)\b|^(?:сделай\w*|пусть)\b.*\b(?:потише|тише)\b");

    public static bool IsNegative(string phrase) => Topic.IsMatch(phrase) && Negative.IsMatch(phrase);

    public static bool IsAmbiguous(string phrase)
    {
        if (!Topic.IsMatch(phrase) || IsNegative(phrase) || OtherAction.IsMatch(phrase)) return false;
        string[] alternatives = Alternative.Split(phrase);
        return alternatives.Length == 2 && RequestStart.IsMatch(phrase) && alternatives.All(ActionWord.IsMatch);
    }

    public static string? ExactPlayback(string command) => command switch
    {
        "пауза" or "приостанови музыку" or "останови музыку" => "pause",
        "продолжи музыку" => "play",
        _ => null
    };

    public static string? Candidate(string phrase, bool enabled)
    {
        if (!enabled || phrase.Length > 180 || !Topic.IsMatch(phrase))
            return null;
        if (IsNegative(phrase)) return null;
        if (SeparateAction.IsMatch(phrase) || OtherAction.IsMatch(phrase))
            return null;
        if (Playback.IsMatch(phrase) && Pause.IsMatch(phrase)) return "pause";
        if (Playback.IsMatch(phrase) && Play.IsMatch(phrase)) return "play";
        if (Volume.IsMatch(phrase) && Up.IsMatch(phrase)) return "up";
        if (Volume.IsMatch(phrase) && Down.IsMatch(phrase)) return "down";
        return RequestStart.IsMatch(phrase) ? "auto" : null;
    }
}